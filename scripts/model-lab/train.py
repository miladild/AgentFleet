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

Before unsloth is imported, the runner points it at the llama.cpp build that
setup.sh made in the fleet home, turns off its downloads and installs, picks the
4-bit backend, and gives the job its own scratch folder (see unsloth_environment).
"""

import argparse
import contextlib
import datetime
import hashlib
import importlib.metadata
import json
import math
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import traceback

STAGES = ("starting", "loading", "training", "saving", "exporting",
          "done", "failed", "stopped")
ROLES = ("system", "user", "assistant", "tool")
QUANTIZATIONS = ("q4_k_m", "q5_k_m", "q8_0", "f16")
DEFAULT_FLEET_HOME = os.path.join(os.path.expanduser("~"), "fleet-modellab")
# The llama.cpp checkout setup.sh builds and unsloth is pointed at.
LLAMA_DIR_NAME = "llama.cpp"
# The tag setup.sh built, written beside the checkout. Older environments lack it: the checkout's exact tag is used then.
LLAMA_REF_FILE = "llama-cpp-version.txt"
# Parts of the llama.cpp build that GGUF export needs (see missing_llama_parts).
LLAMA_QUANTIZER = "llama-quantize"
LLAMA_CONVERTER = "convert_hf_to_gguf.py"
LLAMA_CONVERTER_DIRS = ("conversion", "gguf-py")
# Untrained baselines are cached under the fleet home, one folder per key (see baseline_cache_key).
BASELINE_CACHE_DIR = "baselines"
CACHE_KEY_FOLDER_PARTS = ("baseModel", "quantization", "llamaCpp", "unsloth", "unslothZoo")
CACHED_MODEL_FILE = "model.gguf"
CACHE_META_FILE = "meta.json"
# Each run works in its own folder under the fleet home; it is removed when the run ends. A run that was killed leaves
# it behind, so the next run removes it (see sweep_scratch).
SCRATCH_DIR = "scratch"
SCRATCH_PREFIX = "job-"
SAVED_BUFFERS_DIR = "_unsloth_temporary_saved_buffers"
COMPILE_CACHE_DIR = "unsloth_compiled_cache"
# The 4-bit backend is chosen, not left to unsloth: its own NF4 stand-in (1 = always use it).
SHIM_BACKEND = "unsloth-nf4-shim"
BNB_SHIM_SETTING = "1"
# Labels with this value carry no loss (the value the masking step writes).
IGNORE_LABEL = -100
MAX_ERROR_CHARS = 400
# The most points of the loss history that status.json holds; a longer run is thinned.
MAX_LOSS_POINTS = 200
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
            # The loss at each step, oldest first: [{"step": 1, "loss": 2.5}, ...]; at most MAX_LOSS_POINTS.
            "lossHistory": [],
            "message": "",
            "error": None,
            "ggufPath": None,
            "versions": None,
            "baselineCached": False,
            # What ran: the 4-bit kernels (None for an untrained baseline), the model dtype once loaded,
            # and how the loss was set up (responses-only, or full-text with the reason in lossWarning).
            "quantBackend": None,
            "dtype": None,
            "lossMasking": None,
            "lossWarning": None,
            "trainableTokens": None,
            "rowsDropped": 0,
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


def thin_points(points, limit=MAX_LOSS_POINTS):
    """At most limit of the points, spread evenly over them. The first and the last are always kept."""
    if len(points) <= limit:
        return list(points)
    last = len(points) - 1
    return [points[round(index * last / (limit - 1))] for index in range(limit)]


class LossHistory:
    """Collects the loss of every step, so that status.json shows the whole curve and not only what a reader happened to see."""

    def __init__(self):
        self._points = []

    def add(self, step, loss):
        """The status fields after a step was logged. A loss that is not a number has no place in JSON and is left out."""
        if loss is None or not math.isfinite(loss):
            return {}
        self._points.append({"step": step, "loss": loss})
        return {"loss": loss, "lossHistory": thin_points(self._points)}


def fleet_home_path():
    return os.environ.get("FLEET_MODELLAB_HOME", DEFAULT_FLEET_HOME)


def runner_versions(fleet_home):
    """The versions this run uses, for status.json. Nothing heavy is imported: unsloth, unsloth_zoo and torch are read
    from their installed metadata, and llama.cpp from the tag setup.sh recorded. A version that cannot be found is None."""
    return {
        "unsloth": _package_version("unsloth"),
        "unslothZoo": _package_version("unsloth_zoo"),
        "torch": _package_version("torch"),
        "llamaCpp": _recorded_llama_ref(fleet_home),
    }


def _package_version(name):
    try:
        return importlib.metadata.version(name)
    except importlib.metadata.PackageNotFoundError:
        return None


def llama_dir(fleet_home):
    return os.path.join(fleet_home, LLAMA_DIR_NAME)


def _recorded_llama_ref(fleet_home):
    """The llama.cpp tag setup.sh recorded, else the exact tag of the checkout. Nothing is guessed: no exact tag, no answer."""
    try:
        with open(os.path.join(fleet_home, LLAMA_REF_FILE), encoding="utf-8") as handle:
            recorded = handle.read().strip()
    except OSError:
        recorded = ""
    return recorded or llama_tag_from_checkout(llama_dir(fleet_home))


def llama_tag_from_checkout(checkout):
    """The exact tag the llama.cpp checkout is on, or None when it is on no tag or is not a git checkout."""
    if not os.path.isdir(checkout):
        return None
    try:
        result = subprocess.run(["git", "-C", checkout, "describe", "--tags", "--exact-match"],
                                capture_output=True, text=True, timeout=30, check=False)
    except (OSError, subprocess.SubprocessError):
        return None
    if result.returncode != 0:
        return None
    return result.stdout.strip() or None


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


# ------------------------------------------------------- unsloth environment

def unsloth_environment(fleet_home, scratch_dir):
    """The environment unsloth reads at import: every llama.cpp file comes from the pinned build in the fleet home,
    nothing is downloaded or installed at run time, the 4-bit kernels are chosen here, and the generated caches go to
    the job's scratch folder."""
    build = llama_dir(fleet_home)
    return {
        "UNSLOTH_LLAMA_CPP_PATH": build,
        "UNSLOTH_LLAMA_CPP_SCRIPTS_DIR": build,
        "UNSLOTH_LLAMA_CPP_OFFLINE": "1",
        "UNSLOTH_AUTO_INSTALL": "0",
        "UNSLOTH_BNB_SHIM": BNB_SHIM_SETTING,
        # Default packing would join several examples into one row, which breaks the per-example answer masking.
        "UNSLOTH_DEFAULT_PACKING": "0",
        "UNSLOTH_COMPILE_LOCATION": os.path.join(scratch_dir, COMPILE_CACHE_DIR),
    }


# A converter tag would be taken over the pinned folder by unsloth's own rules: removed, so the pin is the only source.
UNSLOTH_VARIABLES_TO_UNSET = ("UNSLOTH_LLAMA_CPP_CONVERTER_TAG",)


def apply_unsloth_environment(fleet_home, scratch_dir):
    """Sets the unsloth environment. Must run before unsloth or unsloth_zoo is imported."""
    for name in UNSLOTH_VARIABLES_TO_UNSET:
        os.environ.pop(name, None)
    os.environ.update(unsloth_environment(fleet_home, scratch_dir))


def missing_llama_parts(build_dir):
    """The parts of the pinned llama.cpp build that GGUF export needs and that are not there."""
    missing = []
    quantizer = os.path.join(build_dir, LLAMA_QUANTIZER)
    if not (os.path.isfile(quantizer) and os.access(quantizer, os.X_OK)):
        missing.append(LLAMA_QUANTIZER)
    if not os.path.isfile(os.path.join(build_dir, LLAMA_CONVERTER)):
        missing.append(LLAMA_CONVERTER)
    missing.extend(name + "/" for name in LLAMA_CONVERTER_DIRS
                   if not os.path.isdir(os.path.join(build_dir, name)))
    return missing


def check_llama_build(fleet_home):
    """Refuses to run when the pinned build is incomplete. unsloth would otherwise download a build of its own."""
    build = llama_dir(fleet_home)
    missing = missing_llama_parts(build)
    if missing:
        raise RuntimeError(f"the pinned llama.cpp build in {build} is missing {', '.join(missing)}; "
                           "run scripts/model-lab/setup.sh to build it (the runner never downloads one)")


@contextlib.contextmanager
def job_scratch(fleet_home):
    """A private folder for one run: the working folder while it runs, removed afterwards on success and on failure."""
    root = os.path.join(fleet_home, SCRATCH_DIR)
    os.makedirs(root, exist_ok=True)
    path = tempfile.mkdtemp(prefix=SCRATCH_PREFIX, dir=root)
    # unsloth's generated modules go here (UNSLOTH_COMPILE_LOCATION); created now, so it exists before the import.
    os.makedirs(os.path.join(path, COMPILE_CACHE_DIR), exist_ok=True)
    previous = os.getcwd()
    try:
        os.chdir(path)
        yield path
    finally:
        os.chdir(previous)
        shutil.rmtree(path, ignore_errors=True)


def working_folders():
    """The working folder of every running process that can be read. Empty where there is no /proc."""
    folders = []
    try:
        processes = [name for name in os.listdir("/proc") if name.isdigit()]
    except OSError:
        return folders
    for process in processes:
        try:
            folders.append(os.readlink(f"/proc/{process}/cwd"))
        except OSError:
            pass  # It ended just now, or it belongs to another user.
    return folders


def sweep_scratch(fleet_home, log):
    """Removes the job folders in the scratch folder that a killed run left behind. A run works inside its folder, so a
    folder that no process works in belongs to none. Links are never followed, and nothing outside is touched."""
    root = os.path.join(fleet_home, SCRATCH_DIR)
    in_use = working_folders()
    if not in_use or os.path.islink(root) or not os.path.isdir(root):
        return
    with os.scandir(root) as entries:
        left = [entry.path for entry in entries
                if entry.name.startswith(SCRATCH_PREFIX) and entry.is_dir(follow_symlinks=False)]
    for path in left:
        real = os.path.realpath(path)
        if any(folder == real or folder.startswith(real + os.sep) for folder in in_use):
            continue
        shutil.rmtree(path, ignore_errors=True)
        log.line(f"removed the scratch folder of a run that was cut off: {path}")


def four_bit_backend(shim_active, bitsandbytes_module):
    """The 4-bit kernels that ran: unsloth's stand-in when it is active, else bitsandbytes when it is loaded, else none."""
    if shim_active:
        return SHIM_BACKEND
    if bitsandbytes_module is not None:
        return "bitsandbytes"
    return "none"


def dtype_name(dtype):
    """'bfloat16' for torch.bfloat16; None when the model reports no dtype."""
    if dtype is None:
        return None
    return str(dtype).replace("torch.", "", 1)


# ------------------------------------------------------- baseline cache

# An untrained baseline is the same GGUF every time for the same base model, quantization, llama.cpp tag and unsloth
# versions. Each one is kept in <fleet home>/baselines/<folder>/ as model.gguf plus meta.json. meta.json is written last,
# so an entry without it is never used.

def baseline_cache_key(base_model, quantization, llama_ref, unsloth_version, zoo_version):
    """The parts that decide which untrained GGUF a baseline is, or None when any part is unknown.

    The unsloth and unsloth_zoo versions are in the key, so an update invalidates the cache.
    """
    key = {"baseModel": base_model, "quantization": quantization, "llamaCpp": llama_ref,
           "unsloth": unsloth_version, "unslothZoo": zoo_version}
    if not all(key.values()):
        return None
    return key


def baseline_cache_folder(key):
    """The folder name of a key: each part, with characters a folder name cannot hold replaced."""
    return "-".join(_safe_folder_part(key[name]) for name in CACHE_KEY_FOLDER_PARTS)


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


def split_rows_by_length(texts, lengths, max_length):
    """Keeps the texts whose token count fits max_length. Returns (kept texts, number left out).

    A longer example would be cut by the trainer, and a cut answer teaches a truncated reply, so it is left out whole.
    """
    kept = [text for text, length in zip(texts, lengths) if length <= max_length]
    return kept, len(texts) - len(kept)


def count_trainable(label_rows):
    """The tokens that carry loss: every label that is not the ignore index."""
    return sum(1 for labels in label_rows for label in labels if label != IGNORE_LABEL)


def run_job(job, status, log, records):
    """Load, optionally train, save the adapter, export GGUF. Returns the GGUF path."""
    fleet_home = fleet_home_path()
    os.makedirs(fleet_home, exist_ok=True)
    os.environ.setdefault("HF_HOME", os.path.join(fleet_home, "hf"))

    # Only an untrained baseline is cached: a trained model is never the same file twice.
    cache_key = None
    cache_dir = None
    if not job["train"]:
        cache_key = baseline_cache_key(job["baseModel"], job["quantization"], _recorded_llama_ref(fleet_home),
                                       _package_version("unsloth"), _package_version("unsloth_zoo"))
        if cache_key is None:
            log.line("baseline cache not used: the llama.cpp tag or the unsloth or unsloth_zoo version is unknown")
        else:
            cache_dir = os.path.join(fleet_home, BASELINE_CACHE_DIR, baseline_cache_folder(cache_key))
            cached = read_baseline_cache(cache_dir, cache_key)
            if cached is not None:
                # The hit skips loading the model, which needs the GPU and the whole download.
                log.line(f"baseline cache hit: {cached}")
                status.update(baselineCached=True)
                return cached
            log.line("baseline cache miss")

    check_llama_build(fleet_home)
    with job_scratch(fleet_home) as scratch:
        apply_unsloth_environment(fleet_home, scratch)

        from unsloth import FastLanguageModel, is_bfloat16_supported
        from unsloth.bnb_shim import is_active as shim_is_active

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
        status.update(dtype=dtype_name(getattr(model, "dtype", None)))

        if job["train"]:
            status.update(quantBackend=four_bit_backend(shim_is_active(), sys.modules.get("bitsandbytes")))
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
        model.save_pretrained_gguf(gguf_dir, tokenizer, quantization_method=job["quantization"],
                                   temporary_location=os.path.join(scratch, SAVED_BUFFERS_DIR))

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

    lengths = [len(tokenizer(text, add_special_tokens=False)["input_ids"]) for text in texts]
    texts, too_long = split_rows_by_length(texts, lengths, job["maxSeqLength"])
    if not texts:
        raise JobError(f"every example is longer than maxSeqLength ({job['maxSeqLength']} tokens); "
                       "raise maxSeqLength or shorten the examples")
    if too_long:
        log.line(f"{too_long} examples longer than {job['maxSeqLength']} tokens are left out")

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
        packing=False,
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

    history = LossHistory()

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
            changes.update(history.add(state.global_step, loss))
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

    masking = _mask_to_responses(trainer, tokenizer, log)
    masking["rowsDropped"] += too_long
    status.update(**masking)
    trainer.train()


def _mask_to_responses(trainer, tokenizer, log):
    """Trains on the assistant turns only. Returns the status fields that say what was done.

    unsloth's train_on_responses_only masks every token outside an assistant turn, system and user turns and tool
    results included. When the chat template gives no markers, or the masking fails, the whole text is trained on
    instead and the reason is recorded. A run with no trainable tokens left cannot learn anything, so it fails.
    """
    try:
        from unsloth.chat_templates import train_on_responses_only
        from unsloth_zoo.dataset_utils import get_chat_template_parts
        instruction_part, response_part = get_chat_template_parts(tokenizer)
        train_on_responses_only(trainer, instruction_part=instruction_part,
                                response_part=response_part, tokenizer=tokenizer)
    except Exception as exc:  # no markers in the template, or a masker that cannot handle this tokenizer
        warning = "training on the full text, not the answers only: " + " ".join(str(exc).split())
        warning = warning[:MAX_ERROR_CHARS]
        log.line("WARNING " + warning)
        return {"lossMasking": "full-text", "lossWarning": warning, "trainableTokens": None, "rowsDropped": 0}

    dataset = trainer.train_dataset
    # A row whose answer was all masked (for example, no assistant turn) adds nothing to the loss; it is left out.
    trainer.train_dataset = dataset.filter(lambda row: any(label != IGNORE_LABEL for label in row["labels"]))
    kept = len(trainer.train_dataset)
    if kept == 0:
        raise JobError("masking to the assistant turns left no trainable tokens; "
                       "check the dataset and the chat template")
    trainable = count_trainable(trainer.train_dataset["labels"])
    log.line(f"training on the assistant turns only: markers {instruction_part!r} and {response_part!r}, "
             f"{trainable} trainable tokens in {kept} rows")
    return {"lossMasking": "responses-only", "lossWarning": None, "trainableTokens": trainable,
            "rowsDropped": len(dataset) - kept}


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
    status.update(versions=runner_versions(fleet_home_path()))
    try:
        sweep_scratch(fleet_home_path(), log)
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
