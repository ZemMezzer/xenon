import assert from "node:assert/strict";
import test from "node:test";
import { expandLayerBindings } from "./coverage-layers.mjs";
import { evaluate } from "./feature-coverage.mjs";
import { fixtureSites } from "./fixture-sites.mjs";
import { checkContract } from "./semantic-contracts.mjs";
import { readFileSync } from "node:fs";

const read = path => JSON.parse(readFileSync(new URL(path, import.meta.url), "utf8"));
const name = "completion-return-operand", excluded = "excluded-ordinary", restored = "restored-ordinary";
const path = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + name;
const fixture = read(path + ".fixture.json"), snapshot = read(path + ".snapshot.json");
const sites = fixtureSites(fixture);
const selected = row => row.fixture === name && [excluded, restored].includes(row.query);
const contracts = expandLayerBindings(read("./language-service-contracts.json")).filter(selected);
const locals = read("./language-feature-registry.json").features.find(f => f.id === "locals");
const feature = { ...locals, requiredAssertions: locals.requiredAssertions.filter(selected),
  anchors: locals.anchors.filter(a => a.fixture === name) };
const surface = ["editor", "languageServices", "lsp", "session"];

function run(managed, external = {}) {
  const data = { [name]: managed };
  return evaluate([feature], { [name]: { fixture } }, data, {}, contracts,
    { languageServices: data, lsp: data, editor: data, ...external }).locals.completion.evidence;
}
function context(c) {
  const entry = sites.get(c.query);
  const anchors = feature.anchors.filter(a => entry.sharesSource(sites.get(a.query))).map(a => {
    const raw = snapshot[a.query];
    return { ...raw, ...sites.get(a.query).tokenSite(raw) };
  });
  return { ...c, queryAt: entry.query.at, site: entry.site, source: entry.source, projected: false,
    anchors, actual: structuredClone(snapshot[c.query]) };
}
test("one UTF-16 caret goes from an excluded string to the visible local when the quotes are replaced", () => {
  const before = sites.get(excluded), after = sites.get(restored);
  assert.equal(before.file, after.file);
  assert.equal(after.step, before.step + 1);
  assert.equal(before.source.replace('"answer"', " answer "), after.source);
  assert.equal(before.site("caret").offset, after.site("caret").offset);
  assert.deepEqual(contracts.filter(c => c.query === excluded).map(c => c.layer).sort(), surface);
  assert.deepEqual(contracts.filter(c => c.query === restored).map(c => c.layer).sort(), surface);
  assert.equal(run(snapshot).filter(row => row.state === "PASS").length, 8);
});
test("only a complete, unprojected, empty response proves suppression in this literal", () => {
  const disguised = { label: "answer", kind: 15, insertTextFormat: 2, insertText: "answer" };
  for (const contract of contracts.filter(c => c.query === excluded)) {
    const probe = context(contract);
    for (const actual of [[], {}, { items: [] }, { isIncomplete: true, items: [] },
      { isIncomplete: false, items: [disguised] }, { isIncomplete: false, items: [{ label: "irrelevant" }] },
      snapshot[restored]]) {
      assert.equal(checkContract(contract, { ...probe, actual }).state, "FAIL", contract.layer);
    }
    assert.equal(checkContract(contract, { ...probe, projected: true }).state, "FAIL");
    assert.equal(checkContract(contract, { ...probe, actual: undefined }).state, "NOT_RUN");
  }
  const missing = run(snapshot, { editor: {} }).filter(e => e.query === excluded);
  assert.deepEqual(missing.filter(e => e.state === "NOT_RUN").map(e => e.layer), ["editor"]);
  assert.equal(missing.filter(e => e.state === "PASS").length, 3);
});
test("an empty response requires this compiler exclusion and an independently bound visible local", () => {
  for (const change of [probe => { delete probe.completionContext; },
    probe => { probe.completionContext.isSuppressed = false; },
    probe => { probe.completionContext.offset++; },
    probe => { probe.completionContext.visibleLocals = []; },
    probe => { probe.completionContext.visibleLocals.forEach(local => { local.declarationStart++; }); },
    probe => { probe.spelling = "unrelated"; },
    probe => { probe.tokenKind = "IdentifierToken"; }]) {
    const data = structuredClone(snapshot);
    change(data["compiler-excluded-caret"]);
    assert.ok(run(data).filter(e => e.query === excluded).every(e => e.state !== "PASS"));
  }
  const data = structuredClone(snapshot);
  data["compiler-visible-local"].symbol = "int unrelated";
  assert.ok(run(data).filter(e => e.query === excluded).every(e => e.state !== "PASS"));
});
test("after the edit a snippet cannot replace the bound local and an empty list fails", () => {
  const contract = contracts.find(c => c.query === restored && c.layer === "editor"), probe = context(contract);
  const snippet = { label: "answer", kind: 15, insertTextFormat: 2, insertText: "answer(${1})" };
  for (const items of [[], [snippet]]) {
    assert.equal(checkContract(contract, { ...probe, actual: { isIncomplete: false, items } }).state, "FAIL");
  }
  probe.actual.items.push(snippet);
  assert.equal(checkContract(contract, probe).state, "PASS");
  const data = structuredClone(snapshot);
  data["compiler-restored-caret"].completionContext.isSuppressed = true;
  assert.ok(run(data).filter(e => e.query === restored).every(e => e.state !== "PASS"));
});
