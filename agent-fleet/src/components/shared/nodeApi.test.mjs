import assert from "node:assert/strict";
import { test } from "node:test";
import {
  NODE_APIS,
  addressForApi,
  apiOf,
  engineLabel,
  exampleAddress,
  holdsOneModel,
  isOllamaApi,
  keyAdvice,
  ollamaAddressOf,
  servesOwnModel,
  switchAddress,
} from "./nodeApi.ts";

test("a machine with no engine setting, or an unknown one, is Ollama", () => {
  assert.equal(apiOf(undefined), "ollama");
  assert.equal(apiOf(" Magnitude "), "magnitude");
  assert.equal(apiOf(" Junie "), "junie");
  assert.equal(apiOf(" Strata "), "strata");
  assert.equal(apiOf("vllm"), "ollama");
  assert.equal(isOllamaApi(null), true);
  assert.equal(isOllamaApi("magnitude"), false);
  assert.equal(isOllamaApi("junie"), false);
  assert.equal(isOllamaApi("strata"), false);
});

test("Junie Local and Strata are offered as engines, after Magnitude", () => {
  assert.deepEqual(
    NODE_APIS.map((engine) => engine.value),
    ["ollama", "magnitude", "junie", "strata", "openai"],
  );
  assert.equal(engineLabel("junie"), "Junie Local");
  assert.equal(engineLabel("strata"), "Strata");
});

test("Magnitude, Junie Local and Strata are the engines that serve one model at a time", () => {
  assert.equal(holdsOneModel("magnitude"), true);
  assert.equal(holdsOneModel("junie"), true);
  assert.equal(holdsOneModel("strata"), true);
  assert.equal(holdsOneModel("ollama"), false);
  assert.equal(holdsOneModel("openai"), false);
  assert.equal(holdsOneModel(undefined), false);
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

test("a Junie Local address gets its own port and keeps the /v1 path", () => {
  assert.equal(addressForApi("127.0.0.1", "junie"), "http://127.0.0.1:19239/v1");
  assert.equal(addressForApi("http://127.0.0.1:19239", "junie"), "http://127.0.0.1:19239/v1");
  assert.equal(addressForApi("http://127.0.0.1:19239/v1/", "junie"), "http://127.0.0.1:19239/v1");
});

test("switching to or from Junie Local moves the default port and keeps a port the owner chose", () => {
  assert.equal(switchAddress("http://127.0.0.1:11434/v1", "ollama", "junie"), "http://127.0.0.1:19239/v1");
  assert.equal(switchAddress("http://127.0.0.1:19239/v1", "junie", null), "http://127.0.0.1:11434/v1");
  assert.equal(switchAddress("http://127.0.0.1:19239/v1", "junie", "magnitude"), "http://127.0.0.1:10100/inference/v1");
  assert.equal(switchAddress("http://127.0.0.1:10100/inference/v1", "magnitude", "junie"), "http://127.0.0.1:19239/v1");
  assert.equal(switchAddress("http://127.0.0.1:9000/v1", "ollama", "junie"), "http://127.0.0.1:9000/v1");
});

test("downloads and the routing model on a Junie Local machine go to the Ollama beside it", () => {
  assert.equal(ollamaAddressOf("http://127.0.0.1:19239/v1", "junie"), "http://127.0.0.1:11434/v1");
  assert.equal(ollamaAddressOf("http://gpu-box.lan:19239", "junie"), "http://gpu-box.lan:11434/v1");
});

test("only Junie Local and Strata serve a model of their own", () => {
  assert.deepEqual(NODE_APIS.map((engine) => engine.value).filter(servesOwnModel), ["junie", "strata"]);
});

test("a Strata address can be on any computer, with its own port and the /v1 path", () => {
  assert.equal(addressForApi("gpu-box.lan", "strata"), "http://gpu-box.lan:8080/v1");
  assert.equal(switchAddress("http://gpu-box.lan:11434/v1", "ollama", "strata"), "http://gpu-box.lan:8080/v1");
  assert.equal(switchAddress("http://gpu-box.lan:8080/v1", "strata", "magnitude"), "http://gpu-box.lan:10100/inference/v1");
  assert.equal(switchAddress("http://gpu-box.lan:9000/v1", "strata", null), "http://gpu-box.lan:9000/v1");
  assert.equal(ollamaAddressOf("http://gpu-box.lan:8080/v1", "strata"), "http://gpu-box.lan:11434/v1");
});

test("the empty address field shows an example for the engine", () => {
  assert.equal(exampleAddress(null), "http://host:11434/v1");
  assert.equal(exampleAddress("magnitude"), "http://host:10100/inference/v1");
  assert.equal(exampleAddress("junie"), "http://127.0.0.1:19239/v1");
  assert.equal(exampleAddress("strata"), "http://host:8080/v1");
});

test("a refused key is explained for the engine that asked for it", () => {
  assert.match(keyAdvice("junie"), /FLEET_JUNIE_API_KEY/);
  assert.match(keyAdvice("junie"), /127\.0\.0\.1/);
  assert.match(keyAdvice("magnitude"), /FLEET_MAGNITUDE_API_KEY/);
  assert.match(keyAdvice("strata"), /FLEET_STRATA_API_KEY/);
  assert.doesNotMatch(keyAdvice(null), /FLEET_/);
});
