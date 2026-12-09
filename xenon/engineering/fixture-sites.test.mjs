import assert from "node:assert/strict";
import test from "node:test";
import { fixtureSites } from "./fixture-sites.mjs";
import { evaluate } from "./feature-coverage.mjs";

function input() {
  return {
    files: {
      "app/main.xe": "🌙\r\nint /*@word*//*@pair.start*/An/*@inside*/swer = 42/*@pair.end*//*@punct*/;",
      "lib.xe": "/*@word*/Source",
    },
    steps: [
      { file: "app/main.xe", queries: [{ id: "binding", method: "compiler", at: "inside" },
        { id: "scope", at: "word", method: "textDocument/hover" }] },
      { file: "lib.xe", text: "🌙/*@word*/𝑿eno", queries: [{ id: "edited", method: "compiler", at: "word" }] },
      { file: "app/main.xe", text: "\r/*@word*/Other", queries: [{ id: "outline", method: "textDocument/documentSymbol" }] },
    ],
  };
}

test("sites are scoped to the query's version of every fixture document", () => {
  const sites = fixtureSites(input());
  const first = sites.get("binding");
  assert.equal(first.step, 0);
  assert.equal(first.file, "app/main.xe");
  assert.equal(first.query.method, "compiler");
  assert.deepEqual(first.site("word"), { uri: "app/main.xe", offset: 8, range: "1:4..1:10" });
  assert.equal(first.site("pair.start").range, "1:4..1:15");
  assert.equal(first.site("punct").range, "1:15..1:15");
  assert.equal(sites.get("scope").query.method, "textDocument/hover");
  assert.equal(first.site("word", "lib.xe").range, "0:0..0:6");
  const edited = sites.get("edited");
  assert.equal(edited.site("word").range, "0:2..0:7");
  assert.deepEqual(edited.tokenSite({ tokenStart: 2, spelling: "𝑿eno" }), edited.site("word"));
  const last = sites.get("outline");
  assert.equal(last.site("word").range, "1:0..1:5");
  assert.equal(last.site("word", "lib.xe").range, "0:2..0:7");
  assert.throws(() => last.site("inside"), /Missing marker/);
  assert.throws(() => last.site("word", "unknown.xe"), /Unknown fixture file/);
});

test("compiler ranges require the observed text and the query's marker inside the same token", () => {
  const sites = fixtureSites(input());
  const binding = sites.get("binding");
  assert.deepEqual(binding.tokenSite({ tokenStart: 8, spelling: "Answer" }), binding.site("word"));
  for (const bad of [undefined, {}, { tokenStart: -1, spelling: "Answer" },
    { tokenStart: 8, spelling: "Antler" }, { tokenStart: 8, spelling: "An" },
    { tokenStart: 17, spelling: "42" }, { tokenStart: 10.5, spelling: "s" }])
    assert.throws(() => binding.tokenSite(bad), /Observed compiler token/);
  assert.throws(() => sites.get("scope").tokenSite({ tokenStart: 8, spelling: "Answer" }), /compiler query/);
});

test("source sharing requires the same effective text for the entire fixture", () => {
  const fixture = input();
  const sites = fixtureSites(fixture);
  const anchor = sites.get("binding");
  assert.equal(sites.get("scope").sharesSource(anchor), true);
  assert.equal(sites.get("edited").sharesSource(anchor), false);
  assert.equal(anchor.sharesSource(sites.get("edited")), false);
  assert.equal(sites.get("outline").sharesSource(anchor), false);
  assert.equal(sites.get("outline").sharesSource(sites.get("edited")), false);
  assert.equal(sites.get("outline").sharesSource(fixtureSites(fixture).get("edited")), false);
  fixture.steps[2].text = fixture.files["app/main.xe"].replace("/*@inside*/", "");
  fixture.steps[1].text = fixture.files["lib.xe"];
  const remarked = fixtureSites(fixture);
  assert.equal(remarked.get("outline").sharesSource(remarked.get("binding")), true);
});

test("changing an imported declaration invalidates completion evidence against an unchanged use", () => {
  const source = "using Lib; int Main() { return /*@call*/Read(); }";
  const library = "namespace Lib; public int Read() { return 1; }";
  const fixture = { files: { "main.xe": source, "lib.xe": library }, steps: [
    { file: "main.xe", queries: [{ id: "binding", method: "compiler", at: "call" }] },
    { file: "lib.xe", text: library, queries: [] },
    { file: "main.xe", queries: [{ id: "complete", method: "textDocument/completion", at: "call" }] },
  ] };
  const feature = { id: "free-functions", name: "Free functions", anchors: [
    { fixture: "imports", query: "binding", node: "CallExpression", editorKind: "Function", spelling: "Read" },
  ] };
  const observed = {
    binding: { tokenStart: source.indexOf("/*@call*/"), spelling: "Read", tokenKind: "IdentifierToken",
      nodes: ["CallExpression"], editorKind: "Function", symbol: "int Read()" },
    complete: { isIncomplete: false, items: [{ label: "Read", kind: 3, detail: "int Read() · function" }] },
  };
  const contract = { feature: feature.id, fixture: "imports", query: "complete", capability: "completion", layer: "session",
    assertions: [{ id: "read-signature", kind: "completion", at: "call", label: "Read", itemKind: 3,
      detail: "int Read() · function" }] };
  feature.requiredAssertions = [{ capability: "completion", layer: "session", fixture: "imports", query: "complete", ids: ["read-signature"] }];
  const check = () => evaluate([feature], { imports: { fixture, expected: structuredClone(observed) } },
    { imports: observed }, [contract])[feature.id].completion.evidence[0].assertions[0].state;
  assert.equal(check(), "PASS");
  fixture.steps[1].text = "namespace Lib; public bool Read() { return true; }";
  assert.equal(check(), "NOT_RUN");
});

test("ambiguous fixtures and missing or reversed selections fail at their source", () => {
  const bad = (change, error) => {
    const fixture = input();
    change(fixture);
    assert.throws(() => fixtureSites(fixture), error);
  };
  bad(f => { f.files["lib.xe"] = "/*@x*/a/*@x*/"; }, /Duplicate marker/);
  bad(f => { f.files["app\\main.xe"] = ""; }, /Duplicate fixture file/);
  bad(f => { f.steps[0].queries[1].id = "binding"; }, /duplicate fixture query/);
  bad(f => { f.steps[1].queries[0].id = "binding"; }, /duplicate fixture query/);
  bad(f => { f.steps[1].queries[0].at = "inside"; }, /Missing marker/);
  bad(f => { f.steps[1].file = "../other.xe"; }, /Invalid fixture file/);
  bad(f => { f.steps[1].file = "missing.xe"; }, /Unknown step file/);
  for (const marked of ["/*@word*//*@r.start*/Value", "/*@word*//*@r.end*/Value/*@r.start*/"]) {
    bad(f => { f.steps[1].text = marked; f.steps[1].queries[0].selection = "r"; }, /Invalid marked range/);
  }
});
