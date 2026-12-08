import assert from "node:assert/strict";
import test from "node:test";
import { callAndDiagnosticRules as rules } from "./call-and-diagnostic-rules.mjs";

test("signature evidence uses the bound callee, its own argument list and the selected overload", () => {
  const oracle = { cursor: "arg", label: "int Read(int value)", parameter: 0, parameters: ["int value"] };
  const result = { activeSignature: 1, activeParameter: 0, signatures: [{ label: "int Read()", parameters: [] },
    { label: oracle.label, parameters: [{ label: "int value" }] }] };
  const witness = { symbol: oracle.label, nodes: ["CallExpression"], callArguments: { start: 15, end: 20 } };
  function match(offset, anchor = witness, actual = result) {
    return rules.callSignature.matches(oracle, actual, { uri: "main.xe" }, anchor,
      { queryAt: "arg", site: () => ({ uri: "main.xe", offset }) });
  }
  assert.ok(match(15));
  assert.ok(match(20));
  assert.equal(match(21), false);
  assert.equal(match(18, { ...witness, nestedArguments: [{ start: 17, end: 19 }] }), false);
  assert.equal(match(18, { ...witness, symbol: "int Other(int value)" }), false);
  assert.equal(match(18, witness, { ...result, activeSignature: 0 }), false);
  const extension = { ...oracle, boundReceiver: "this View& view" };
  const context = { queryAt: "arg", site: () => ({ uri: "main.xe", offset: 18 }) };
  const bound = { ...witness, symbol: "int Read(this View& view, int value)" };
  assert.ok(rules.callSignature.matches(extension, result, { uri: "main.xe" }, bound, context));
  assert.equal(rules.callSignature.matches(extension, result, { uri: "main.xe" }, witness, context), false);
  const pointer = { ...oracle, label: "function int(int)*", indirectCallable: true };
  const variable = { ...witness, spelling: "read", editorKind: "Parameter", symbol: "function int(int)* read" };
  const indirectResult = { activeParameter: 0, activeSignature: 0,
    signatures: [{ label: pointer.label, parameters: [{ label: "int value" }] }] };
  assert.ok(rules.callSignature.matches(pointer, indirectResult, { uri: "main.xe" }, variable, context));
  assert.equal(rules.callSignature.matches(pointer, indirectResult, { uri: "main.xe" }, { ...variable, symbol: "function int(bool)* read" }, context), false);
});

test("diagnostics cover the exact sub-token range, document and actual compiler error", () => {
  const symptom = { uri: "main.xe", range: "1:12..1:15" };
  const context = { site: () => symptom };
  const a = { symptom: "suffix.start", code: "XE0011", severity: 1, message: "invalid numeric suffix 'zzz'" };
  const observed = { code: a.code, severity: a.severity, message: a.message, ...symptom };
  const match = (diagnostic, codes) => rules.diagnosticAtConstruct.matches(a, [diagnostic], symptom,
    { diagnostics: codes, range: "1:10..1:15" }, context);
  assert.ok(match(observed, [a.code]));
  assert.equal(match({ ...observed, range: "1:10..1:15" }, [a.code]), false);
  assert.equal(match({ ...observed, uri: "other.xe" }, [a.code]), false);
  assert.equal(match(observed, []), false);
  const otherFunction = { ...symptom, range: "200:12..200:15" };
  assert.equal(rules.diagnosticAtConstruct.matches(a, [{ ...observed, ...otherFunction }], symptom,
    { diagnostics: [a.code], range: "1:10..1:15" }, { site: () => otherFunction }), false);
});

test("a character delimiter scope must start the actual compiler character token", () => {
  const anchor = { offset: 2, tokenKind: "CharacterLiteralToken", spelling: "'🌒'" };
  const a = { quote: "'", scope: "string.quoted.single.xenon" };
  const actual = { start: 2, text: "'", scopes: [a.scope] };
  assert.ok(rules.literalDelimiter.matches(a, actual, {}, anchor));
  assert.equal(rules.literalDelimiter.matches(a, { ...actual, start: 5 }, {}, anchor), false);
  assert.equal(rules.literalDelimiter.matches(a, actual, {}, { ...anchor, tokenKind: "IdentifierToken" }), false);
});

test("rename refusal belongs to a compiler-synthesized member and to the actual layer", () => {
  const a = { message: "The symbol has no safe user-editable identifier." };
  const anchor = { facts: ["synthetic-member"] };
  const result = { wireError: { code: -32602, message: a.message } };
  const match = (value, witness, layer) => rules.syntheticRenameRejected.matches(a, value, {}, witness, { layer });
  assert.ok(match(result, anchor, "lsp"));
  assert.equal(match(result, { facts: [] }, "lsp"), false);
  assert.equal(match(result, anchor, "editor"), false);
  assert.equal(match({ wireError: { code: -32603, message: a.message } }, anchor, "lsp"), false);
});
