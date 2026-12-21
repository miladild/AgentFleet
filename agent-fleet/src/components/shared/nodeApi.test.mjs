import assert from "node:assert/strict";
import { test } from "node:test";
import { addressForApi, apiOf, isOllamaApi, ollamaAddressOf, switchAddress } from "./nodeApi.ts";

test("a machine with no engine setting, or an unknown one, is Ollama", () => {
  assert.equal(apiOf(undefined), "ollama");
  assert.equal(apiOf(" Magnitude "), "magnitude");
  assert.equal(apiOf("vllm"), "ollama");
  assert.equal(isOllamaApi(null), true);
  assert.equal(isOllamaApi("magnitude"), false);
});

test("an Ollama address keeps the old rules: its port by default and /v1 added", () => {
  assert.equal(addressForApi("gpu-box.lan"), "http://gpu-box.lan:11434/v1");
  assert.equal(addressForApi("http://gpu-box.lan:11434/v1/"), "http://gpu-box.lan:11434/v1");
  assert.equal(addressForApi("http://gpu-box.lan:8080/proxy"), "http://gpu-box.lan:8080/proxy/v1");
});

test("a Magnitude address gets its own port and the inference path", () => {
  assert.equal(addressForApi("gpu-box.lan", "magnitude"), "http://gpu-box.lan:10100/inference/v1");
  assert.equal(addressForApi("http://127.0.0.1:10100/v1", "magnitude"), "http://127.0.0.1:10100/inference/v1");
});

test("switching engines keeps the computer and moves a default port to the new engine's", () => {
  assert.equal(switchAddress("http://127.0.0.1:11434/v1", "ollama", "magnitude"), "http://127.0.0.1:10100/inference/v1");
  assert.equal(switchAddress("http://127.0.0.1:10100/inference/v1", "magnitude", null), "http://127.0.0.1:11434/v1");
  assert.equal(switchAddress("http://127.0.0.1:9000/v1", "ollama", "magnitude"), "http://127.0.0.1:9000/inference/v1");
});

test("downloads and the routing model on a Magnitude machine go to the Ollama beside it", () => {
  assert.equal(ollamaAddressOf("http://127.0.0.1:10100/inference/v1", "magnitude"), "http://127.0.0.1:11434/v1");
  assert.equal(ollamaAddressOf("http://gpu-box.lan:11434/v1", null), "http://gpu-box.lan:11434/v1");
});
