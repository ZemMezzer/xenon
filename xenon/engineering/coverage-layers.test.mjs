import assert from "node:assert/strict";
import test from "node:test";
import { evaluate } from "./feature-coverage.mjs";
import { expandLayerBindings } from "./coverage-layers.mjs";

function scenario(layers, method = "textDocument/hover") {
  const capability = method === "inlayHints" ? "inlayHints" : "hover";
  const kind = capability === "inlayHints" ? "inlayHint" : "hover";
  const fixture = { files: { "main.xe": "int /*@decl*/Count;" }, steps: [{ file: "main.xe", queries: [
    { id: "resolve", method: "compiler", at: "decl" }, { id: "inspect", method, at: "decl" },
  ] }] };
  const observation = method === "inlayHints" ? [{ position: 4, type: "int" }]
    : { contents: { value: "int Count" }, range: "0:4..0:9" };
  const contracts = layers.map(layer => ({ fixture: "sample", feature: "fields", capability, layer, query: "inspect",
    assertions: [{ id: "type", at: "decl", kind, ...(kind === "hover" ? { signature: "int Count" } : { type: "int" }) }] }));
  const feature = { id: "fields", name: "Fields", anchors: [
    { fixture: "sample", query: "resolve", spelling: "Count", editorKind: "Field", node: "FieldDeclaration" },
  ], requiredAssertions: contracts.map(({ feature, assertions, ...binding }) => ({ ...binding, ids: ["type"] })) };
  const managed = { sample: { resolve: { spelling: "Count", symbol: "int Count", editorKind: "Field",
    tokenKind: "IdentifierToken", tokenStart: 4, nodes: ["FieldDeclaration"] }, inspect: observation } };
  const extra = {};
  const check = () => evaluate([feature], { sample: { fixture } }, managed, {}, contracts, extra).fields[capability];
  const record = layer => { extra[layer] = { sample: { inspect: structuredClone(observation) } }; };
  return { check, record, extra, feature, managed, contracts };
}

test("an in-process LSP response cannot also prove direct services, wire protocol or editor execution", () => {
  const { check, record, extra } = scenario(["session", "languageServices", "lsp", "editor"]);
  const before = check();
  assert.equal(before.layers.compiler.state, "PASS");
  assert.equal(before.layers.session.state, "PASS");
  assert.equal(before.layers.languageServices.state, "NOT_RUN");
  assert.equal(before.layers.lsp.state, "NOT_RUN");
  assert.equal(before.layers.editor.state, "NOT_RUN");
  assert.equal(before.state, "NOT_RUN");
  for (const layer of ["lsp", "editor"]) record(layer);
  assert.equal(check().state, "NOT_RUN");
  extra.lsp.sample.inspect.range = "9:9..9:9";
  assert.equal(check().layers.lsp.state, "FAIL");
  assert.equal(check().layers.editor.state, "PASS");
  assert.equal(check().state, "FAIL");
});

test("relabeling a successful session response as external languageServices cannot grant typed API coverage", () => {
  const { check, extra, managed } = scenario(["session", "languageServices"]);
  extra.languageServices = structuredClone(managed);
  assert.equal(check().layers.session.state, "PASS");
  assert.equal(check().layers.languageServices.state, "NOT_RUN");
});

test("typed hints and independent wire and editor responses satisfy all mandatory hint layers", () => {
  const { check, record } = scenario(["languageServices", "lsp", "editor"], "inlayHints");
  record("lsp");
  record("editor");
  assert.equal(check().state, "PASS");
});

test("a verified typed inlay hint shows the missing wire contract and unexecuted registered editor contract", () => {
  const { check } = scenario(["languageServices", "editor"], "inlayHints");
  const cell = check();
  assert.equal(cell.layers.compiler.state, "PASS");
  assert.equal(cell.layers.languageServices.state, "PASS");
  assert.equal(cell.layers.lsp.state, "MISSING");
  assert.equal(cell.layers.editor.state, "NOT_RUN");
  assert.equal(cell.state, "MISSING");
  assert.equal(cell.layers.lexical.state, "NOT_APPLICABLE");
  assert.match(cell.layers.lexical.reason, /TextMate/);
});

test("requested operations cannot cross the applicability boundary between lexical, compiler and semantic evidence", () => {
  const { check, feature } = scenario(["session"]);
  feature.requiredAssertions[0].layer = "lexical";
  assert.throws(check, /Invalid required assertion binding/);
  feature.requiredAssertions[0].layer = "compiler";
  assert.throws(check, /Invalid required assertion binding/);
});

test("shared expectations and independent required IDs expand to the same physical layer results", () => {
  const layers = ["languageServices", "lsp", "editor"];
  const { check, record, contracts, feature } = scenario(layers, "inlayHints");
  record("lsp");
  const individual = check();
  function group(rows) {
    const { layer, ...shared } = rows[0];
    rows.splice(0, rows.length, { ...shared, layers });
  }
  group(contracts);
  group(feature.requiredAssertions);
  assert.deepEqual(check(), individual);
  assert.equal(check().layers.lsp.state, "PASS");
  assert.equal(check().layers.editor.state, "NOT_RUN");
  record("editor");
  assert.equal(check().state, "PASS");
  contracts[0].layers = ["languageServices", "lsp"];
  assert.equal(check().layers.editor.state, "MISSING");
  contracts[0].layers = layers;
  feature.requiredAssertions[0].layers = ["languageServices", "editor"];
  assert.throws(check, /Unregistered assertion/);
});

test("invalid layer groups and overlapping obligations fail before a producer runs", () => {
  const binding = { feature: "sample", capability: "tokens", fixture: "fixture", query: "colors", ids: ["field-role"] };
  const group = { ...binding, layers: ["lsp", "editor"] };
  for (const layers of [[], ["lsp"], "lsp", ["editor", "missing"], ["lsp", "compiler"], ["lsp", "lsp"]])
    assert.throws(() => expandLayerBindings([{ ...binding, layers }]));
  assert.throws(() => expandLayerBindings([{ ...group, layer: "session" }]));
  for (const other of [{ ...binding, layer: "lsp" }, { ...binding, layers: ["editor", "session"] }])
    assert.throws(() => expandLayerBindings([group, other]), /Duplicate contract/);
  const expanded = expandLayerBindings([group], "required assertion");
  expanded[0].ids.push("another");
  assert.deepEqual(expanded[1].ids, ["field-role"]);
  assert.deepEqual(group.ids, ["field-role"]);
});
