import assert from "node:assert/strict";
import { expandLayerBindings } from "./coverage-layers.mjs";
import { readFileSync } from "node:fs";
import test from "node:test";
import { checkApplicability, evaluate } from "./feature-coverage.mjs";

function readJson(relativePath) {
  return JSON.parse(readFileSync(new URL(relativePath, import.meta.url), "utf8"));
}

const destructorSearch = contract => contract.feature === "destructors" && contract.capability === "workspaceSymbols" && contract.layer === "session";

function featuresInFixture(name) {
  return readJson("./language-feature-registry.json").features
    .filter(feature => feature.anchors.some(anchor => anchor.fixture === name))
    .map(feature => ({ ...feature, anchors: feature.anchors.filter(a => a.fixture === name),
      requiredAssertions: expandLayerBindings(feature.requiredAssertions ?? [], "required assertion").filter(c => c.fixture === name) }));
}

function allocatorExperiment() {
  const name = "allocator-lifecycle";
  const path = `../tests/Xenon.LanguageServer.Tests/Fixtures/${name}`;
  const fixture = readJson(path + ".fixture.json");
  const expected = readJson(path + ".snapshot.json");
  const features = featuresInFixture(name);
  // This experiment exercises the validator with simulated observations. It does
  // not change the saved fixture, overwrite a snapshot, or modify the server.
  const observed = structuredClone(expected);
  const contracts = expandLayerBindings(readJson("./language-service-contracts.json")).filter(contract => contract.fixture === name);
  const check = () => evaluate(features, { [name]: { fixture, expected } }, { [name]: observed }, {}, contracts);
  return { fixture, expected, observed, check, features, contracts };
}

test("an unrelated struct completion cannot establish destructor coverage", () => {
  const { fixture, observed, check } = allocatorExperiment();
  const id = "co-newvalueValue";
  const query = fixture.steps.flatMap(step => step.queries).find(query => query.id === id);
  assert.equal(query.method, "textDocument/completion");
  assert.deepEqual(observed[id].map(item => [item.label, item.kind, item.detail]), [
    ["Value", 22, "Value · struct"],
  ]);
  assert.equal(check().destructors.completion.state, "MISSING");
});

test("registered but unexecuted workspace assertions and absent definitions are different outcomes", () => {
  const { check, observed, contracts } = allocatorExperiment();
  delete observed["ws-documentValue"];
  assert.equal(check().destructors.workspaceSymbols.layers.session.state, "NOT_RUN");
  contracts.splice(contracts.findIndex(destructorSearch), 1);
  const missing = check().destructors.workspaceSymbols;
  assert.equal(missing.layers.session.state, "MISSING");
  assert.equal(missing.evidence[0].assertions[0].id, "value-destructor-declaration");
});

test("relabelled and duplicate contracts cannot satisfy a reviewed obligation", () => {
  const { check, contracts } = allocatorExperiment();
  const index = contracts.findIndex(destructorSearch);
  const contract = contracts[index];
  contracts.push(structuredClone(contract));
  assert.throws(check, /Duplicate contract/);
  contracts.pop();
  for (const edit of [{ feature: "constructors" }, { capability: "hover" }, { fixture: "absent" },
    { query: "absent" }, { feature: "unknown" }, { capability: "unknown" }]) {
    contracts[index] = { ...contract, ...edit };
    assert.throws(check, /Invalid contract binding|Unregistered assertion|Duplicate contract/);
  }
});

test("a required capability cannot be waived by introducing a plausible-looking reason alone", () => {
  const { features } = allocatorExperiment();
  const feature = features.find(f => f.id === "destructors");
  const approved = readJson("./language-applicability.json");
  const inventory = Object.fromEntries(Object.entries(approved)
    .map(([reason, cells]) => [reason, cells.filter(c => c.startsWith(feature.id + "/"))])
    .filter(([, cells]) => cells.length));
  checkApplicability(inventory, [feature]);
  feature.notApplicable.workspaceSymbols = "A destructor has no searchable declaration.";
  assert.throws(() => checkApplicability(inventory, [feature]), /Unreviewed applicability change/);
  delete feature.notApplicable.workspaceSymbols;
  feature.notApplicable.signatureHelp = "................";
  assert.throws(() => checkApplicability(inventory, [feature]), /Unreviewed applicability change/);
});

test("duplicating a workspace request under a new ID cannot provide a second independent witness", () => {
  const { fixture, features, contracts, observed, check } = allocatorExperiment();
  const original = contracts.find(destructorSearch);
  const id = "search-again";
  const step = fixture.steps.find(s => s.queries.some(q => q.id === original.query));
  step.queries.push({ ...step.queries.find(q => q.id === original.query), id });
  observed[original.query] = observed[original.query].filter(s => s.name !== "~ChildValue");
  observed[id] = observed[original.query];
  const child = { ...original, query: id, assertions: [{ ...original.assertions[0], id: "child" }] };
  contracts.push(child);
  features.find(f => f.id === child.feature).requiredAssertions.push({
    fixture: child.fixture, capability: child.capability, layer: child.layer, query: id, ids: ["child"],
  });
  assert.throws(check, /Duplicate assertion witness/);
});

test("the destructor contract survives approval of an incomplete workspace symbol snapshot", () => {
  const { expected, observed, check } = allocatorExperiment();
  const id = "ws-documentValue";
  const before = check();
  assert.equal(before.destructors.workspaceSymbols.layers.session.state, "PASS");
  const isDestructor = symbol => symbol.name.startsWith("~");
  assert.deepEqual(observed[id].filter(isDestructor).map(symbol => symbol.name).sort(), ["~ChildValue", "~Value"]);
  observed[id] = observed[id].filter(symbol => !isDestructor(symbol));
  assert.equal(check().destructors.workspaceSymbols.layers.session.state, "FAIL");
  expected[id] = structuredClone(observed[id]);
  assert.equal(check().destructors.workspaceSymbols.layers.session.state, "FAIL");
});

test("a fixture selecting one completion cannot prove another item is absent", () => {
  const name = "public-api";
  const path = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + name;
  const fixture = readJson(path + ".fixture.json");
  const expected = readJson(path + ".snapshot.json");
  const features = featuresInFixture(name).filter(f => f.id === "free-functions");
  const query = "function-completion";
  const at = "fn.start";
  const contract = { feature: "free-functions", capability: "completion", layer: "session", fixture: name, query,
    assertions: [
      { id: "callable", kind: "completion", at, label: "Twice", itemKind: 3, detail: "int Twice(int n) · function" },
      { id: "invalid-keyword", kind: "forbiddenCompletion", at, label: "namespace" },
    ] };
  const evaluateCompletion = () => evaluate(features, { [name]: { fixture, expected } },
    { [name]: expected }, {}, [contract])["free-functions"].completion;
  features[0].requiredAssertions = [{ fixture: name, query, capability: "completion", layer: "session", ids: ["callable", "invalid-keyword"] }];
  assert.equal(evaluateCompletion().layers.session.state, "FAIL");
  contract.assertions.pop();
  assert.equal(evaluateCompletion().layers.session.state, "MISSING");
  features[0].requiredAssertions[0].ids.pop();
  assert.equal(evaluateCompletion().layers.session.state, "PASS");
});

test("an ignored rename parameter does not distinguish two hover requests", () => {
  const name = "public-api";
  const path = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + name;
  const fixture = readJson(path + ".fixture.json");
  const actual = readJson(path + ".snapshot.json");
  const features = featuresInFixture(name).filter(f => f.id === "free-functions");
  const step = fixture.steps.find(s => s.queries.some(q => q.id === "hover"));
  step.queries.push({ ...step.queries.find(q => q.id === "hover"), id: "again", newName: "ignored" });
  actual.again = actual.hover;
  const contracts = ["hover", "again"].map(query => ({ fixture: name, query, feature: "free-functions", capability: "hover",
    layer: "session", assertions: [{ id: query, kind: "hover", at: "fn.start", signature: "public int Twice(int n)" }] }));
  features[0].requiredAssertions = contracts.map(({fixture, query, capability, layer}) => ({fixture, query, capability, layer, ids: [query]}));
  assert.throws(() => evaluate(features, { [name]: { fixture } }, { [name]: actual }, {}, contracts), /Duplicate assertion witness/);
});
