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
    projected: false, site: marker => sites[marker], source: " ".repeat(32) + "Value" };
  return { contract, context, check: () => checkContract(contract, context) };
}

const workspace = { kind: "workspaceSymbol", name: "~Value", symbolKind: 12, container: "App.Value" };
const destructor = { name: "~Value", kind: 12, containerName: "App.Value", location: declaration };

test("an unresolved workspace name must be the actual search term", () => {
  const data = experiment("workspaceSymbols", { kind: "unresolvedWorkspaceSymbol", name: "View",
    code: "XE2135", node: "GenericConstraint" }, []);
  data.context.anchors = [{ ...declaration, spelling: "View", nodes: ["GenericConstraint"], diagnostics: ["XE2135"] }];
  data.context.querySearch = "View";
  assert.equal(data.check().state, "PASS");
  data.context.querySearch = "Absent";
  assert.equal(data.check().state, "FAIL");
});

test("completion of an overload group requires every declared signature at its own source location", () => {
  const first = { at: "declaration", symbol: "int Pick(int x)", kind: 3, detail: "int Pick(int x) · function" };
  const second = { at: "use", symbol: "bool Pick(bool x)", kind: 3, detail: "bool Pick(bool x) · function" };
  const items = [first, second].map(c => ({ label: "Pick", kind: c.kind, detail: c.detail }));
  const data = experiment("completion", { kind: "declaredCandidates", label: "Pick", selected: first.symbol,
    candidates: [first, second] }, { isIncomplete: false, items });
  data.context.anchors = [{ ...declaration, spelling: "Pick", symbol: first.symbol }, { ...use, spelling: "Pick", symbol: second.symbol }];
  assert.equal(data.check().state, "PASS");
  for (const invalid of [[items[1]], [items[0], items[0]], [...items, items[0]]]) {
    data.context.actual = { isIncomplete: false, items: invalid };
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual = { isIncomplete: false, items };
  data.context.anchors[1].symbol = first.symbol;
  assert.equal(data.check().state, "FAIL");
});

test("non-editable indexers require the rejection from the actual surface", () => {
  const message = "The symbol has no safe user-editable identifier.";
  const symbol = "Result this[int key]";
  const responses = [
    ["languageServices", "typedRenameRejected", { exception: "RenameException", message }],
    ["editor", "editorRenameRejected", { editorError: message }],
    ["lsp", "wireRenameRejected", { wireError: { code: -32602, message } }],
  ];
  for (const [layer, kind, response] of responses) {
    const data = experiment("rename", { kind, message, symbol }, response);
    data.contract.layer = data.context.layer = layer;
    data.context.anchors = [{ ...anchor, symbol }];
    assert.equal(data.check().state, "PASS");
    for (const [, , other] of responses.filter(item => item[0] !== layer)) {
      data.context.actual = other;
      assert.equal(data.check().state, "FAIL");
    }
    data.context.actual = response;
    data.context.anchors = [{ ...anchor, symbol: "bool this[bool key]" }];
    assert.equal(data.check().state, "FAIL");
  }
});

test("bound extension completion removes exactly the declared receiver", () => {
  const data = experiment("completion", { kind: "receiverCompletion", label: "Choose",
    receiver: "this View& view", signature: "Item Choose(int n)", itemKind: 3 },
    { isIncomplete: false, items: [{ label: "Choose", kind: 3, detail: "Item Choose(int n) · method" }] });
  data.context.anchors = [{ ...anchor, spelling: "Choose", symbol: "Item Choose(this View& view, int n)" }];
  assert.equal(data.check().state, "PASS");
  data.context.anchors[0].symbol = "Item Choose(this Other& view, int n)";
  assert.equal(data.check().state, "FAIL");
});

test("the right TextMate scope on another occurrence cannot confirm a compiler token", () => {
  const data = experiment("lexical", { kind: "lexical", text: "Value", scope: "entity.name.type.xenon" },
    { start: use.offset, text: "Value", scopes: ["source.xenon", "entity.name.type.xenon"] });
  assert.equal(data.check().state, "FAIL");
  data.context.actual.start = declaration.offset;
  assert.equal(data.check().state, "PASS");
});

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

test("a matching field classification rejects a second token inside its range", () => {
  const tokens = ["1:5-10 Value | field static", "1:10-11 ( | operator"];
  const data = experiment("tokens", { kind: "token", text: "Value", type: "field", modifiers: ["static"] }, tokens);
  assert.equal(data.check().state, "PASS");
  data.context.actual = [tokens[0], "1:6-9 alu | parameter", tokens[1]];
  assert.equal(data.check().state, "FAIL");
});

test("a directive cannot have both macro and string classifications on the same bytes", () => {
  const macro = "1:5-8 #if | macro";
  const data = experiment("tokens", { kind: "directiveToken", marker: "declaration", spelling: "#if" }, [macro]);
  data.context.anchors = [{ ...anchor, trivia: { kind: "directive", start: declaration.offset, spelling: "#if" } }];
  assert.equal(data.check().state, "PASS");
  data.context.actual = [macro, "1:5-8 #if | string"];
  assert.equal(data.check().state, "FAIL");
});

test("operation predicates inspect the selected value and reject unrelated results", () => {
  const cases = [
    ["compiler", { kind: "compiler", node: "DestructorDeclaration", spelling: "Value", tokenKind: "IdentifierToken" },
      { ...anchor, nodes: ["DestructorDeclaration"], tokenKind: "IdentifierToken" }, { ...anchor, nodes: ["StructDeclaration"] }],
    ["lexical", { kind: "lexical", text: "Value", scope: "entity.name.type.xenon" },
      { text: "Value", start: declaration.offset, scopes: ["source.xenon", "entity.name.type.xenon"] },
      { text: "Value", start: declaration.offset, scopes: ["source.xenon"] }],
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

test("two symptom or argument markers at one location cannot prove two assertions", () => {
  for (const [capability, field, assertion] of [
    ["diagnostics", "symptom", { kind: "diagnosticAtConstruct", code: "XE1", severity: 1, message: "Invalid type" }],
    ["signatureHelp", "cursor", { kind: "callSignature", label: "F(int x)", parameter: 0, parameters: ["int x"] }],
  ]) {
    const data = experiment(capability, { ...assertion, [field]: "use" }, []);
    data.context.site = name => name === "alias" ? use : sites[name];
    data.contract.assertions.push({ ...data.contract.assertions[0], id: "duplicate", [field]: "alias" });
    assert.throws(data.check, /Duplicate assertion predicate/);
  }
});

test("reference and rename sets reject extra edits, duplicate locations and same-name references in another file", () => {
  for (const rename of [false, true]) {
    const locations = [declaration, use];
    function payload(points) {
      if (!rename) return points;
      return { changes: Object.groupBy(points.map(p => ({ ...p, newText: "Changed" })), p => p.uri) };
    }
    const data = experiment(rename ? "rename" : "references",
      { kind: rename ? "renameEdits" : "locationSet", targets: [{ at: "declaration" }, { at: "use" }],
        ...(rename ? { newText: "Changed" } : {}) }, payload(locations));
    assert.equal(data.check().state, "PASS");
    for (const points of [[declaration], [declaration, declaration], [...locations, use],
      [declaration, { ...use, uri: "other.xe" }]]) {
      data.context.actual = payload(points);
      assert.equal(data.check().state, "FAIL");
    }
  }
});

test("hover signature and documentation require the complete code block at the compiler token", () => {
  const expected = { range: declaration.range, contents: { kind: "markdown", value: "```xenon\n~Value()\n```\n\nRelease the resource." } };
  const data = experiment("hover", { kind: "hoverDisplay", spelling: "Value", lines: ["~Value()"],
    documentation: "Release the resource." }, expected);
  assert.equal(data.check().state, "PASS");
  for (const value of [expected.contents.value.replace("~Value", "Value"),
    expected.contents.value.replace("~Value()", "~Value()\nint Other()"), expected.contents.value.split("\n\n")[0]]) {
    data.context.actual = { ...expected, contents: { ...expected.contents, value } };
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual = { ...expected, range: use.range };
  assert.equal(data.check().state, "FAIL");
});

test("special members stay off the member list of an owner with that exact protocol signature", () => {
  const signature = "~Item()";
  const assertion = { kind: "protocolMemberList", ownerSignature: signature, hiddenNames: ["~Item", "$destructor"], fields: ["int Count", "Pool* PoolField"] };
  const field = { label: "Count", detail: "int Count · field", kind: 5 };
  const pool = { label: "PoolField", detail: "Pool* PoolField · field", kind: 5 };
  const data = experiment("completion", assertion, { isIncomplete: false, items: [field, pool] });
  data.context.anchors = [{ ...anchor, editorKind: "Field", symbol: "int Count", facts: ["owner-member:" + signature] }];
  assert.equal(data.check().state, "PASS");
  for (const items of [[field], [field, pool, { label: "~Item", kind: 2 }],
    [field, { ...pool, kind: 10 }], [field, { ...pool, label: "Other" }]]) {
    data.context.actual = { isIncomplete: false, items };
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual = { isIncomplete: false, items: [field, pool] };
  data.context.anchors[0].facts = ["owner-member:~Other()"];
  assert.equal(data.check().state, "FAIL");
});

test("constructor initializer offers exactly the two grammar keywords at a resolved delegation site", () => {
  const target = "Item(int n)";
  const keyword = label => ({ label, detail: "keyword", kind: 14 });
  const data = experiment("completion", { kind: "constructorInitializerKeywords", selected: target },
    { isIncomplete: false, items: ["this", "base"].map(keyword) });
  data.context.anchors = [{ ...anchor, symbol: target, nodes: ["ConstructorDeclaration"], tokenKind: "ThisKeyword" }];
  assert.equal(data.check().state, "PASS");
  const valid = data.context.actual.items;
  for (const items of [[valid[0]], [...valid, keyword("await")], [...valid, keyword("base")],
    [...valid, { label: "Item", kind: 22, detail: "Item · struct" }],
    [...valid, { ...keyword("await"), kind: 3 }], [valid[0], { ...valid[1], detail: "symbol" }]]) {
    data.context.actual.items = items;
    assert.equal(data.check().state, "FAIL");
  }
  data.context.actual.items = [...valid, { label: "snippet", kind: 15, insertTextFormat: 2 }];
  assert.equal(data.check().state, "FAIL");
  data.contract.layer = data.context.layer = "editor";
  assert.equal(data.check().state, "PASS");
  data.context.anchors[0].nodes = ["CallExpression"];
  assert.equal(data.check().state, "FAIL");
});
