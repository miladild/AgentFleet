#!/usr/bin/env python3
"""Runs one model lab job: optional LoRA training, then GGUF export.

Usage: train.py --job <job.json>

The job file is JSON with these keys (see parse_job for defaults and checks):
  jobDir, baseModel, datasetPath, maxSeqLength, epochs, maxSteps, learningRate,
  batchSize, gradientAccumulation, loraR, loraAlpha, quantization, train, seed

Progress is written to <jobDir>/status.json (rewritten atomically), messages go
to <jobDir>/train.log, and the process id to <jobDir>/runner.pid.

Heavy libraries (torch, unsloth, trl, datasets) are imported inside functions,
so the parsing and validation code runs on any Python 3.10 or newer.
"""

import argparse
import datetime
import hashlib
import importlib.metadata
import json
import os
import re
import shutil
import signal
import sys
import tempfile
import traceback

STAGES = ("starting", "loading", "training", "saving", "exporting",
          "done", "failed", "stopped")
ROLES = ("system", "user", "assistant", "tool")
QUANTIZATIONS = ("q4_k_m", "q5_k_m", "q8_0", "f16")
DEFAULT_FLEET_HOME = os.path.join(os.path.expanduser("~"), "fleet-modellab")
# The llama.cpp tag setup.sh built, written into the fleet home by setup.sh.
LLAMA_REF_FILE = "llama-cpp-version.txt"
# Untrained baselines are cached under the fleet home, one folder per key (see baseline_cache_key).
BASELINE_CACHE_DIR = "baselines"
CACHED_MODEL_FILE = "model.gguf"
CACHE_META_FILE = "meta.json"
MAX_ERROR_CHARS = 400
EXIT_CODES = {"done": 0, "stopped": 3, "failed": 1}


class JobError(ValueError):
    """The job file or the dataset is not usable."""


class Stopped(Exception):
    """SIGTERM or SIGINT arrived; the run unwinds and reports stage stopped."""


# ---------------------------------------------------------------- job parsing

def _int_field(raw, key, default, minimum):
    value = raw.get(key, default)
    if isinstance(value, bool) or not isinstance(value, int):
        raise JobError(f"{key} must be a whole number")
    if value < minimum:
        raise JobError(f"{key} must be at least {minimum}")
    return value


def _float_field(raw, key, default):
    value = raw.get(key, default)
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise JobError(f"{key} must be a number")
    if value <= 0:
        raise JobError(f"{key} must be greater than zero")
    return float(value)


def _text_field(raw, key):
    value = raw.get(key)
    if not isinstance(value, str) or not value.strip():
        raise JobError(f"{key} is required")
    return value.strip()


def parse_job(raw):
    """Validate a decoded job dict and return a complete job dict."""
    if not isinstance(raw, dict):
        raise JobError("the job file must contain a JSON object")

    job_dir = _text_field(raw, "jobDir")
    if not os.path.isabs(job_dir):
        raise JobError("jobDir must be an absolute path")
    quantization = raw.get("quantization", "q4_k_m")
    if quantization not in QUANTIZATIONS:
        raise JobError("quantization must be one of: " + ", ".join(QUANTIZATIONS))

    train = raw.get("train", True)
    if not isinstance(train, bool):
        raise JobError("train must be true or false")

    # A baseline exports the untrained model, so it needs no dataset.
    dataset = _text_field(raw, "datasetPath") if train else ""
    if train and not os.path.isabs(dataset):
        raise JobError("datasetPath must be an absolute path")

    return {
        "jobDir": job_dir,
        "baseModel": _text_field(raw, "baseModel"),
        "datasetPath": dataset,
        "maxSeqLength": _int_field(raw, "maxSeqLength", 2048, 64),
        "epochs": _int_field(raw, "epochs", 1, 1),
        "maxSteps": _int_field(raw, "maxSteps", 0, 0),
        "learningRate": _float_field(raw, "learningRate", 0.0002),
        "batchSize": _int_field(raw, "batchSize", 2, 1),
        "gradientAccumulation": _int_field(raw, "gradientAccumulation", 4, 1),
        "loraR": _int_field(raw, "loraR", 16, 1),
        "loraAlpha": _int_field(raw, "loraAlpha", 16, 1),
        "quantization": quantization,
        "train": train,
        "seed": _int_field(raw, "seed", 3407, 0),
    }


def load_job(path):
    """Read and validate the job file at path."""
    try:
        with open(path, "r", encoding="utf-8") as handle:
            raw = json.load(handle)
    except FileNotFoundError:
        raise JobError("job file not found")
    except json.JSONDecodeError as exc:
        raise JobError(f"job file is not valid JSON (line {exc.lineno})")
    return parse_job(raw)


# ------------------------------------------------------------ dataset checks

def validate_dataset(path):
    """Check a chat JSONL file and return its records as lists of messages.

    Each non-blank line must be {"messages": [{"role": ..., "content": ...}, ...]}
    with a known role and string content, and each record needs at least one
    user turn and one assistant turn.
    """
    records = []
    try:
        handle = open(path, "r", encoding="utf-8")
    except FileNotFoundError:
        raise JobError("dataset file not found")
    with handle:
        for number, line in enumerate(handle, start=1):
            if not line.strip():
                continue
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                raise JobError(f"dataset line {number} is not valid JSON")
            messages = row.get("messages") if isinstance(row, dict) else None
            if not isinstance(messages, list) or not messages:
                raise JobError(f"dataset line {number} needs a non-empty messages list")
            roles = set()
            for message in messages:
                if not isinstance(message, dict):
                    raise JobError(f"dataset line {number} has a message that is not an object")
                role = message.get("role")
                content = message.get("content")
                if role not in ROLES:
                    raise JobError(f"dataset line {number} has an unknown role")
                if not isinstance(content, str):
                    raise JobError(f"dataset line {number} has content that is not text")
                roles.add(role)
            if "user" not in roles or "assistant" not in roles:
                raise JobError(f"dataset line {number} needs a user and an assistant turn")
            records.append(messages)
    if not records:
        raise JobError("dataset has no records")
    return records


# ------------------------------------------------------------------- status

class StatusWriter:
    """Keeps the status fields and rewrites status.json atomically."""

    def __init__(self, job_dir, total_steps=0):
        self.job_dir = job_dir
        self.fields = {
            "stage": "starting",
            "step": 0,
            "totalSteps": total_steps,
            "loss": None,
            "message": "",
            "error": None,
            "ggufPath": None,
            "versions": None,
            "baselineCached": False,
        }
        self.write()

    def update(self, **changes):
        unknown = set(changes) - set(self.fields)
        if unknown:
            raise KeyError("unknown status field: " + ", ".join(sorted(unknown)))
        if "stage" in changes and changes["stage"] not in STAGES:
            raise ValueError("unknown stage: " + str(changes["stage"]))
        self.fields.update(changes)
        self.write()

    def write(self):
        document = dict(self.fields)
        document["updatedUtc"] = datetime.datetime.now(datetime.timezone.utc).strftime(
            "%Y-%m-%dT%H:%M:%SZ")
        os.makedirs(self.job_dir, exist_ok=True)
        descriptor, temp_path = tempfile.mkstemp(dir=self.job_dir, prefix=".status-", suffix=".tmp")
        try:
            with os.fdopen(descriptor, "w", encoding="utf-8") as handle:
                json.dump(document, handle, indent=2)
                handle.write("\n")
                handle.flush()
                os.fsync(handle.fileno())
            os.replace(temp_path, os.path.join(self.job_dir, "status.json"))
        except BaseException:
            if os.path.exists(temp_path):
                os.remove(temp_path)
            raise


def runner_versions(fleet_home):
    """The versions this run uses, for status.json. Nothing heavy is imported: unsloth and torch are read from their
    installed metadata, and llama.cpp from the tag setup.sh recorded. A version that cannot be found is None."""
    return {
        "unsloth": _package_version("unsloth"),
        "torch": _package_version("torch"),
        "llamaCpp": _recorded_llama_ref(fleet_home),
    }


def _package_version(name):
    try:
        return importlib.metadata.version(name)
    except importlib.metadata.PackageNotFoundError:
        return None


def _recorded_llama_ref(fleet_home):
    try:
        with open(os.path.join(fleet_home, LLAMA_REF_FILE), encoding="utf-8") as handle:
            return handle.read().strip() or None
    except OSError:
        return None


class Log:
    """Appends lines to train.log and echoes them to stdout."""

    def __init__(self, job_dir):
        self.path = os.path.join(job_dir, "train.log")
        os.makedirs(job_dir, exist_ok=True)

    def line(self, text):
        stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        entry = f"{stamp} {text}"
        with open(self.path, "a", encoding="utf-8") as handle:
            handle.write(entry + "\n")
        print(entry, flush=True)


def final_status_for_exception(exc):
    """Map an exception to the (stage, error) pair written at the end of a run."""
    if isinstance(exc, Stopped):
        return "stopped", None
    if is_out_of_memory(exc):
        return "failed", ("Out of GPU memory. Try a smaller batchSize or a shorter "
                          "maxSeqLength, then run again.")
    text = " ".join(str(exc).split()) or type(exc).__name__
    if len(text) > MAX_ERROR_CHARS:
        text = text[:MAX_ERROR_CHARS - 3] + "..."
    return "failed", text


def is_out_of_memory(exc):
    """True for a CUDA or host out-of-memory error, detected without importing torch."""
    names = {klass.__name__ for klass in type(exc).__mro__}
    if "OutOfMemoryError" in names:
        return True
    lowered = str(exc).lower()
    return "out of memory" in lowered or "cuda error: out of memory" in lowered


# ---------------------------------------------------------------- run pieces

def _install_signal_handlers():
    def handler(signum, _frame):
        raise Stopped(f"signal {signum}")

    signal.signal(signal.SIGTERM, handler)
    signal.signal(signal.SIGINT, handler)


def _kwargs_for(cls, **wanted):
    """Keep only the keyword arguments the installed library's class accepts."""
    import dataclasses
    names = {field.name for field in dataclasses.fields(cls)}
    return {key: value for key, value in wanted.items() if key in names}


def _render_texts(records, tokenizer):
    texts = []
    for messages in records:
        texts.append(tokenizer.apply_chat_template(
            messages, tokenize=False, add_generation_prompt=False))
    return texts


def _find_gguf(gguf_dir, quantization):
    """Return the absolute path of the exported GGUF for this quantization.

    Unsloth writes the GGUF files to "<dir>_gguf" beside the folder it is given,
    so that folder is searched first.
    """
    for folder in (gguf_dir + "_gguf", gguf_dir):
        if not os.path.isdir(folder):
            continue
        names = sorted(name for name in os.listdir(folder) if name.lower().endswith(".gguf"))
        matching = [name for name in names if quantization.lower() in name.lower()]
        # A vision projector is not the model.
        for name in matching or [name for name in names if "mmproj" not in name.lower()]:
            return os.path.abspath(os.path.join(folder, name))
    return None


# ------------------------------------------------------- baseline cache

# An untrained baseline is the same GGUF every time for the same base model, quantization and llama.cpp tag. Each one is kept in
# <fleet home>/baselines/<folder>/ as model.gguf plus meta.json. meta.json is written last, so an entry without it is never used.

def baseline_cache_key(base_model, quantization, llama_ref):
    """The parts that decide which untrained GGUF a baseline is, or None when no llama.cpp tag is recorded.

    Without the tag an entry could not tell a pin change from the same build, so nothing is cached.
    """
    if not llama_ref:
        return None
    return {"baseModel": base_model, "quantization": quantization, "llamaCpp": llama_ref}


def baseline_cache_folder(key):
    """The folder name of a key: base id, quantization and llama.cpp tag, with characters a folder name cannot hold replaced."""
    return "-".join(_safe_folder_part(key[name]) for name in ("baseModel", "quantization", "llamaCpp"))


def _safe_folder_part(text):
    return re.sub(r"[^A-Za-z0-9._-]", "_", text.replace("/", "--"))


def read_baseline_cache(entry_dir, key):
    """The cached GGUF path when meta.json matches key and the file is as big as meta says, else None."""
    meta = _read_json(os.path.join(entry_dir, CACHE_META_FILE))
    if not isinstance(meta, dict) or any(meta.get(name) != value for name, value in key.items()):
        return None
    model_path = os.path.join(entry_dir, CACHED_MODEL_FILE)
    try:
        size = os.path.getsize(model_path)
    except OSError:
        return None
    return model_path if meta.get("size") == size else None


def store_baseline(entry_dir, key, exported_path):
    """Copies an exported baseline GGUF into its cache entry, removes the export and returns the cached path.

    The old meta.json goes first and the new one is written last, so a half-written entry is never trusted.
    """
    os.makedirs(entry_dir, exist_ok=True)
    meta_path = os.path.join(entry_dir, CACHE_META_FILE)
    if os.path.exists(meta_path):
        os.remove(meta_path)
    model_path = os.path.join(entry_dir, CACHED_MODEL_FILE)
    _copy_file(exported_path, model_path)
    meta = dict(key)
    meta["size"] = os.path.getsize(model_path)
    meta["sha256"] = _sha256_of(model_path)
    meta["createdUtc"] = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    _write_json(meta_path, meta)
    os.remove(exported_path)
    return model_path


def _cache_baseline(entry_dir, key, exported_path, log):
    """Caches the exported baseline. A cache failure is logged and the export is used as it is: the job does not need the cache."""
    try:
        cached = store_baseline(entry_dir, key, exported_path)
    except OSError as exc:
        log.line(f"baseline cache not used: {exc}")
        return exported_path
    log.line(f"baseline cached: {cached}")
    return cached


def _copy_file(source, target):
    temp_path = target + ".tmp"
    shutil.copyfile(source, temp_path)
    os.replace(temp_path, target)


def _write_json(path, document):
    temp_path = path + ".tmp"
    with open(temp_path, "w", encoding="utf-8") as handle:
        json.dump(document, handle, indent=2)
        handle.write("\n")
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(temp_path, path)


def _read_json(path):
    try:
        with open(path, "r", encoding="utf-8") as handle:
            return json.load(handle)
    except (OSError, ValueError):
        return None


def _sha256_of(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def run_job(job, status, log, records):
    """Load, optionally train, save the adapter, export GGUF. Returns the GGUF path."""
    # Work from inside the fleet home so llama.cpp (looked up relative to the
    # current directory) and any scratch output never land in a source checkout.
    fleet_home = os.environ.get("FLEET_MODELLAB_HOME", DEFAULT_FLEET_HOME)
    os.makedirs(fleet_home, exist_ok=True)
    os.environ.setdefault("HF_HOME", os.path.join(fleet_home, "hf"))
    os.chdir(fleet_home)

    # Only an untrained baseline is cached: a trained model is never the same file twice.
    cache_key = None
    cache_dir = None
    if not job["train"]:
        cache_key = baseline_cache_key(job["baseModel"], job["quantization"], _recorded_llama_ref(fleet_home))
        if cache_key is None:
            log.line("baseline cache not used: no llama.cpp tag is recorded")
        else:
            cache_dir = os.path.join(fleet_home, BASELINE_CACHE_DIR, baseline_cache_folder(cache_key))
            cached = read_baseline_cache(cache_dir, cache_key)
            if cached is not None:
                # The hit skips loading the model, which needs the GPU and the whole download.
                log.line(f"baseline cache hit: {cached}")
                status.update(baselineCached=True)
                return cached
            log.line("baseline cache miss")

    from unsloth import FastLanguageModel, is_bfloat16_supported

    status.update(stage="loading", message=f"loading {job['baseModel']}")
    log.line(f"loading base model {job['baseModel']}")
    model, tokenizer = FastLanguageModel.from_pretrained(
        model_name=job["baseModel"],
        max_seq_length=job["maxSeqLength"],
        # Training runs in 4-bit to fit the card. An untrained export must stay unquantised:
        # the GGUF converter cannot read 4-bit weights.
        load_in_4bit=job["train"],
        dtype=None,
    )

    if job["train"]:
        model = FastLanguageModel.get_peft_model(
            model,
            r=job["loraR"],
            lora_alpha=job["loraAlpha"],
            use_gradient_checkpointing="unsloth",
            random_state=job["seed"],
            max_seq_length=job["maxSeqLength"],
        )
        texts = _render_texts(records, tokenizer)
        _train(job, status, log, model, tokenizer, texts, is_bfloat16_supported)

        status.update(stage="saving", message="saving LoRA adapter")
        adapter_dir = os.path.join(job["jobDir"], "lora")
        model.save_pretrained(adapter_dir)
        tokenizer.save_pretrained(adapter_dir)
        log.line(f"adapter saved to {adapter_dir}")
    else:
        log.line("train is false: exporting the untrained base model (baseline)")

    gguf_dir = os.path.join(job["jobDir"], "gguf")
    os.makedirs(gguf_dir, exist_ok=True)
    status.update(stage="exporting", message=f"exporting GGUF {job['quantization']}")
    log.line(f"exporting GGUF {job['quantization']} to {gguf_dir}")
    model.save_pretrained_gguf(gguf_dir, tokenizer, quantization_method=job["quantization"])

    gguf_path = _find_gguf(gguf_dir, job["quantization"])
    if gguf_path is None:
        raise RuntimeError("export finished but no .gguf file was found")
    if cache_dir is not None:
        gguf_path = _cache_baseline(cache_dir, cache_key, gguf_path, log)
    return gguf_path


def _train(job, status, log, model, tokenizer, texts, is_bfloat16_supported):
    import inspect

    from datasets import Dataset
    from transformers import TrainerCallback
    from trl import SFTConfig, SFTTrainer

    use_bf16 = is_bfloat16_supported()
    output_dir = os.path.join(job["jobDir"], "trainer-output")
    config_kwargs = _kwargs_for(
        SFTConfig,
        output_dir=output_dir,
        per_device_train_batch_size=job["batchSize"],
        gradient_accumulation_steps=job["gradientAccumulation"],
        num_train_epochs=job["epochs"],
        max_steps=job["maxSteps"] if job["maxSteps"] > 0 else -1,
        learning_rate=job["learningRate"],
        max_seq_length=job["maxSeqLength"],
        max_length=job["maxSeqLength"],
        dataset_text_field="text",
        logging_steps=1,
        seed=job["seed"],
        bf16=use_bf16,
        fp16=not use_bf16,
        report_to="none",
        optim="adamw_8bit",
        lr_scheduler_type="linear",
        warmup_steps=5,
        save_strategy="no",
    )
    config = SFTConfig(**config_kwargs)
    dataset = Dataset.from_dict({"text": texts})

    class StatusCallback(TrainerCallback):
        def on_train_begin(self, args, state, control, **kwargs):
            total = state.max_steps or 0
            status.update(stage="training", step=0, totalSteps=total,
                          message="training started")
            log.line(f"training started, total steps {total}")

        def on_log(self, args, state, control, logs=None, **kwargs):
            loss = (logs or {}).get("loss")
            # The closing summary entry carries no loss; keep the last one.
            changes = {"step": state.global_step,
                       "message": f"step {state.global_step} of {state.max_steps}"}
            if loss is not None:
                changes["loss"] = loss
            status.update(**changes)
            if loss is not None:
                log.line(f"step {state.global_step} loss {loss}")

    trainer_kwargs = {"model": model, "args": config, "train_dataset": dataset,
                      "callbacks": [StatusCallback()]}
    params = inspect.signature(SFTTrainer.__init__).parameters
    if "processing_class" in params:
        trainer_kwargs["processing_class"] = tokenizer
    else:
        trainer_kwargs["tokenizer"] = tokenizer
    trainer = SFTTrainer(**trainer_kwargs)
    trainer.train()


def run(job_path):
    """Entry point used by main(). Returns the exit code."""
    raw_text = None
    try:
        with open(job_path, "r", encoding="utf-8") as handle:
            raw_text = handle.read()
        job = load_job(job_path)
    except (OSError, JobError) as exc:
        job_dir = _job_dir_from_raw(raw_text)
        if job_dir:
            _write_failure(job_dir, str(exc))
        print(f"job error: {exc}", file=sys.stderr)
        return EXIT_CODES["failed"]

    job_dir = job["jobDir"]
    os.makedirs(job_dir, exist_ok=True)
    with open(os.path.join(job_dir, "runner.pid"), "w", encoding="utf-8") as handle:
        handle.write(str(os.getpid()) + "\n")
    log = Log(job_dir)
    _install_signal_handlers()

    status = StatusWriter(job_dir, total_steps=job["maxSteps"])
    status.update(versions=runner_versions(
        os.environ.get("FLEET_MODELLAB_HOME", DEFAULT_FLEET_HOME)))
    try:
        records = validate_dataset(job["datasetPath"]) if job["train"] else []
        log.line(f"job start: base {job['baseModel']}, train {job['train']}, "
                 f"quantization {job['quantization']}")
        gguf_path = run_job(job, status, log, records)
        status.update(stage="done", ggufPath=gguf_path, error=None,
                      message="GGUF ready")
        log.line(f"done: {gguf_path}")
        return EXIT_CODES["done"]
    except BaseException as exc:  # noqa: BLE001 - every failure must reach status.json
        stage, error = final_status_for_exception(exc)
        status.update(stage=stage, error=error, message=stage)
        log.line(f"{stage}: {error or 'stop requested'}")
        if stage == "failed" and not isinstance(exc, JobError):
            with open(log.path, "a", encoding="utf-8") as handle:
                traceback.print_exception(exc, file=handle)
        return EXIT_CODES.get(stage, EXIT_CODES["failed"])


def _job_dir_from_raw(raw_text):
    if not raw_text:
        return None
    try:
        value = json.loads(raw_text).get("jobDir")
    except (json.JSONDecodeError, AttributeError):
        return None
    if isinstance(value, str) and os.path.isabs(value):
        return value
    return None


def _write_failure(job_dir, message):
    try:
        StatusWriter(job_dir).update(stage="failed", error=message, message="failed")
    except OSError:
        pass


def main(argv=None):
    parser = argparse.ArgumentParser(description="Run one model lab job.")
    parser.add_argument("--job", required=True, help="path to the job JSON file")
    args = parser.parse_args(argv)
    return run(args.job)


if __name__ == "__main__":
    sys.exit(main())
