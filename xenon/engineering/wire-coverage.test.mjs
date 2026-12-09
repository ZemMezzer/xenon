import assert from "node:assert/strict";
import test from "node:test";
import { acceptWire } from "./wire-coverage.mjs";

test("wire evidence requires an actual stdio report with the current fixture, query, method and run", () => {
  const run = { id: "this-run", inputHash: "source-hash" };
  const queries = [{ id: "outline", method: "textDocument/documentSymbol", file: "main.xe", step: 0 }];
  const cases = {
    program: { hash: "fixture-hash", fixture: { steps: [{ file: "main.xe", queries: [
      { id: "binding", method: "compiler" }, { id: "outline", method: "textDocument/documentSymbol" },
    ] }] } },
    lexical: { hash: "other-hash", fixture: { steps: [{ file: "lib.xe", queries: [] }] } },
  };
  const envelope = { layer: "lsp", fixture: "program", runId: run.id, inputHash: run.inputHash,
    fixtureHash: cases.program.hash, queries, observation: JSON.stringify({ outline: [] }) };
  assert.deepEqual(acceptWire({ program: envelope }, cases, run), { program: { outline: [] } });
  for (const change of [{ layer: "managed" }, { runId: "older" }, { fixtureHash: "stale" }, { queries: [] },
    { queries: [{ ...queries[0], method: "textDocument/hover" }] }, { observation: "{}" }])
    assert.throws(() => acceptWire({ program: { ...envelope, ...change } }, cases, run));
  assert.throws(() => acceptWire({}, cases, run));
});

test("the inferred type fixture requires a negotiated LSP request in its wire ledger", () => {
  const run = { id: "current", inputHash: "inputs" };
  const query = { id: "hint", method: "inlayHints", at: "end-of-name", wireMethod: "textDocument/inlayHint" };
  const cases = { bindings: { hash: "hash", fixture: { steps: [{ file: "main.xe", queries: [query] }] } } };
  const observation = { hint: [{ position: "5:14", label: ": Data", kind: 1 }] };
  const entry = { id: query.id, method: query.wireMethod, step: 0, file: "main.xe" };
  const envelope = { layer: "lsp", fixture: "bindings", fixtureHash: "hash", runId: run.id, inputHash: run.inputHash,
    queries: [entry], observation: JSON.stringify(observation) };
  assert.deepEqual(acceptWire({ bindings: envelope }, cases, run), { bindings: observation });
  envelope.queries = [{ ...entry, method: "inlayHints" }];
  assert.throws(() => acceptWire({ bindings: envelope }, cases, run), /query ledger/);
});

test("label-selected legacy completion snapshots still produce full stdio observations", () => {
  const run = { id: "run", inputHash: "inputs" };
  const method = "textDocument/completion";
  const query = { id: "complete", method, wireMethod: method, at: "operand" };
  const cases = { sample: { hash: "hash", fixture: { steps: [{ file: "main.xe", queries: [
    { method, id: "legacy", at: "operand", label: "answer" }, query,
  ] }] } } };
  const list = { isIncomplete: false, items: [{ label: "answer" }, { label: "namespace" }] };
  const envelope = { layer: "lsp", fixture: "sample", fixtureHash: "hash", runId: run.id, inputHash: run.inputHash,
    queries: ["legacy", query.id].map(id => ({ id, method, step: 0, file: "main.xe" })),
    observation: JSON.stringify({ legacy: list, complete: list }) };
  assert.deepEqual(acceptWire({ sample: envelope }, cases, run).sample.complete, list);
  assert.deepEqual(acceptWire({ sample: envelope }, cases, run).sample.legacy, list);
  query.wireMethod = "textDocument/rename";
  assert.throws(() => acceptWire({ sample: envelope }, cases, run), /Invalid stdio method binding/);
});
