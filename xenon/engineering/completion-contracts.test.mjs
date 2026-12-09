import assert from "node:assert/strict";
import { expandLayerBindings } from "./coverage-layers.mjs";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fixtureSites } from "./fixture-sites.mjs";
import { readSnapshot, updateSnapshot, verifySnapshots } from "./fixture-snapshots.mjs";
import { checkContract } from "./semantic-contracts.mjs";

const read = path => JSON.parse(readFileSync(new URL(path, import.meta.url), "utf8"));
const fixture = "completion-return-operand";
const path = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + fixture;
const sites = fixtureSites(read(path + ".fixture.json"));
const contracts = expandLayerBindings(read("./language-service-contracts.json")).filter(c => c.fixture === fixture &&
  ["direct-return-operand", "complete-return-operand"].includes(c.query));

test("a differently labeled semantic candidate cannot filter or insert a forbidden return-operand keyword", () => {
  const observed = read(path + ".snapshot.json");
  const binding = observed["compiler-return-operand"];
  const anchor = { ...binding, ...sites.get("compiler-return-operand").tokenSite(binding) };
  for (const contract of contracts) {
    const entry = sites.get(contract.query);
    function assertion(actual) {
      const result = checkContract(contract, { ...contract, actual, anchors: [anchor], site: entry.site,
        source: entry.source, queryAt: entry.query.at, projected: false });
      return result.assertions.find(a => a.id === "no-namespace").state;
    }
    for (const key of ["filterText", "insertText", "textEdit", "additionalTextEdits"]) {
      const actual = structuredClone(observed[contract.query]);
      assert.equal(assertion(actual), "PASS");
      const other = actual.items.find(i => i.label === "true");
      assert.ok(other);
      const [start,end] = entry.site(entry.query.at).range.split("..").map(coordinate => {
        const [line, character] = coordinate.split(":").map(Number);
        return { line, character };
      });
      const edit = { newText: "namespace", range: { start, end } };
      other[key] = key === "textEdit" ? edit : key === "additionalTextEdits" ? [edit] : "namespace";
      assert.equal(assertion(actual), "FAIL", contract.layer + "/" + key);
    }
    if (contract.layer === "editor") {
      const actual = structuredClone(observed[contract.query]);
      actual.items.push({ label: "namespace", kind: 15, insertTextFormat: 2, insertText: "namespace ${1:name}" });
      assert.equal(assertion(actual), "PASS");
    }
  }
});

test("a reviewed snapshot that includes a declaration keyword still fails its return-operand contract", t => {
  const directory = mkdtempSync(join(tmpdir(), "xenon-completion-"));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  const saved = join(directory, fixture + ".snapshot.json");
  assert.deepEqual(contracts.map(c => c.layer).sort(), ["editor", "languageServices", "lsp", "session"]);
  for (const contract of contracts) {
    const observed = read(path + ".snapshot.json");
    const binding = observed["compiler-return-operand"];
    const anchor = { ...binding, ...sites.get("compiler-return-operand").tokenSite(binding) };
    const entry = sites.get(contract.query);
    const actual = observed[contract.query];
    const check = () => checkContract(contract, { ...contract, actual, queryAt: entry.query.at,
      site: entry.site, source: entry.source, anchors: [anchor], projected: false });
    assert.equal(check().state, "PASS");
    for (const keyword of ["namespace", "public"]) {
      actual.items.push({ label: keyword, detail: "keyword", kind: contract.layer === "languageServices" ? "Keyword" : 14 });
      updateSnapshot(saved, JSON.stringify(observed), readSnapshot(saved));
      assert.deepEqual(verifySnapshots([fixture], { [fixture]: readSnapshot(saved) }, { [fixture]: JSON.stringify(observed) }), []);
      assert.deepEqual(check().assertions.filter(a => a.state === "FAIL").map(a => a.id), ["no-" + keyword]);
      actual.items.pop();
    }
    actual.isIncomplete = true;
    assert.deepEqual(check().assertions.filter(a => a.state === "FAIL").map(a => a.id), ["no-namespace", "no-public"]);
    actual.isIncomplete = false;
    actual.items.find(item => item.label === "new").detail = "declaration keyword";
    assert.deepEqual(check().assertions.filter(a => a.state === "FAIL").map(a => a.id), ["allocation-keyword"]);
  }
});
