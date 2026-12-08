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
  const contracts = readJson("./language-service-contracts.json").filter(contract => contract.fixture === name);
  const check = () => evaluate(features, { [name]: { fixture, expected } }, { [name]: observed }, {}, contracts);
  return { fixture, expected, observed, check };
}

test("an unrelated struct completion cannot establish destructor coverage", () => {
  const { fixture, observed, check } = allocatorExperiment();
  const id = "co-newvalueValue";
  const query = fixture.steps.flatMap(step => step.queries).find(query => query.id === id);
  assert.equal(query.method, "textDocument/completion");
  assert.deepEqual(observed[id].map(item => [item.label, item.kind, item.detail]), [
    ["Value", 22, "Value · struct"],
  ]);
  assert.equal(check().destructors.completion.state, "Missing coverage");
});

test("the destructor contract survives approval of an incomplete workspace symbol snapshot", () => {
  const { expected, observed, check } = allocatorExperiment();
  const id = "ws-documentValue";
  const before = check();
  assert.equal(before.destructors.workspaceSymbols.state, "Passing");
  const isDestructor = symbol => symbol.name.startsWith("~");
  assert.deepEqual(observed[id].filter(isDestructor).map(symbol => symbol.name).sort(), ["~ChildValue", "~Value"]);
  observed[id] = observed[id].filter(symbol => !isDestructor(symbol));
  assert.equal(check().destructors.workspaceSymbols.state, "Failing");
  expected[id] = structuredClone(observed[id]);
  assert.equal(check().destructors.workspaceSymbols.state, "Failing");
});

test("a fixture selecting one completion cannot prove another item is absent", () => {
  const name = "public-api";
  const path = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + name;
  const fixture = readJson(path + ".fixture.json");
  const expected = readJson(path + ".snapshot.json");
  const features = readJson("./language-feature-registry.json").features.filter(f => f.id === "free-functions");
  const query = "function-completion";
  const at = "fn.start";
  const contract = { feature: "free-functions", capability: "completion", layer: "lsp", fixture: name, query,
    assertions: [
      { id: "callable", kind: "completion", at, label: "Twice", itemKind: 3, detail: "int Twice(int n) · function" },
      { id: "invalid-keyword", kind: "forbiddenCompletion", at, label: "namespace" },
    ] };
  const evaluateCompletion = () => evaluate(features, { [name]: { fixture, expected } },
    { [name]: expected }, {}, [contract])["free-functions"].completion;
  assert.equal(evaluateCompletion().state, "Failing");
  contract.assertions.pop();
  assert.equal(evaluateCompletion().state, "Passing");
});
