import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { applyCompletionItem, checkCompletionItem } from "./completion-edits.mjs";
import { evaluate } from "./feature-coverage.mjs";
import { readSnapshot, updateSnapshot, verifySnapshots } from "./fixture-snapshots.mjs";

const read = path => JSON.parse(readFileSync(new URL(path, import.meta.url)));
const name = "struct-construction-services";
const fixturePath = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + name;
const fixture = read(fixturePath + ".fixture.json");
const snapshot = read(fixturePath + ".snapshot.json");
const catalog = read("./language-service-contracts.json");
const registry = read("./language-feature-registry.json");
const inScope = row => row.fixture === name && row.query === "completion" && row.capability === "completion";
const contract = catalog.find(row => row.feature === "structs" && inScope(row));
const feature = registry.features.find(row => row.id === "structs");
const focused = { ...feature, anchors: feature.anchors.filter(anchor => anchor.fixture === name),
  requiredAssertions: feature.requiredAssertions.filter(inScope) };
const candidate = snapshot.completion.items.find(item => item.label === "Cell");
const pos = (line, character) => ({ line, character });
const range = (line, begin, end) => ({ start: pos(line, begin), end: pos(line, end) });
const full = range(2, 17, 21), prefix = range(2, 17, 17);

function assertLayers(item, state, defaults) {
  const completion = { items: [item], isIncomplete: false, ...(defaults && { itemDefaults: defaults }) };
  assertResponse(completion, state);
}

function assertResponse(completion, state, observation = snapshot) {
  const managed = { [name]: { ...observation, completion } };
  const external = Object.fromEntries(["languageServices", "lsp", "editor"].map(layer => [layer, { [name]: { completion } }]));
  const { evidence } = evaluate([focused], { [name]: { fixture } }, managed, {}, [contract], external).structs.completion;
  assert.deepEqual(evidence.map(e => [e.layer, e.state, e.assertions[0].state]).sort(),
    ["editor", "languageServices", "lsp", "session"].map(layer => [layer, state, state]));
}
test("A wrong insertion fails the bound struct completion on every layer", () => {
  assertLayers(candidate, "PASS");
  assertLayers({ ...candidate, insertText: "WRONG_SYMBOL" }, "FAIL");
});
test("B wrong filtering fails even if the struct inserts correctly", () => {
  assertLayers({ ...candidate, filterText: "NOT_CELL" }, "FAIL");
});
test("C verify the insert and the replacement ranges independently against this source", () => {
  assertLayers({ ...candidate, textEdit: { insert: prefix, replace: full, newText: "Cell" } }, "PASS");
  assertLayers({ ...candidate, textEdit: { insert: full, replace: full, newText: "Cell" } }, "FAIL");
  assertLayers({ ...candidate, textEdit: { insert: prefix, replace: range(2,17,22), newText: "Cell" } }, "FAIL");
  assertLayers({ ...candidate, textEdit: { ...full, newText: "Cell" } }, "FAIL");
  assertLayers({ ...candidate, textEdit: { range: { insert: prefix, replace: full }, newText: "Cell" } }, "FAIL");
  for (const bad of [range(1,17,21), range(2,16,21), range(2,17,200), range(2,21,17),
    { start: pos(2,17), end: pos(3,0) }])
    assertLayers({ ...candidate, textEdit: { range: bad, newText: "Cell" } }, "FAIL");
});
test("D a bad effective edit, command, format or extra edit fails with a correct label and insertText", () => {
  assertLayers({ ...candidate, textEdit: { range: full, newText: "Other" } }, "FAIL");
  assertLayers({ ...candidate, textEditText: "Other" }, "FAIL", { editRange: full });
  assertLayers({ ...candidate, insertTextFormat: 2 }, "FAIL");
  assertLayers({ ...candidate, kind: 15, insertTextFormat: 2 }, "FAIL");
  assertLayers({ ...candidate, command: { title: "Edit", command: "editor.action.clipboardCutAction" } }, "FAIL");
  for (const bad of [full, prefix, range(0,0,1)])
    assertLayers({ ...candidate, additionalTextEdits: [{ range: bad, newText: "" }] }, "FAIL");
});
test("E approving a wrong effective completion edit leaves the independent assertion red", t => {
  const dir = mkdtempSync(join(tmpdir(), "xenon-effective-edit-"));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const file = join(dir, name + ".snapshot.json"), observation = structuredClone(snapshot);
  const item = observation.completion.items.find(item => item.label === "Cell");
  item.textEdit = { range: full, newText: "WRONG_SYMBOL" };
  const text = JSON.stringify(observation);
  updateSnapshot(file, text, undefined);
  assert.deepEqual(verifySnapshots([name], { [name]: readSnapshot(file) }, { [name]: text }), []);
  const approved = JSON.parse(readSnapshot(file));
  assertResponse(approved.completion, "FAIL", approved);
});
test("F LSP defaults, precedence and declared filtering permit legitimate differences", () => {
  const item = { label: "Cell", detail: candidate.detail, kind: 22 };
  assertLayers(item, "PASS");
  assertLayers({ ...item, insertText: "", filterText: "", sortText: "" }, "PASS");
  assertLayers({ ...item, textEditText: "unused without a default edit range" }, "PASS");
  assertLayers({ ...item, insertText: "unused", textEdit: { newText: "Cell", range: full } }, "PASS");
  assertLayers({ ...item, insertText: "unused" }, "PASS", { editRange: full, insertTextFormat: 1 });
  assertLayers({ ...item, textEditText: "Cell" }, "PASS", { editRange: { insert: prefix, replace: full } });
  assertLayers({ ...item, insertTextFormat: 1 }, "PASS", { insertTextFormat: 2 });
  assertLayers(item, "FAIL", { insertTextFormat: 2 });
  assertLayers({ ...item, filterText: null }, "FAIL");
  const explicit = { label: "Entry", insertText: "Entries", filterText: "look up", sortText: "0" };
  assert.equal(checkCompletionItem("use En;", 6, explicit, {}, explicit), true);
  assert.equal(checkCompletionItem("use En;", 6, { ...explicit, sortText: "1" }, {}, explicit), false);
});
test("applying edits uses original UTF-16 coordinates for the entire document", () => {
  const source = "/*🌒*/\r\nobj.Co + n;", cursor = source.indexOf("Co") + 2;
  const insert = range(1,4,6), item = { label: "Count", textEdit: { range: insert, newText: "Count" },
    additionalTextEdits: [{ range: range(0,6,6), newText: "!" }] };
  assert.equal(applyCompletionItem(source, cursor, item).text, "/*🌒*/!\r\nobj.Count + n;");
  assert.throws(() => applyCompletionItem(source, cursor, { ...item, additionalTextEdits: [
    { range: insert, newText: "bad" }] }), /Overlapping/);
});
