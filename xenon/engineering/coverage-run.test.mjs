import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { acceptLexical, acceptManaged, collectLayer, confirmInputs, fingerprintInputs, writeRunReport } from "./coverage-run.mjs";

const run = { id: "current", inputHash: "sources" };
const query = { id: "outline", method: "textDocument/documentSymbol", file: "sample.xe", step: 0 };
const lexicalQuery = { fixture: "sample", id: "word", method: "textmate", file: "sample.xe", step: 0 };
const cases = { sample: { hash: "fixture", fixture: { steps: [
  { file: "sample.xe", queries: [query], lexical: [lexicalQuery] },
] } } };
const managed = { runId: run.id, inputHash: run.inputHash, layer: "managed", fixture: "sample", fixtureHash: "fixture",
  queries: [query], observation: '{"outline":[]}' };
const lexical = { runId: run.id, inputHash: run.inputHash, layer: "lexical", grammarHash: "grammar",
  fixtureHashes: { sample: "fixture" }, queries: [lexicalQuery], observation: '{"sample#word":null}' };

test("managed results bind current run, inputs, fixture bytes, ordered requests and observation IDs", () => {
  assert.deepEqual(acceptManaged({ sample: managed }, cases, run).results.sample, { outline: [] });
  for (const changed of [
    { runId: "old" }, { inputHash: "old" }, { layer: "lexical" }, { fixture: "other" }, { fixtureHash: "old" },
    { queries: [] }, { queries: [{ ...query, method: "workspace/symbol" }] }, { queries: [{ ...query, step: 1 }] },
    { queries: [{ ...query, file: "other.xe" }] }, { observation: '{"other":[]}' }, { observation: "" },
  ]) assert.throws(() => acceptManaged({ sample: { ...managed, ...changed } }, cases, run));
  assert.throws(() => acceptManaged({ sample: managed, stale: managed }, cases, run));
  assert.throws(() => acceptManaged({}, cases, run));
});

test("scope results bind the exact grammar and every fixture, including executed checks without a match", () => {
  assert.deepEqual(acceptLexical(lexical, cases, run, "grammar"), { "sample#word": null });
  for (const changed of [
    { grammarHash: "old" }, { fixtureHashes: {} }, { queries: [{ ...lexicalQuery, id: "different" }] },
    { observation: "{}" }, { runId: "old" }, { inputHash: "old" }, { layer: "managed" },
  ]) assert.throws(() => acceptLexical({ ...lexical, ...changed }, cases, run, "grammar"));
});

test("exit failure, missing input, changed source and malformed reports discard the producer's apparent results", () => {
  let accepted = false;
  const failed = collectLayer("managed", run, () => "h", () => false, () => { accepted = true; return { misleading: true }; });
  assert.equal(accepted, false);
  assert.equal(failed.data, undefined);
  assert.equal(failed.execution.state, "NOT_RUN");
  const hashes = ["before", "after"];
  const changed = collectLayer("managed", run, () => hashes.shift(), () => true, () => ({ misleading: true }));
  assert.match(changed.execution.message, /changed/);
  assert.equal(changed.data, undefined);
  const malformed = collectLayer("managed", run, () => "h", () => true, () => JSON.parse("bad"));
  assert.equal(malformed.execution.state, "NOT_RUN");
  const missing = collectLayer("managed", run, () => { throw new Error("missing source"); }, () => true, () => ({}));
  assert.match(missing.execution.message, /missing source/);
  const successful = collectLayer("lexical", run, () => "h", () => true, () => ({ token: "value" }));
  assert.equal(successful.execution.state, "PASS");
  assert.deepEqual(successful.data, { token: "value" });
  confirmInputs(successful, () => "changed while the other layer was running");
  assert.equal(successful.execution.state, "NOT_RUN");
  assert.equal(successful.data, undefined);
});

test("fingerprint includes file names, dirty contents and configuration; starting a run invalidates the previous artifact", t => {
  const directory = mkdtempSync(join(tmpdir(), "xenon-run-"));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  const source = join(directory, "input");
  const fingerprint = configuration => fingerprintInputs([["source", source]], configuration);
  writeFileSync(source, "one");
  const original = fingerprint({ mode: "Release" });
  assert.notEqual(original, fingerprint({ mode: "Debug" }));
  assert.notEqual(original, fingerprintInputs([["renamed", source]], { mode: "Release" }));
  writeFileSync(source, "two");
  assert.notEqual(original, fingerprint({ mode: "Release" }));
  const report = join(directory, "report.json");
  writeRunReport(report, { run: { id: "old", state: "PASS" }, features: { old: {} } });
  writeRunReport(report, { run: { id: "new", state: "NOT_RUN" }, features: {} });
  assert.deepEqual(JSON.parse(readFileSync(report)), { run: { id: "new", state: "NOT_RUN" }, features: {} });
});
