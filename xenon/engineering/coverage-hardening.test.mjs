import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { evaluate } from "./feature-coverage.mjs";

function readJson(relativePath) {
  return JSON.parse(readFileSync(new URL(relativePath, import.meta.url), "utf8"));
}

function allocatorExperiment() {
  const name = "allocator-lifecycle";
  const path = `../tests/Xenon.LanguageServer.Tests/Fixtures/${name}`;
  const fixture = readJson(path + ".fixture.json");
  const expected = readJson(path + ".snapshot.json");
  const features = readJson("./language-feature-registry.json").features
    .filter(feature => feature.anchors.some(anchor => anchor.fixture === name));
  // This experiment exercises the validator with simulated observations. It does
  // not change the saved fixture, overwrite a snapshot, or modify the server.
  const observed = structuredClone(expected);
  const check = () => evaluate(features, { [name]: { fixture, expected } }, { [name]: observed }, {});
  return { fixture, expected, observed, check };
}

test("baseline: the struct completion item is credited to destructors", () => {
  const { fixture, observed, check } = allocatorExperiment();
  const id = "co-newvalueValue";
  const query = fixture.steps.flatMap(step => step.queries).find(query => query.id === id);
  assert.equal(query.method, "textDocument/completion");
  assert.deepEqual(observed[id].map(item => [item.label, item.kind, item.detail]), [
    ["Value", 22, "Value · struct"],
  ]);
  assert.deepEqual(check().destructors.completion.evidence, [
    { check: `allocator-lifecycle#${id}`, state: "Passing" },
  ]);
});

test("baseline: accepting a workspace symbol snapshot masks both missing destructors", () => {
  const { expected, observed, check } = allocatorExperiment();
  const id = "ws-documentValue";
  const before = check();
  assert.equal(before.destructors.workspaceSymbols.state, "Passing");
  const isDestructor = symbol => symbol.name.startsWith("~");
  assert.deepEqual(observed[id].filter(isDestructor).map(symbol => symbol.name).sort(), ["~ChildValue", "~Value"]);
  observed[id] = observed[id].filter(symbol => !isDestructor(symbol));
  assert.equal(check().destructors.workspaceSymbols.state, "Failing");
  expected[id] = structuredClone(observed[id]);
  assert.deepEqual(check(), before);
});
