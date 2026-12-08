import assert from "node:assert/strict";
import test from "node:test";
import { acceptEditor, editorScenario } from "./editor-coverage.mjs";
import { digest } from "./coverage-run.mjs";

test("editor evidence belongs to the document, request and extension-host run that produced it", () => {
  const current = { id: "current", inputHash: "inputs" };
  const plan = { fixture: "lifecycle", query: "outline", method: "textDocument/documentSymbol",
    file: "main.xe", sourceHash: "source", fixtureHash: "fixture", generation: "workspace", step: 0 };
  const report = { layer: "editor", runId: current.id, inputHash: current.inputHash,
    records: [{ ...plan, observation: [] }] };
  assert.deepEqual(acceptEditor(report, current, [plan]), { lifecycle: { outline: [] } });
  for (const change of [{ layer: "lsp" }, { runId: "old" }, { inputHash: "before-edit" }, { records: [] }])
    assert.throws(() => acceptEditor({ ...report, ...change }, current, [plan]));
  for (const key of Object.keys(plan))
    assert.throws(() => acceptEditor(report, current, [{ ...plan, [key]: "other" }]));
  assert.throws(() => acceptEditor({ ...report, records: [plan] }, current, [plan]));
});

test("an unchanged caller gets a new editor generation after an unqueried dependency edit", () => {
  const caller = "void Call() { F(); }";
  const fixture = { entry: "App.xeproj", files: { "App.xeproj": "[project]", "src/call.xe": caller.replace("F()", "/*@call*/F()"),
    "src/api.xe": "int F();" }, steps: [
    { file: "src/call.xe", queries: [{ id: "before", method: "textDocument/definition", at: "call" }] },
    { file: "src/api.xe", text: "bool F();", queries: [] },
    { file: "src/call.xe", queries: [{ id: "after", method: "textDocument/rename", at: "call", newName: "Read" }] },
  ] };
  const scenario = editorScenario("project", { fixture, hash: "fixture" }, new Set(["before", "after"]));
  const [before, after] = scenario.plans;
  assert.equal(scenario.steps[1].source, "bool F();");
  assert.equal(before.sourceHash, digest(caller));
  assert.equal(after.sourceHash, before.sourceHash);
  assert.equal(after.start, caller.indexOf("F()"));
  assert.equal(after.newName, "Read");
  assert.equal(after.step, 2);
  assert.notEqual(after.generation, before.generation);
  assert.throws(() => editorScenario("project", { fixture, hash: "fixture" }, new Set(["unknown"])));
});
