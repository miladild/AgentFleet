#!/usr/bin/env python3
"""Unit tests for the pure parts of train.py: job parsing, dataset checks, status writing, the unsloth environment,
the llama.cpp build check, the baseline cache, scratch folders and the answer masking.

Run: python scripts/model-lab/test_train.py
These tests do not import torch, unsloth, trl or datasets: the masking tests put small fake modules in their place.
"""

import json
import os
import subprocess
import sys
import tempfile
import types
import unittest
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import train  # noqa: E402


def _abs(*parts):
    return os.path.join(tempfile.gettempdir(), *parts)


def _base_job(**overrides):
    job = {
        "jobDir": _abs("modellab-test", "job1"),
        "baseModel": "unsloth/Qwen2.5-0.5B-Instruct",
        "datasetPath": _abs("modellab-test", "data.jsonl"),
    }
    job.update(overrides)
    return job


def _write_text(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        handle.write(text)


class ParseJobTests(unittest.TestCase):
    def test_defaults_are_filled_in(self):
        job = train.parse_job(_base_job())
        self.assertEqual(job["maxSeqLength"], 2048)
        self.assertEqual(job["epochs"], 1)
        self.assertEqual(job["maxSteps"], 0)
        self.assertEqual(job["learningRate"], 0.0002)
        self.assertEqual(job["batchSize"], 2)
        self.assertEqual(job["gradientAccumulation"], 4)
        self.assertEqual(job["loraR"], 16)
        self.assertEqual(job["loraAlpha"], 16)
        self.assertEqual(job["quantization"], "q4_k_m")
        self.assertTrue(job["train"])
        self.assertEqual(job["seed"], 3407)

    def test_given_values_are_kept(self):
        job = train.parse_job(_base_job(maxSteps=30, train=False, quantization="q8_0",
                                        learningRate=0.001, seed=1))
        self.assertEqual(job["maxSteps"], 30)
        self.assertFalse(job["train"])
        self.assertEqual(job["quantization"], "q8_0")
        self.assertEqual(job["learningRate"], 0.001)
        self.assertEqual(job["seed"], 1)

    def test_missing_required_keys_are_refused(self):
        for key in ("jobDir", "baseModel", "datasetPath"):
            raw = _base_job()
            del raw[key]
            with self.assertRaises(train.JobError, msg=key):
                train.parse_job(raw)

    def test_blank_required_text_is_refused(self):
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(baseModel="   "))

    def test_relative_paths_are_refused(self):
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(jobDir="jobs/job1"))
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(datasetPath="data.jsonl"))

    def test_unknown_quantization_is_refused(self):
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(quantization="q2_k"))

    def test_train_must_be_a_real_boolean(self):
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(train="false"))

    def test_numbers_must_be_in_range(self):
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(maxSeqLength=16))
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(batchSize=0))
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(learningRate=0))
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(loraR=2.5))

    def test_booleans_are_not_accepted_as_numbers(self):
        with self.assertRaises(train.JobError):
            train.parse_job(_base_job(epochs=True))

    def test_non_object_is_refused(self):
        with self.assertRaises(train.JobError):
            train.parse_job(["not", "an", "object"])

    def test_load_job_reads_a_file_and_reports_bad_json(self):
        with tempfile.TemporaryDirectory() as tmp:
            good = os.path.join(tmp, "job.json")
            _write_text(good, json.dumps(_base_job()))
            self.assertEqual(train.load_job(good)["baseModel"], "unsloth/Qwen2.5-0.5B-Instruct")

            bad = os.path.join(tmp, "bad.json")
            _write_text(bad, "{not json")
            with self.assertRaises(train.JobError):
                train.load_job(bad)

            with self.assertRaises(train.JobError):
                train.load_job(os.path.join(tmp, "missing.json"))


class DatasetTests(unittest.TestCase):
    def _dataset(self, text):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        path = os.path.join(tmp.name, "data.jsonl")
        _write_text(path, text)
        return path

    def test_valid_dataset_returns_records(self):
        line = json.dumps({"messages": [
            {"role": "system", "content": "Be brief."},
            {"role": "user", "content": "Hi"},
            {"role": "assistant", "content": "Hello"},
        ]})
        records = train.validate_dataset(self._dataset(line + "\n\n" + line + "\n"))
        self.assertEqual(len(records), 2)
        self.assertEqual(records[0][2]["content"], "Hello")

    def test_tool_turns_are_allowed(self):
        line = json.dumps({"messages": [
            {"role": "user", "content": "weather?"},
            {"role": "assistant", "content": ""},
            {"role": "tool", "content": "sunny"},
            {"role": "assistant", "content": "It is sunny."},
        ]})
        self.assertEqual(len(train.validate_dataset(self._dataset(line))), 1)

    def test_missing_user_or_assistant_is_refused(self):
        no_user = json.dumps({"messages": [{"role": "assistant", "content": "x"}]})
        no_assistant = json.dumps({"messages": [{"role": "user", "content": "x"}]})
        with self.assertRaisesRegex(train.JobError, "user and an assistant"):
            train.validate_dataset(self._dataset(no_user))
        with self.assertRaisesRegex(train.JobError, "user and an assistant"):
            train.validate_dataset(self._dataset(no_assistant))

    def test_unknown_role_and_non_text_content_are_refused(self):
        bad_role = json.dumps({"messages": [{"role": "robot", "content": "x"}]})
        bad_content = json.dumps({"messages": [{"role": "user", "content": 5}]})
        with self.assertRaisesRegex(train.JobError, "unknown role"):
            train.validate_dataset(self._dataset(bad_role))
        with self.assertRaisesRegex(train.JobError, "not text"):
            train.validate_dataset(self._dataset(bad_content))

    def test_invalid_json_reports_the_line_number(self):
        good = json.dumps({"messages": [{"role": "user", "content": "a"},
                                        {"role": "assistant", "content": "b"}]})
        with self.assertRaisesRegex(train.JobError, "line 2"):
            train.validate_dataset(self._dataset(good + "\n{oops\n"))

    def test_empty_dataset_is_refused(self):
        with self.assertRaisesRegex(train.JobError, "no records"):
            train.validate_dataset(self._dataset("\n   \n"))

    def test_missing_file_is_refused(self):
        with self.assertRaises(train.JobError):
            train.validate_dataset(_abs("modellab-test", "does-not-exist.jsonl"))


class RunnerVersionsTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)

    def test_reports_the_four_keys_even_when_nothing_is_recorded(self):
        versions = train.runner_versions(self._tmp.name)
        self.assertEqual(sorted(versions), ["llamaCpp", "torch", "unsloth", "unslothZoo"])
        self.assertIsNone(versions["llamaCpp"])

    def test_llama_cpp_is_the_tag_setup_recorded(self):
        _write_text(os.path.join(self._tmp.name, train.LLAMA_REF_FILE), "b13258\n")
        self.assertEqual(train.runner_versions(self._tmp.name)["llamaCpp"], "b13258")

    def test_a_blank_record_is_no_version(self):
        _write_text(os.path.join(self._tmp.name, train.LLAMA_REF_FILE), "  \n")
        self.assertIsNone(train.runner_versions(self._tmp.name)["llamaCpp"])

    def test_a_package_that_is_not_installed_is_none(self):
        self.assertIsNone(train._package_version("no-such-package-for-model-lab-tests"))


class LlamaTagTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.home = self._tmp.name
        self.checkout = os.path.join(self.home, train.LLAMA_DIR_NAME)
        os.makedirs(self.checkout)

    def test_the_checkout_tag_is_used_when_no_file_was_recorded(self):
        completed = subprocess.CompletedProcess(args=[], returncode=0, stdout="b13258\n", stderr="")
        with mock.patch.object(train.subprocess, "run", return_value=completed) as run:
            self.assertEqual(train._recorded_llama_ref(self.home), "b13258")
        self.assertEqual(run.call_args[0][0][:4], ["git", "-C", self.checkout, "describe"])

    def test_a_checkout_on_no_tag_gives_no_version(self):
        completed = subprocess.CompletedProcess(args=[], returncode=128, stdout="", stderr="no tag")
        with mock.patch.object(train.subprocess, "run", return_value=completed):
            self.assertIsNone(train.llama_tag_from_checkout(self.checkout))

    def test_a_missing_checkout_or_git_gives_no_version(self):
        self.assertIsNone(train.llama_tag_from_checkout(os.path.join(self.home, "absent")))
        with mock.patch.object(train.subprocess, "run", side_effect=OSError("no git")):
            self.assertIsNone(train.llama_tag_from_checkout(self.checkout))

    def test_the_recorded_file_wins_over_the_checkout(self):
        _write_text(os.path.join(self.home, train.LLAMA_REF_FILE), "b13258\n")
        with mock.patch.object(train, "llama_tag_from_checkout") as from_checkout:
            self.assertEqual(train._recorded_llama_ref(self.home), "b13258")
        from_checkout.assert_not_called()


class UnslothEnvironmentTests(unittest.TestCase):
    def test_the_pinned_build_is_authoritative_and_downloads_are_off(self):
        env = train.unsloth_environment(os.path.join("home", "fleet"), os.path.join("home", "fleet", "scratch", "j"))
        build = os.path.join("home", "fleet", "llama.cpp")
        self.assertEqual(env["UNSLOTH_LLAMA_CPP_PATH"], build)
        self.assertEqual(env["UNSLOTH_LLAMA_CPP_SCRIPTS_DIR"], build)
        self.assertEqual(env["UNSLOTH_LLAMA_CPP_OFFLINE"], "1")
        self.assertEqual(env["UNSLOTH_AUTO_INSTALL"], "0")
        self.assertEqual(env["UNSLOTH_BNB_SHIM"], "1")
        self.assertEqual(env["UNSLOTH_DEFAULT_PACKING"], "0")

    def test_generated_caches_stay_in_the_job_scratch_folder(self):
        scratch = os.path.join("home", "fleet", "scratch", "job-x")
        env = train.unsloth_environment(os.path.join("home", "fleet"), scratch)
        self.assertEqual(os.path.dirname(env["UNSLOTH_COMPILE_LOCATION"]), scratch)

    def test_applying_sets_the_variables_and_drops_a_converter_tag(self):
        with mock.patch.dict(os.environ, {"UNSLOTH_LLAMA_CPP_CONVERTER_TAG": "b9999"}):
            train.apply_unsloth_environment(os.path.join("home", "fleet"), os.path.join("scratch", "j"))
            self.assertNotIn("UNSLOTH_LLAMA_CPP_CONVERTER_TAG", os.environ)
            self.assertEqual(os.environ["UNSLOTH_AUTO_INSTALL"], "0")
            self.assertEqual(os.environ["UNSLOTH_LLAMA_CPP_OFFLINE"], "1")


class LlamaBuildTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.home = self._tmp.name
        self.build = train.llama_dir(self.home)
        os.makedirs(self.build)

    def _complete_build(self):
        quantizer = os.path.join(self.build, train.LLAMA_QUANTIZER)
        _write_text(quantizer, "binary")
        os.chmod(quantizer, 0o755)
        _write_text(os.path.join(self.build, train.LLAMA_CONVERTER), "print('convert')")
        for name in train.LLAMA_CONVERTER_DIRS:
            os.makedirs(os.path.join(self.build, name))

    def test_an_empty_folder_names_every_missing_part(self):
        missing = train.missing_llama_parts(self.build)
        self.assertEqual(sorted(missing), ["conversion/", "convert_hf_to_gguf.py", "gguf-py/", "llama-quantize"])

    def test_a_complete_build_has_nothing_missing(self):
        self._complete_build()
        self.assertEqual(train.missing_llama_parts(self.build), [])
        train.check_llama_build(self.home)

    def test_a_missing_part_stops_the_run_with_a_clear_message(self):
        with self.assertRaisesRegex(RuntimeError, "setup.sh"):
            train.check_llama_build(self.home)


class JobScratchTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.home = self._tmp.name
        self.previous = os.getcwd()
        self.addCleanup(os.chdir, self.previous)

    def test_the_scratch_folder_is_the_working_folder_and_is_removed_after_success(self):
        with train.job_scratch(self.home) as scratch:
            self.assertTrue(os.path.isdir(scratch))
            self.assertEqual(os.path.realpath(os.getcwd()), os.path.realpath(scratch))
            self.assertEqual(os.path.dirname(scratch), os.path.join(self.home, train.SCRATCH_DIR))
            self.assertTrue(os.path.isdir(os.path.join(scratch, train.COMPILE_CACHE_DIR)))
            _write_text(os.path.join(scratch, train.COMPILE_CACHE_DIR, "x.py"), "")
        self.assertFalse(os.path.exists(scratch))
        self.assertEqual(os.path.realpath(os.getcwd()), os.path.realpath(self.previous))

    def test_the_scratch_folder_is_removed_after_a_failure_and_the_error_passes_through(self):
        with self.assertRaisesRegex(RuntimeError, "boom"):
            with train.job_scratch(self.home) as scratch:
                _write_text(os.path.join(scratch, "_unsloth_temporary_saved_buffers", "a.pt"), "")
                raise RuntimeError("boom")
        self.assertFalse(os.path.exists(scratch))
        self.assertEqual(os.path.realpath(os.getcwd()), os.path.realpath(self.previous))

    def test_other_runs_scratch_folders_are_left_alone(self):
        other = os.path.join(self.home, train.SCRATCH_DIR, "job-other")
        os.makedirs(other)
        with train.job_scratch(self.home):
            pass
        self.assertTrue(os.path.isdir(other))


class SweepScratchTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.home = os.path.join(self._tmp.name, "home")
        self.root = os.path.join(self.home, train.SCRATCH_DIR)
        self.log = mock.Mock()

    def _folder(self, *parts):
        path = os.path.join(self.root, *parts)
        _write_text(os.path.join(path, "weights.bin"), "x")
        return path

    def _sweep(self, *working_folders):
        with mock.patch.object(train, "working_folders", return_value=[os.path.realpath(path) for path in working_folders]):
            train.sweep_scratch(self.home, self.log)

    def _link(self, target, link):
        try:
            os.symlink(target, link, target_is_directory=True)
        except OSError:
            self.skipTest("this computer does not let the test make a link")

    def test_what_a_killed_run_left_is_removed_and_a_running_ones_folder_stays(self):
        left = self._folder("job-left")
        running = self._folder("job-running")
        deeper = self._folder("job-deeper")
        self._sweep("/", running, os.path.join(deeper, "cache"))
        self.assertFalse(os.path.exists(left))
        self.assertTrue(os.path.exists(os.path.join(running, "weights.bin")))
        self.assertTrue(os.path.exists(os.path.join(deeper, "weights.bin")))
        self.log.line.assert_called_once()

    def test_only_job_folders_of_the_scratch_folder_are_touched(self):
        other = self._folder("keep-me")
        outside = os.path.join(self.home, "job-outside")
        os.makedirs(outside)
        _write_text(os.path.join(self.root, "job-file"), "x")
        self._sweep("/")
        self.assertTrue(os.path.isdir(other))
        self.assertTrue(os.path.isdir(outside))
        self.assertTrue(os.path.isfile(os.path.join(self.root, "job-file")))

    def test_nothing_is_removed_when_the_running_processes_are_not_known(self):
        left = self._folder("job-left")
        self._sweep()
        self.assertTrue(os.path.isdir(left))

    def test_a_home_without_a_scratch_folder_is_fine(self):
        self._sweep("/")
        self.log.line.assert_not_called()

    def test_links_are_not_followed(self):
        target = os.path.join(self._tmp.name, "elsewhere")
        _write_text(os.path.join(target, "weights.bin"), "x")
        left = self._folder("job-left")
        self._link(target, os.path.join(self.root, "job-link"))
        self._link(target, os.path.join(left, "inner"))
        self._sweep("/")
        self.assertFalse(os.path.exists(left))
        self.assertTrue(os.path.islink(os.path.join(self.root, "job-link")))
        self.assertTrue(os.path.exists(os.path.join(target, "weights.bin")))

    def test_a_scratch_folder_that_is_itself_a_link_is_left_alone(self):
        target = os.path.join(self._tmp.name, "elsewhere")
        _write_text(os.path.join(target, "job-left", "weights.bin"), "x")
        os.makedirs(self.home)
        self._link(target, self.root)
        self._sweep("/")
        self.assertTrue(os.path.exists(os.path.join(target, "job-left", "weights.bin")))

    @unittest.skipUnless(os.path.isdir("/proc/self"), "needs /proc")
    def test_the_working_folder_of_this_process_is_known(self):
        self.assertIn(os.path.realpath(os.getcwd()), train.working_folders())


class RunJobBuildCheckTests(unittest.TestCase):
    def test_a_missing_pinned_build_fails_before_unsloth_is_imported(self):
        with tempfile.TemporaryDirectory() as tmp:
            job_dir = os.path.join(tmp, "job")
            job = {"jobDir": job_dir, "baseModel": "unsloth/Qwen3-0.6B", "quantization": "q4_k_m", "train": True}
            status = train.StatusWriter(job_dir)
            log = train.Log(job_dir)
            with mock.patch.dict(os.environ, {"FLEET_MODELLAB_HOME": os.path.join(tmp, "fleet")}), \
                    mock.patch.dict(sys.modules, {"unsloth": None}):
                with self.assertRaisesRegex(RuntimeError, "setup.sh"):
                    train.run_job(job, status, log, [])
            self.assertFalse(os.path.exists(os.path.join(tmp, "fleet", train.SCRATCH_DIR)))


class FindGgufTests(unittest.TestCase):
    def test_looks_in_the_sibling_folder_unsloth_writes_to(self):
        with tempfile.TemporaryDirectory() as root:
            gguf_dir = os.path.join(root, "gguf")
            os.makedirs(gguf_dir)
            os.makedirs(gguf_dir + "_gguf")
            expected = os.path.join(gguf_dir + "_gguf", "Model.Q8_0.gguf")
            open(expected, "w").close()
            self.assertEqual(train._find_gguf(gguf_dir, "q8_0"), os.path.abspath(expected))

    def test_returns_nothing_when_no_model_was_written(self):
        with tempfile.TemporaryDirectory() as root:
            self.assertIsNone(train._find_gguf(os.path.join(root, "gguf"), "q8_0"))


KEY = {"baseModel": "unsloth/Qwen3-0.6B", "quantization": "q4_k_m", "llamaCpp": "b13258",
       "unsloth": "2026.12.9", "unslothZoo": "2026.12.7"}
KEY_ARGS = ("unsloth/Qwen3-0.6B", "q4_k_m", "b13258", "2026.12.9", "2026.12.7")


class BaselineCacheKeyTests(unittest.TestCase):
    def test_the_key_holds_the_base_quantization_tag_and_both_versions(self):
        self.assertEqual(train.baseline_cache_key(*KEY_ARGS), KEY)

    def test_an_unknown_part_means_no_key(self):
        self.assertIsNone(train.baseline_cache_key(KEY_ARGS[0], KEY_ARGS[1], None, KEY_ARGS[3], KEY_ARGS[4]))
        self.assertIsNone(train.baseline_cache_key(KEY_ARGS[0], KEY_ARGS[1], "b13258", "", KEY_ARGS[4]))
        self.assertIsNone(train.baseline_cache_key(KEY_ARGS[0], KEY_ARGS[1], "b13258", KEY_ARGS[3], None))

    def test_folder_names_every_part_and_holds_no_slash(self):
        folder = train.baseline_cache_folder(KEY)
        self.assertEqual(folder, "unsloth--Qwen3-0.6B-q4_k_m-b13258-2026.12.9-2026.12.7")
        self.assertNotIn("/", folder)

    def test_a_new_tag_quantization_or_version_is_a_new_folder(self):
        base = train.baseline_cache_folder(KEY)
        self.assertNotEqual(base, train.baseline_cache_folder(dict(KEY, llamaCpp="b13300")))
        self.assertNotEqual(base, train.baseline_cache_folder(dict(KEY, quantization="q8_0")))
        self.assertNotEqual(base, train.baseline_cache_folder(dict(KEY, unsloth="2026.12.10")))
        self.assertNotEqual(base, train.baseline_cache_folder(dict(KEY, unslothZoo="2026.12.8")))


class BaselineCacheTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = tmp.name
        self.entry = os.path.join(self.root, "baselines", train.baseline_cache_folder(KEY))
        self.export = os.path.join(self.root, "export.gguf")
        _write_text(self.export, "gguf bytes")

    def _store(self):
        return train.store_baseline(self.entry, KEY, self.export)

    def _meta(self):
        with open(os.path.join(self.entry, train.CACHE_META_FILE), encoding="utf-8") as handle:
            return json.load(handle)

    def test_a_stored_baseline_is_a_hit_with_its_size_and_hash_recorded(self):
        cached = self._store()
        self.assertEqual(train.read_baseline_cache(self.entry, KEY), cached)
        meta = self._meta()
        self.assertEqual(meta["size"], len(b"gguf bytes"))
        self.assertEqual(len(meta["sha256"]), 64)
        self.assertEqual(meta["baseModel"], KEY["baseModel"])
        self.assertEqual(meta["unsloth"], KEY["unsloth"])

    def test_storing_moves_the_export_into_the_entry_and_leaves_no_temporary_files(self):
        self._store()
        self.assertFalse(os.path.exists(self.export))
        self.assertEqual(sorted(os.listdir(self.entry)), [train.CACHE_META_FILE, train.CACHED_MODEL_FILE])

    def test_a_missing_entry_is_a_miss(self):
        self.assertIsNone(train.read_baseline_cache(self.entry, KEY))

    def test_a_changed_llama_tag_in_the_meta_is_a_miss(self):
        self._store()
        meta = self._meta()
        meta["llamaCpp"] = "b13300"
        _write_text(os.path.join(self.entry, train.CACHE_META_FILE), json.dumps(meta))
        self.assertIsNone(train.read_baseline_cache(self.entry, KEY))

    def test_a_changed_unsloth_version_in_the_meta_is_a_miss(self):
        self._store()
        meta = self._meta()
        meta["unsloth"] = "2026.12.10"
        _write_text(os.path.join(self.entry, train.CACHE_META_FILE), json.dumps(meta))
        self.assertIsNone(train.read_baseline_cache(self.entry, KEY))

    def test_a_size_that_differs_from_meta_is_a_miss(self):
        self._store()
        _write_text(os.path.join(self.entry, train.CACHED_MODEL_FILE), "short")
        self.assertIsNone(train.read_baseline_cache(self.entry, KEY))

    def test_a_half_written_entry_without_meta_is_ignored(self):
        _write_text(os.path.join(self.entry, train.CACHED_MODEL_FILE), "gguf bytes")
        self.assertIsNone(train.read_baseline_cache(self.entry, KEY))

    def test_a_meta_file_that_is_not_json_is_a_miss(self):
        self._store()
        _write_text(os.path.join(self.entry, train.CACHE_META_FILE), "{half")
        self.assertIsNone(train.read_baseline_cache(self.entry, KEY))

    def test_restoring_over_an_entry_drops_its_old_meta_first(self):
        self._store()
        _write_text(self.export, "new bytes!")
        train.store_baseline(self.entry, KEY, self.export)
        self.assertEqual(self._meta()["size"], len(b"new bytes!"))
        self.assertIsNotNone(train.read_baseline_cache(self.entry, KEY))

    def test_a_cache_failure_keeps_the_export_for_the_job(self):
        log = mock.Mock()
        with mock.patch.object(train, "store_baseline", side_effect=OSError("disk full")):
            self.assertEqual(train._cache_baseline(self.entry, KEY, self.export, log), self.export)
        self.assertIn("disk full", log.line.call_args[0][0])


class BaselineCacheHitRunTests(unittest.TestCase):
    """run_job on a cached baseline returns the cached path before any model library is imported."""

    def test_a_hit_skips_loading_and_reports_the_cached_path(self):
        with tempfile.TemporaryDirectory() as tmp:
            fleet_home = os.path.join(tmp, "fleet")
            job_dir = os.path.join(tmp, "jobs", "baseline")
            _write_text(os.path.join(fleet_home, train.LLAMA_REF_FILE), "b13258\n")
            entry = os.path.join(fleet_home, train.BASELINE_CACHE_DIR, train.baseline_cache_folder(KEY))
            export = os.path.join(tmp, "export.gguf")
            _write_text(export, "gguf bytes")
            cached = train.store_baseline(entry, KEY, export)

            versions = {"unsloth": KEY["unsloth"], "unsloth_zoo": KEY["unslothZoo"]}
            job = {"jobDir": job_dir, "baseModel": KEY["baseModel"], "quantization": "q4_k_m", "train": False}
            status = train.StatusWriter(job_dir)
            log = train.Log(job_dir)
            # A None entry in sys.modules makes importing unsloth raise, so a hit that loads the model fails the test.
            with mock.patch.dict(os.environ, {"FLEET_MODELLAB_HOME": fleet_home}), \
                    mock.patch.dict(sys.modules, {"unsloth": None}), \
                    mock.patch.object(train, "_package_version", side_effect=versions.get):
                result = train.run_job(job, status, log, [])

            self.assertEqual(result, cached)
            with open(os.path.join(job_dir, "status.json"), encoding="utf-8") as handle:
                self.assertTrue(json.load(handle)["baselineCached"])
            with open(os.path.join(job_dir, "train.log"), encoding="utf-8") as handle:
                self.assertIn("baseline cache hit", handle.read())

    def test_an_unknown_unsloth_version_means_the_cache_is_not_used(self):
        with tempfile.TemporaryDirectory() as tmp:
            fleet_home = os.path.join(tmp, "fleet")
            job_dir = os.path.join(tmp, "jobs", "baseline")
            _write_text(os.path.join(fleet_home, train.LLAMA_REF_FILE), "b13258\n")
            job = {"jobDir": job_dir, "baseModel": KEY["baseModel"], "quantization": "q4_k_m", "train": False}
            status = train.StatusWriter(job_dir)
            log = train.Log(job_dir)
            with mock.patch.dict(os.environ, {"FLEET_MODELLAB_HOME": fleet_home}), \
                    mock.patch.object(train, "_package_version", return_value=None), \
                    mock.patch.object(train, "check_llama_build", side_effect=RuntimeError("stop here")):
                with self.assertRaisesRegex(RuntimeError, "stop here"):
                    train.run_job(job, status, log, [])
            with open(os.path.join(job_dir, "train.log"), encoding="utf-8") as handle:
                self.assertIn("baseline cache not used", handle.read())


class FourBitBackendTests(unittest.TestCase):
    def test_the_stand_in_is_named_when_it_is_active(self):
        self.assertEqual(train.four_bit_backend(True, None), train.SHIM_BACKEND)
        self.assertEqual(train.four_bit_backend(True, object()), train.SHIM_BACKEND)

    def test_bitsandbytes_is_named_when_it_is_loaded_without_the_stand_in(self):
        self.assertEqual(train.four_bit_backend(False, object()), "bitsandbytes")

    def test_none_is_named_when_neither_is_loaded(self):
        self.assertEqual(train.four_bit_backend(False, None), "none")

    def test_dtype_names_drop_the_torch_prefix(self):
        self.assertEqual(train.dtype_name("torch.bfloat16"), "bfloat16")
        self.assertIsNone(train.dtype_name(None))


class RowLengthTests(unittest.TestCase):
    def test_rows_over_the_limit_are_left_out_whole(self):
        kept, dropped = train.split_rows_by_length(["a", "b", "c"], [5, 9, 7], 7)
        self.assertEqual(kept, ["a", "c"])
        self.assertEqual(dropped, 1)

    def test_a_row_exactly_at_the_limit_is_kept(self):
        kept, dropped = train.split_rows_by_length(["a"], [64], 64)
        self.assertEqual((kept, dropped), (["a"], 0))

    def test_trainable_tokens_are_the_labels_that_are_not_ignored(self):
        self.assertEqual(train.count_trainable([[-100, 4, 5], [-100, -100], [7]]), 3)
        self.assertEqual(train.count_trainable([]), 0)


class FakeDataset:
    """The small part of a datasets.Dataset that the masking step uses."""

    def __init__(self, rows):
        self.rows = rows

    def __len__(self):
        return len(self.rows)

    def __getitem__(self, key):
        return [row[key] for row in self.rows]

    def filter(self, function):
        return FakeDataset([row for row in self.rows if function(row)])


class FakeTrainer:
    def __init__(self, rows):
        self.train_dataset = FakeDataset(rows)


def _fake_modules(parts_error=None):
    """Stand-ins for unsloth.chat_templates and unsloth_zoo.dataset_utils: the masker keeps each row's 'answer' labels."""
    chat_templates = types.ModuleType("unsloth.chat_templates")
    dataset_utils = types.ModuleType("unsloth_zoo.dataset_utils")

    def train_on_responses_only(trainer, instruction_part, response_part, tokenizer):
        trainer.train_dataset = FakeDataset([{"labels": row["answer"]} for row in trainer.train_dataset.rows])

    def get_chat_template_parts(tokenizer):
        if parts_error is not None:
            raise parts_error
        return "<|im_start|>user\n", "<|im_start|>assistant\n"

    chat_templates.train_on_responses_only = train_on_responses_only
    dataset_utils.get_chat_template_parts = get_chat_template_parts
    return {"unsloth.chat_templates": chat_templates, "unsloth_zoo.dataset_utils": dataset_utils}


class MaskToResponsesTests(unittest.TestCase):
    def setUp(self):
        self.log = mock.Mock()
        self.rows = [
            {"text": "a", "answer": [1, 2]},
            {"text": "b", "answer": [train.IGNORE_LABEL, train.IGNORE_LABEL]},
        ]

    def test_the_answers_are_trained_and_rows_without_one_are_left_out(self):
        trainer = FakeTrainer(self.rows)
        with mock.patch.dict(sys.modules, _fake_modules()):
            fields = train._mask_to_responses(trainer, object(), self.log)
        self.assertEqual(fields["lossMasking"], "responses-only")
        self.assertIsNone(fields["lossWarning"])
        self.assertEqual(fields["trainableTokens"], 2)
        self.assertEqual(fields["rowsDropped"], 1)
        self.assertEqual(len(trainer.train_dataset), 1)

    def test_missing_markers_fall_back_to_full_text_with_the_reason(self):
        trainer = FakeTrainer(self.rows)
        with mock.patch.dict(sys.modules, _fake_modules(parts_error=ValueError("no chat template"))):
            fields = train._mask_to_responses(trainer, object(), self.log)
        self.assertEqual(fields["lossMasking"], "full-text")
        self.assertIn("no chat template", fields["lossWarning"])
        self.assertIsNone(fields["trainableTokens"])
        self.assertEqual(len(trainer.train_dataset), 2)
        self.assertIn("WARNING", self.log.line.call_args[0][0])

    def test_a_dataset_with_no_trainable_tokens_fails_clearly(self):
        trainer = FakeTrainer([{"text": "b", "answer": [train.IGNORE_LABEL]}])
        with mock.patch.dict(sys.modules, _fake_modules()):
            with self.assertRaisesRegex(train.JobError, "no trainable tokens"):
                train._mask_to_responses(trainer, object(), self.log)


class StatusWriterTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.job_dir = os.path.join(self._tmp.name, "job")

    def _read(self):
        with open(os.path.join(self.job_dir, "status.json"), encoding="utf-8") as handle:
            return json.load(handle)

    def test_initial_status_has_every_field(self):
        train.StatusWriter(self.job_dir, total_steps=10)
        document = self._read()
        for key in ("stage", "step", "totalSteps", "loss", "message", "error",
                    "ggufPath", "versions", "updatedUtc", "quantBackend", "dtype",
                    "lossMasking", "lossWarning", "trainableTokens", "rowsDropped", "lossHistory"):
            self.assertIn(key, document)
        self.assertEqual(document["stage"], "starting")
        self.assertEqual(document["totalSteps"], 10)
        self.assertIsNone(document["error"])
        self.assertIsNone(document["versions"])
        self.assertEqual(document["rowsDropped"], 0)
        self.assertEqual(document["lossHistory"], [])

    def test_update_merges_fields_and_keeps_earlier_ones(self):
        writer = train.StatusWriter(self.job_dir)
        writer.update(stage="training", step=3, loss=1.25)
        writer.update(stage="done", ggufPath="/x/model.gguf")
        document = self._read()
        self.assertEqual(document["stage"], "done")
        self.assertEqual(document["step"], 3)
        self.assertEqual(document["loss"], 1.25)
        self.assertEqual(document["ggufPath"], "/x/model.gguf")

    def test_no_temporary_files_are_left_behind(self):
        writer = train.StatusWriter(self.job_dir)
        for step in range(5):
            writer.update(step=step)
        self.assertEqual(sorted(os.listdir(self.job_dir)), ["status.json"])

    def test_unknown_field_and_stage_are_refused(self):
        writer = train.StatusWriter(self.job_dir)
        with self.assertRaises(KeyError):
            writer.update(bogus=1)
        with self.assertRaises(ValueError):
            writer.update(stage="paused")

    def test_every_stage_name_is_accepted(self):
        writer = train.StatusWriter(self.job_dir)
        for stage in train.STAGES:
            writer.update(stage=stage)
            self.assertEqual(self._read()["stage"], stage)


class LossHistoryTests(unittest.TestCase):
    def test_every_step_is_kept_while_the_curve_is_short(self):
        history = train.LossHistory()
        history.add(1, 2.5)
        self.assertEqual(history.add(2, 1.5), {
            "loss": 1.5, "lossHistory": [{"step": 1, "loss": 2.5}, {"step": 2, "loss": 1.5}]})

    def test_a_long_curve_is_thinned_evenly_with_its_first_and_last_step(self):
        for count in (200, 201, 399, 5000):
            history = train.LossHistory()
            for step in range(1, count + 1):
                changes = history.add(step, 1.0)
            steps = [point["step"] for point in changes["lossHistory"]]
            self.assertEqual(len(steps), 200)
            self.assertEqual((steps[0], steps[-1]), (1, count))
            gaps = {later - earlier for earlier, later in zip(steps, steps[1:])}
            self.assertGreaterEqual(min(gaps), 1)
            self.assertLessEqual(max(gaps) - min(gaps), 1)

    def test_an_entry_without_a_usable_loss_changes_nothing(self):
        history = train.LossHistory()
        for loss in (None, float("nan"), float("inf")):
            self.assertEqual(history.add(1, loss), {})


class FinalStatusTests(unittest.TestCase):
    def test_stop_maps_to_stopped(self):
        self.assertEqual(train.final_status_for_exception(train.Stopped("signal 15")),
                         ("stopped", None))

    def test_generic_error_is_failed_with_its_message(self):
        stage, error = train.final_status_for_exception(RuntimeError("disk is full"))
        self.assertEqual(stage, "failed")
        self.assertEqual(error, "disk is full")

    def test_long_error_is_shortened(self):
        _, error = train.final_status_for_exception(RuntimeError("x" * 1000))
        self.assertLessEqual(len(error), train.MAX_ERROR_CHARS)
        self.assertTrue(error.endswith("..."))

    def test_out_of_memory_gets_a_plain_hint(self):
        class OutOfMemoryError(RuntimeError):
            pass

        stage, error = train.final_status_for_exception(OutOfMemoryError("CUDA"))
        self.assertEqual(stage, "failed")
        self.assertIn("smaller batchSize", error)
        self.assertIn("maxSeqLength", error)

    def test_out_of_memory_text_is_detected(self):
        self.assertTrue(train.is_out_of_memory(RuntimeError("CUDA out of memory. Tried to allocate")))
        self.assertFalse(train.is_out_of_memory(RuntimeError("file not found")))


class RunFailureTests(unittest.TestCase):
    def test_bad_job_file_writes_failed_status_without_heavy_imports(self):
        with tempfile.TemporaryDirectory() as tmp:
            job_dir = os.path.join(tmp, "job")
            job_path = os.path.join(tmp, "job.json")
            _write_text(job_path, json.dumps({"jobDir": job_dir, "baseModel": "",
                                              "datasetPath": _abs("x.jsonl")}))
            code = train.run(job_path)
            self.assertEqual(code, 1)
            with open(os.path.join(job_dir, "status.json"), encoding="utf-8") as handle:
                document = json.load(handle)
            self.assertEqual(document["stage"], "failed")
            self.assertIn("baseModel", document["error"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
