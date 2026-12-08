import assert from "node:assert/strict";
import test from "node:test";
import { checkContract } from "./semantic-contracts.mjs";

const declaration = { uri: "main.xe", range: "1:5..1:10", offset: 32 };
const use = { uri: "main.xe", range: "6:8..6:13", offset: 94 };
const anchor = { ...declaration, spelling: "Value", tokenStart: 32, symbol: "~Value()", editorKind: "Destructor" };
const sites = { declaration, use };
const identity = { fixture: "lifecycle", feature: "destructors", layer: "lsp", query: "members" };

function experiment(capability, assertion, actual) {
  const contract = { ...identity, capability, assertions: [{ id: "behavior", at: "declaration", ...assertion }] };
  const context = { ...identity, capability, actual, anchors: [anchor], queryAt: "declaration",
    projected: false, site: marker => sites[marker] };
  return { contract, context, check: () => checkContract(contract, context) };
}

const workspace = { kind: "workspaceSymbol", name: "~Value", symbolKind: 12, container: "App.Value" };
const destructor = { name: "~Value", kind: 12, containerName: "App.Value", location: declaration };

test("an inferred type hint matches the compiler's declared type and the end of the same local name", () => {
  const data = experiment("inlayHints", { kind: "inferredLocalHint", type: "Data" },
    [{ position: declaration.offset + 5, type: "Data" }]);
  const local = { ...anchor, editorKind: "LocalVariable", symbol: "Data Value" };
  data.context.anchors = [local];
  assert.equal(data.check().state, "PASS");
  data.context.anchors = [{ ...local, symbol: "int Value" }];
  assert.equal(data.check().state, "FAIL");
  data.context.anchors = [local];
  data.context.actual[0].position--;
  assert.equal(data.check().state, "FAIL");
});

test("outline declarations retain their owner and mandatory child signatures", () => {
  const node = { name: "Result", kind: 23, detail: "Result", selectionRange: declaration.range,
    children: [{ detail: "int Value" }] };
  const owner = { name: "Jobs", children: [node] };
  const data = experiment("documentSymbols", { kind: "documentSymbol", name: "Result", symbolKind: 23,
    detail: "Result", parent: "Jobs", childDetails: ["int Value"] }, [owner]);
  assert.equal(data.check().state, "PASS");
  owner.name = "Other";
  assert.equal(data.check().state, "FAIL");
  owner.name = "Jobs";
  node.children[0].detail = "string Value";
  assert.equal(data.check().state, "FAIL");
});

test("a protocol type hint has the compiler's type, kind and UTF-16 endpoint of the inferred variable", () => {
  const expected = { position: "1:10", label: ": Data", kind: 1 };
  const data = experiment("inlayHints", { kind: "inferredProtocolHint", type: "Data" }, [expected]);
  data.context.site = marker => marker === "end-of-name" ? { ...declaration, range: "1:10..1:10" } : sites[marker];
  data.context.queryAt = "end-of-name";
  const local = { ...anchor, editorKind: "LocalVariable", symbol: "Data Value" };
  data.context.anchors = [local];
  assert.equal(data.check().state, "PASS");
  for (const change of [{ kind: 2 }, { kind: undefined }, { label: ": int" }, { position: "1:9" }, { position: "2:10" }]) {
    data.context.actual = [{ ...expected, ...change }];
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual = [expected];
  data.context.queryAt = "use";
  assert.equal(data.check().state, "FAIL");
  data.context.queryAt = "end-of-name";
  data.context.anchors = [{ ...local, symbol: "int Value" }];
  assert.equal(data.check().state, "FAIL");
});

test("a second marker at the same source span cannot duplicate a required symbol witness", () => {
  const data = experiment("workspaceSymbols", workspace, [destructor]);
  data.context.site = name => name === "alias" ? declaration : sites[name];
  data.contract.assertions.push({ ...data.contract.assertions[0], id: "child", at: "alias" });
  assert.throws(data.check, /Duplicate assertion predicate/);
});

test("point and single-code-unit hint requests reject extra results even when the correct hint is present", () => {
  const direct = { position: declaration.offset + 5, type: "Data" };
  const protocol = { position: "1:10", label: ": Data", kind: 1 };
  for (const [kind, expected, changes] of [
    ["inferredLocalHint", direct, [{ position: direct.position + 1 }, { type: "int" }, {}]],
    ["inferredProtocolHint", protocol, [{ position: "1:11" }, { label: ": int" }, { kind: 2 }, {}]],
  ]) {
    const data = experiment("inlayHints", { kind, type: "Data" }, [expected]);
    data.context.anchors = [{ ...anchor, editorKind: "LocalVariable", symbol: "Data Value" }];
    data.context.queryAt = "end-of-name";
    data.context.site = marker => marker === "end-of-name" ? { ...declaration, range: "1:10..1:10" } : sites[marker];
    assert.equal(data.check().state, "PASS");
    for (const change of changes) {
      data.context.actual = [expected, { ...expected, ...change }];
      assert.equal(data.check().state, "FAIL");
    }
  }
});

test("contract identity is checked on every axis before evaluating the result", () => {
  for (const key of ["fixture", "feature", "layer", "query", "capability"]) {
    const data = experiment("workspaceSymbols", workspace, [destructor]);
    data.context[key] = "another-" + key;
    assert.throws(data.check, new RegExp(key + " mismatch"));
  }
});

test("workspace symbol needs its own compiler anchor and exact result location, name, role and container", () => {
  const data = experiment("workspaceSymbols", workspace, [destructor]);
  assert.equal(data.check().state, "PASS");
  for (const change of [
    { location: use }, { location: { ...declaration, uri: "other.xe" } },
    { name: "Value" }, { kind: 9 }, { containerName: "App.Other" },
  ]) {
    data.context.actual = [{ ...destructor, ...change }];
    assert.match(data.check().message, /destructors\/workspaceSymbols\/lsp\/lifecycle\/members\/behavior/);
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual = [destructor];
  data.context.anchors = [{ ...anchor, ...use }];
  assert.equal(data.check().state, "FAIL");
});

test("schema rejects a missing predicate, unknown fields, wrong capability, reused ID and missing source marker", () => {
  const data = experiment("workspaceSymbols", workspace, [destructor]);
  const [valid] = data.contract.assertions;
  for (const invalid of [
    [], [valid, valid], [{ ...valid, kind: "bogus" }], [{ ...valid, name: "" }],
    [{ ...valid, at: "missing" }], [{ ...valid, uncheckedName: "~Other" }], [{ ...valid, kind: "hover" }],
  ]) {
    data.contract.assertions = invalid;
    assert.throws(data.check);
  }
});

test("a passing mandatory assertion cannot mask a failing sibling or a missing operation", () => {
  const data = experiment("workspaceSymbols", workspace, [destructor]);
  data.contract.assertions.push({ ...data.contract.assertions[0], id: "second", at: "use", name: "~Other" });
  const outcome = data.check();
  assert.equal(outcome.state, "FAIL");
  assert.deepEqual(outcome.assertions.map(a => [a.id, a.state]), [["behavior", "PASS"], ["second", "FAIL"]]);
  delete data.context.actual;
  assert.equal(data.check().state, "NOT_RUN");
});

test("a struct completion with a destructor's spelling cannot prove destructor completion", () => {
  const item = { label: "Value", kind: 22, detail: "Value · struct" };
  const data = experiment("completion", { kind: "completion", label: item.label, itemKind: item.kind, detail: item.detail }, [item]);
  assert.equal(data.check().state, "FAIL");
  data.context.anchors = [{ ...anchor, symbol: "Value", editorKind: "Struct" }];
  assert.equal(data.check().state, "PASS");
  data.context.queryAt = "use";
  assert.equal(data.check().state, "FAIL");
});

test("InvalidParams proves a rename rejection only with the reviewed reason at the requested feature site", () => {
  const message = "Cannot rename a source-free symbol.";
  const data = experiment("rename", { kind: "renameRejected", message }, { error: -32602, message });
  assert.equal(data.check().state, "PASS");
  for (const invalid of [null, { error: -32603, message }, { error: -32602, message: "Invalid request." }]) {
    data.context.actual = invalid;
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual = { error: -32602, message };
  data.context.queryAt = "use";
  assert.equal(data.check().state, "FAIL");
});

test("forbidding a completion needs a positive witness at the same position", () => {
  const item = { label: "~Value", kind: 2, detail: "~Value() · method" };
  const data = experiment("completion", { kind: "forbiddenCompletion", label: "namespace" }, { isIncomplete: false, items: [item] });
  assert.throws(data.check, /positive assertion/);
  data.contract.assertions.push({ id: "required", at: "declaration", kind: "completion",
    label: item.label, itemKind: item.kind, detail: item.detail });
  assert.equal(data.check().state, "PASS");
  data.context.projected = true;
  assert.equal(data.check().state, "FAIL");
  data.context.projected = false;
  for (const unproven of [
    [item], { items: [item] }, { isIncomplete: true, items: [item] }, { isIncomplete: false, items: [] },
    { isIncomplete: false, items: [item, { label: "namespace" }] }, { isIncomplete: false, items: [item, {}] },
  ]) {
    data.context.actual = unproven;
    assert.equal(data.check().state, "FAIL");
  }
});

test("operation predicates inspect the selected value and reject unrelated results", () => {
  const cases = [
    ["compiler", { kind: "compiler", node: "DestructorDeclaration", spelling: "Value", tokenKind: "IdentifierToken" },
      { ...anchor, nodes: ["DestructorDeclaration"], tokenKind: "IdentifierToken" }, { ...anchor, nodes: ["StructDeclaration"] }],
    ["lexical", { kind: "lexical", text: "Value", scope: "entity.name.type.xenon" },
      { text: "Value", scopes: ["source.xenon", "entity.name.type.xenon"] }, { text: "Value", scopes: ["source.xenon"] }],
    ["tokens", { kind: "token", text: "Value", type: "method", modifiers: ["declaration"] },
      ["1:5-10 Value | method declaration"], ["1:6-11 Value | method declaration"]],
    ["hover", { kind: "hover", signature: "~Value()" },
      { contents: { value: "```xenon\n~Value()\n```" }, range: declaration.range },
      { contents: { value: "~Value()" }, range: use.range }],
    ...["definition", "typeDefinition", "implementation", "references"].map(capability =>
      [capability, { kind: "location", target: "use" }, [use], [declaration]]),
    ["rename", { kind: "rename", target: "use", newText: "Item" },
      { changes: { "main.xe": [{ range: use.range, newText: "Item" }] } },
      { changes: { "other.xe": [{ range: use.range, newText: "Item" }] } }],
    ["signatureHelp", { kind: "signature", label: "Value(int n)", parameters: ["int n"], parameter: 0 },
      { signatures: [{ label: "Value(int n)", parameters: [{ label: "int n" }] }], activeSignature: 0, activeParameter: 0 },
      { signatures: [{ label: "Value(int n)", parameters: [{ label: "int n" }] }], activeSignature: 1, activeParameter: 0 }],
    ["diagnostics", { kind: "diagnostic", code: "XE2062", message: "unknown type 'Value'", severity: 1 },
      [{ range: declaration.range, code: "XE2062", message: "unknown type 'Value'", severity: 1 }],
      [{ range: use.range, code: "XE2062", message: "unknown type 'Value'", severity: 1 }]],
    ["documentSymbols", { kind: "documentSymbol", name: "~Value", detail: "~Value()", symbolKind: 12 },
      [{ children: [{ name: "~Value", detail: "~Value()", kind: 12, selectionRange: declaration.range }] }],
      [{ children: [{ name: "~Value", detail: "~Value()", kind: 12, selectionRange: use.range }] }]],
    ["inlayHints", { kind: "inlayHint", type: "int" }, [{ position: declaration.offset, type: "int" }],
      [{ position: declaration.offset, type: "int*" }]],
  ];
  for (const [capability, assertion, actual, unrelated] of cases) {
    const data = experiment(capability, assertion, actual);
    if (capability === "signatureHelp") {
      assert.equal(data.check().state, "FAIL", "constructor signature cannot satisfy a destructor anchor");
      data.context.anchors = [{ ...anchor, editorKind: "Constructor", symbol: "Value(int n)" }];
    }
    assert.equal(data.check().state, "PASS", capability);
    data.context.actual = unrelated;
    assert.equal(data.check().state, "FAIL", capability);
  }
});
