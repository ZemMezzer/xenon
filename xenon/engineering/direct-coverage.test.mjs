import assert from "node:assert/strict";
import test from "node:test";
import { acceptDirect, directMethod } from "./direct-coverage.mjs";

test("only declared typed API calls in the current direct ledger can satisfy direct opt-ins", () => {
  const run = { id: "run", inputHash: "inputs" };
  const query = { id: "target", method: "textDocument/typeDefinition", at: "name", direct: true };
  const cases = { sample: { hash: "fixture", fixture: { steps: [{ file: "main.xe", queries: [
    { id: "compiler", method: "compiler" }, query,
  ] }] } } };
  const actual = { target: [{ uri: "other.xe", range: "1:1..1:4" }] };
  const ledger = { id: query.id, method: "GetDefinitionAsync(typeDefinition:true)", file: "main.xe", step: 0 };
  const report = { fixture: "sample", fixtureHash: "fixture", layer: "languageServices", runId: run.id, inputHash: run.inputHash,
    queries: [ledger], observation: JSON.stringify(actual) };
  assert.deepEqual(acceptDirect({ sample: report }, cases, run), { sample: actual });
  for (const change of [{ layer: "managed" }, { layer: "lsp" }, { runId: "old" },
    { queries: [{ ...ledger, method: query.method }] }, { queries: [{ ...ledger, method: "GetDefinitionAsync" }] }])
    assert.throws(() => acceptDirect({ sample: { ...report, ...change } }, cases, run));
  assert.equal(directMethod({ method: query.method }), undefined);
  assert.throws(() => directMethod({ id: "x", direct: true, method: "unknown" }), /Invalid typed/);
});
