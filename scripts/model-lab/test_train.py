#!/usr/bin/env python3
"""Unit tests for the pure parts of train.py: job parsing, dataset checks and status writing.

Run: python scripts/model-lab/test_train.py
These tests do not import torch, unsloth, trl or datasets.
"""

import json
import os
import sys
import tempfile
import unittest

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

    def test_reports_the_three_keys_even_when_nothing_is_recorded(self):
        versions = train.runner_versions(self._tmp.name)
        self.assertEqual(sorted(versions), ["llamaCpp", "torch", "unsloth"])
        self.assertIsNone(versions["llamaCpp"])

    def test_llama_cpp_is_the_tag_setup_recorded(self):
        _write_text(os.path.join(self._tmp.name, train.LLAMA_REF_FILE), "b13258\n")
        self.assertEqual(train.runner_versions(self._tmp.name)["llamaCpp"], "b13258")

    def test_a_blank_record_is_no_version(self):
        _write_text(os.path.join(self._tmp.name, train.LLAMA_REF_FILE), "  \n")
        self.assertIsNone(train.runner_versions(self._tmp.name)["llamaCpp"])

    def test_a_package_that_is_not_installed_is_none(self):
        self.assertIsNone(train._package_version("no-such-package-for-model-lab-tests"))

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
                    "ggufPath", "versions", "updatedUtc"):
            self.assertIn(key, document)
        self.assertEqual(document["stage"], "starting")
        self.assertEqual(document["totalSteps"], 10)
        self.assertIsNone(document["error"])
        self.assertIsNone(document["versions"])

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

if __name__ == "__main__":
    unittest.main(verbosity=2)
