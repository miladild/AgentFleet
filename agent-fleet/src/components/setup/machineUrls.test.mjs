import assert from "node:assert/strict";
import { test } from "node:test";
import { sameMachine } from "./machineUrls.ts";

test("the same host and port match with or without a scheme, ignoring host case", () => {
  assert.equal(sameMachine("http://Worker-A:11434", "worker-a"), true);
  assert.equal(sameMachine("worker-a:11434", "http://worker-a:11434/"), true);
});

test("a missing port means the Ollama port for http and 443 for https", () => {
  assert.equal(sameMachine("http://worker-a", "worker-a:11434"), true);
  assert.equal(sameMachine("https://worker-a", "worker-a:443"), true);
  assert.equal(sameMachine("https://worker-a", "worker-a:11434"), false);
});

test("different hosts or ports do not match, and an unreadable address never matches", () => {
  assert.equal(sameMachine("worker-a:11434", "worker-b:11434"), false);
  assert.equal(sameMachine("worker-a:11434", "worker-a:11435"), false);
  assert.equal(sameMachine("http://[bad", "http://[bad"), false);
});
