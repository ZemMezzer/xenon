import test from "node:test";
import assert from "node:assert/strict";
import { checkInventory, evaluate } from "./feature-coverage.mjs";

test("deleting a registry row and all of its fixtures cannot erase a language requirement", () => {
  const families = { members: ["fields", "indexers"] };
  assert.throws(() => checkInventory(families, [{ id: "fields" }]), /missing: indexers/);
  assert.throws(() => checkInventory(families, [{ id: "typo" }]), /unlisted: typo/);
  checkInventory(families, [{ id: "indexers" }, { id: "fields" }]);
});

function input() {
  const features = [{ id: "fields", name: "Fields", notApplicable: { signatureHelp: "Field access does not invoke a callable." },
    anchors: [{ fixture: "sample", query: "resolved", node: "FieldDeclaration", editorKind: "Field", symbol: "int Item" }] }];
  const query = { id: "resolved", method: "compiler", at: "field", features: ["fields"] };
  const expected = { resolved: { diagnostics: [], symbol: "int Item", editorKind: "Field", nodes: ["FieldDeclaration"],
    tokenStart: 4, tokenKind: "IdentifierToken", spelling: "Item" } };
  const cases = { sample: { fixture: { files: { "main.xe": "int /*@field*//*@same*/It/*@inside*/em;" },
    steps: [{ file: "main.xe", queries: [query] }] }, expected } };
  const results = { sample: structuredClone(expected) };
  return { features, cases, results, query, expected, check: () => evaluate(features, cases, results, {}).fields };
}

test("a required cell derives its outcome from observed results", () => {
  const data = input();
  assert.equal(data.check().compiler.state, "PASS");
  data.results.sample.resolved.symbol = "bool Item";
  assert.equal(data.check().compiler.state, "FAIL");
  delete data.results.sample.resolved;
  assert.equal(data.check().compiler.state, "NOT_RUN");
  assert.equal(data.check().hover.state, "MISSING");
  assert.equal(data.check().signatureHelp.state, "NOT_APPLICABLE");
});

test("a snapshot entry cannot supply the result of a missing contract or query", () => {
  const data = input();
  const queries = data.cases.sample.fixture.steps[0].queries;
  queries.push({ id: "matches", method: "textDocument/references", features: ["fields"] });
  data.results.sample.matches = data.expected.matches = [];
  assert.equal(data.check().references.state, "MISSING");
  queries.pop();
  assert.equal(data.check().references.state, "MISSING");
});

test("unknown IDs, duplicate links and unjustified exceptions are rejected", () => {
  const data = input();
  data.query.features = ["unknown"];
  assert.throws(data.check, /Unknown feature/);
  data.query.features = ["fields", "fields"];
  assert.throws(data.check, /Invalid feature links/);
  data.query.features = ["fields"];
  data.features[0].notApplicable.hover = "";
  assert.throws(data.check, /Invalid not-applicable exception/);
  data.features[0].notApplicable.hover = "A test is linked to this excluded capability.";
  data.cases.sample.fixture.steps[0].queries.push({ id: "info", method: "textDocument/hover", features: ["fields"] });
  assert.throws(data.check, /contradicts exception/);
});

test("an error-code annotation alone cannot establish a negative rename contract", () => {
  const data = input();
  const query = { id: "rejected", method: "textDocument/rename", errorCode: -32602, features: ["fields"] };
  data.cases.sample.fixture.steps[0].queries.push(query);
  const response = { error: -32602, message: "Cannot rename a source-free symbol." };
  data.expected.rejected = data.results.sample.rejected = response;
  assert.equal(data.check().rename.state, "MISSING");
  query.method = "textDocument/hover";
  assert.equal(data.check().hover.state, "MISSING");
  query.method = "textDocument/rename";
  query.errorCode = response.error = -32603;
  assert.equal(data.check().rename.state, "MISSING");
});

test("document-wide hints and the grammar root cannot establish feature-specific coverage", () => {
  const data = input();
  const step = data.cases.sample.fixture.steps[0];
  step.queries.push({ id: "hints", method: "inlayHints", features: ["fields"] });
  assert.throws(data.check, /inferred binding's position/);
  step.queries.pop();
  step.lexical = [{ id: "scope", at: "field", text: "Item", scope: "source.xenon", features: ["fields"] }];
  assert.throws(data.check, /Incomplete lexical assertion/);
});

test("relabeling a field fixture cannot establish indexer coverage", () => {
  const data = input();
  const impostor = structuredClone(data.features[0]);
  impostor.id = "indexers";
  impostor.anchors[0].tokenKind = "IdentifierToken";
  data.features.push(impostor);
  data.query.features.push("indexers");
  assert.throws(data.check, /Duplicate feature anchor/);
  data.cases.sample.fixture.steps[0].queries.push({ ...data.query, id: "alias", at: "same" });
  impostor.anchors[0].query = "alias";
  data.expected.alias = structuredClone(data.expected.resolved);
  data.results.sample.alias = structuredClone(data.results.sample.resolved);
  assert.throws(data.check, /Duplicate feature anchor/);
  data.cases.sample.fixture.steps[0].queries[1].at = "inside";
  assert.throws(data.check, /Duplicate feature anchor/);
  data.features.shift();
  impostor.anchors[0].query = "resolved";
  impostor.anchors[0].node = "IndexerDeclaration";
  for (const q of data.cases.sample.fixture.steps[0].queries) q.features = ["indexers"];
  assert.equal(evaluate(data.features, data.cases, data.results, {}).indexers.compiler.state, "FAIL");
});

test("compiler contracts consume the current response even when the snapshot is absent or stale", () => {
  const data = input();
  data.expected.resolved = { nodes: ["WrongKind"], spelling: "Different" };
  assert.equal(data.check().compiler.state, "PASS");
  delete data.expected.resolved;
  assert.equal(data.check().compiler.state, "PASS");
  data.results.sample.resolved.editorKind = "LocalVariable";
  assert.equal(data.check().compiler.state, "FAIL");
});

test("repeating a query on unchanged sources cannot assign one compiler site to two features", () => {
  const data = input();
  const fixture = data.cases.sample.fixture;
  fixture.steps.push({ file: "main.xe", queries: [{ id: "again", method: "compiler", at: "field" }] });
  const twin = structuredClone(data.features[0]);
  twin.id = "another-field";
  twin.anchors[0].query = "again";
  data.features.push(twin);
  data.results.sample.again = structuredClone(data.results.sample.resolved);
  assert.throws(data.check, /Duplicate feature anchor/);
});

test("full-document token requests cannot reuse one classification through a different request marker", () => {
  const { features, cases, results } = input();
  const queries = [{ id: "first", at: "field" }, { id: "second", at: "inside" }];
  const contracts = queries.map(({ id }) => ({ feature: "fields", layer: "lsp", fixture: "sample", query: id,
    capability: "tokens", assertions: [{ id: "classification", at: "field", kind: "token", text: "Item", type: "field", modifiers: [] }] }));
  features[0].requiredAssertions = contracts.map(({ feature, assertions, ...identity }) => ({ ...identity, ids: ["classification"] }));
  cases.sample.fixture.steps[0].queries.push(...queries.map(q => ({ ...q, method: "textDocument/semanticTokens/full" })));
  assert.throws(() => evaluate(features, cases, results, {}, contracts), /Duplicate assertion witness/);
});
