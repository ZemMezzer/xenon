import assert from "node:assert/strict";
import test from "node:test";
import { acceptEditor } from "./editor-coverage.mjs";

test("editor evidence belongs to the document, request and extension-host run that produced it", () => {
  const current = { id: "current", inputHash: "inputs" };
  const plan = { fixture: "lifecycle", query: "outline", method: "textDocument/documentSymbol",
    file: "main.xe", sourceHash: "source", fixtureHash: "fixture" };
  const report = { layer: "editor", runId: current.id, inputHash: current.inputHash,
    records: [{ ...plan, observation: [] }] };
  assert.deepEqual(acceptEditor(report, current, [plan]), { lifecycle: { outline: [] } });
  for (const change of [{ layer: "lsp" }, { runId: "old" }, { inputHash: "before-edit" }, { records: [] }])
    assert.throws(() => acceptEditor({ ...report, ...change }, current, [plan]));
  for (const key of Object.keys(plan))
    assert.throws(() => acceptEditor(report, current, [{ ...plan, [key]: "other" }]));
  assert.throws(() => acceptEditor({ ...report, records: [plan] }, current, [plan]));
});
