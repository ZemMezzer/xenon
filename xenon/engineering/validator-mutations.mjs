import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { acceptManaged, collectLayer, fingerprintInputs } from "./coverage-run.mjs";
import { expandLayerBindings } from "./coverage-layers.mjs";
import { checkApplicability, contractFailures, evaluate } from "./feature-coverage.mjs";
import { readSnapshot, updateSnapshot, verifySnapshots } from "./fixture-snapshots.mjs";

const read = file => JSON.parse(readFileSync(new URL(file, import.meta.url), "utf8"));
const registry = read("./language-feature-registry.json").features;
const catalog = expandLayerBindings(read("./language-service-contracts.json"));
const fixturePath = "../tests/Xenon.LanguageServer.Tests/Fixtures/";
export const requiredExperiments = Object.freeze(["A", "B", "C", "D", "F", "G", "H", "I", "K", "L"]);

// Each surface receives its own test double. All controls and mutations exercise
// the real evaluator with the reviewed feature, source, anchors and predicates.
function scenario(id, name, operation, query) {
  const original = registry.find(feature => feature.id === id);
  const matches = binding => binding.fixture === name && binding.capability === operation &&
    (query === undefined || binding.query === query);
  const contracts = structuredClone(catalog.filter(c => c.feature === id && matches(c)));
  const feature = { ...structuredClone(original), anchors: original.anchors.filter(a => a.fixture === name),
    requiredAssertions: expandLayerBindings(original.requiredAssertions, "required assertion").filter(matches) };
  const fixture = read(fixturePath + name + ".fixture.json");
  const ids = new Set([...feature.anchors, ...contracts].map(row => row.query));
  for (const step of fixture.steps) {
    step.queries = step.queries.filter(q => ids.has(q.id));
    step.lexical = [];
  }
  const baseline = read(fixturePath + name + ".snapshot.json");
  const managed = { [name]: structuredClone(baseline) };
  const external = Object.fromEntries(["lsp", "editor", "languageServices"].map(layer =>
    [layer, { [name]: structuredClone(baseline) }]));
  const cases = { [name]: { fixture } };
  const check = () => evaluate([feature], cases, managed, {}, contracts, external);
  const cell = () => check()[id][operation];
  assert.equal(cell().state, "PASS", id + "/" + operation + " control");
  return { name, id, operation, cases, managed, baseline, external, contracts, feature, check, cell };
}

function destructor() {
  return scenario("destructors", "allocator-lifecycle", "workspaceSymbols", "ws-documentValue");
}

function scoped(directoryPrefix, run) {
  const folder = mkdtempSync(join(tmpdir(), directoryPrefix));
  try { return run(folder); }
  finally { rmSync(folder, { recursive: true, force: true }); }
}

function approveChangedSnapshot(s) {
  return scoped("xenon-validator-snapshot-", dir => {
    const target = join(dir, s.name + ".snapshot.json");
    const current = JSON.stringify(s.managed[s.name]);
    const compare = () => verifySnapshots([s.name], { [s.name]: readSnapshot(target) }, { [s.name]: current });
    updateSnapshot(target, JSON.stringify(s.baseline), undefined);
    assert.match(compare()[0], /SNAPSHOT FAIL/);
    updateSnapshot(target, current, readSnapshot(target));
    assert.deepEqual(compare(), []);
    return "PASS";
  });
}

function outcome(s, layer, state) {
  const report = s.check();
  const cell = report[s.id][s.operation];
  assert.equal(cell.state, state);
  assert.equal(cell.layers[layer].state, state);
  const failures = contractFailures(report);
  assert.ok(failures.length > 0);
  assert.ok(failures.every(f => f.feature === s.id && f.operation === s.operation && f.evidence.layer === layer));
  return { feature: s.id, capability: s.operation, layer, state: cell.state,
    assertions: failures.flatMap(({ evidence }) => evidence.assertions.map(({ id, state }) => ({ query: evidence.query, id, state }))) };
}

export const experiments = {
  A() {
    const s = destructor(), results = s.managed[s.name], query = "ws-documentValue";
    assert.deepEqual(results[query].filter(v => v.name.startsWith("~")).map(v => v.name).sort(), ["~ChildValue", "~Value"]);
    results[query] = results[query].filter(v => !v.name.startsWith("~"));
    return { snapshot: approveChangedSnapshot(s), ...outcome(s, "session", "FAIL") };
  },
  B() {
    const structs = scenario("structs", "struct-construction-services", "completion", "completion");
    const d = destructor();
    const q = structs.cases[structs.name].fixture.steps.flatMap(s => s.queries).find(q => q.id === "completion");
    assert.equal(structs.contracts[0].assertions[0].label, "Cell");
    q.features = ["structs", "destructors"];
    const report = evaluate([structs.feature, d.feature], { ...structs.cases, ...d.cases },
      { ...structs.managed, ...d.managed }, {}, [...structs.contracts, ...d.contracts],
      Object.fromEntries(Object.keys(structs.external).map(l => [l, { ...structs.external[l], ...d.external[l] }])));
    assert.equal(report.structs.completion.state, "PASS");
    assert.equal(report.destructors.compiler.state, "PASS");
    assert.equal(report.destructors.completion.state, "MISSING");
    return { query: q.id, legitimateFeature: "structs", legitimateState: report.structs.completion.state,
      feature: "destructors", capability: "completion", state: report.destructors.completion.state };
  },
  C() {
    const s = scenario("static-members", "static-type-members", "tokens", "tokens");
    const tokens = s.managed[s.name].tokens;
    const field = tokens.findIndex(t => t.endsWith(" Default | field static"));
    assert.notEqual(field, -1);
    tokens[field] = tokens[field].replace(" | field ", " | variable ");
    return { snapshot: approveChangedSnapshot(s), ...outcome(s, "session", "FAIL") };
  },
  D() {
    const s = scenario("locals", "completion-return-operand", "completion");
    const response = s.external.lsp[s.name]["complete-return-operand"];
    assert.equal(response.isIncomplete, false);
    response.items.push({ label: "namespace", kind: 14, detail: "keyword" });
    const result = outcome(s, "lsp", "FAIL");
    assert.deepEqual(result.assertions.filter(a => a.state === "FAIL").map(a => a.id), ["no-namespace"]);
    return result;
  },
  F() {
    const s = scenario("shadowing", "nested-shadow-services", "definition");
    assert.deepEqual(contractFailures(s.check()), []);
    delete s.external.lsp[s.name]["def-inner"];
    const result = outcome(s, "lsp", "NOT_RUN");
    assert.equal(result.assertions.length, 1);
    assert.equal(result.assertions[0].query, "def-inner");
    assert.equal(result.assertions[0].state, "NOT_RUN");
    assert.equal(s.cell().evidence.find(e => e.query === "def-outer" && e.layer === "lsp").state, "PASS");
    return { ...result, contractsGate: "FAIL" };
  },
  G() {
    return scoped("xenon-validator-inputs-", dir => {
      const file = join(dir, "implementation.cs");
      writeFileSync(file, "class Service { public int Read() => 1; }");
      const fingerprint = () => fingerprintInputs([["managed", file]], { configuration: "Release" });
      const query = { id: "symbols", method: "workspace/symbol", file: "main.xe", step: 0 };
      const cases = { sample: { hash: "fixture", fixture: { steps: [{ file: query.file, queries: [query] }] } } };
      const envelope = { runId: "first", inputHash: fingerprint(), layer: "managed", fixture: "sample",
        fixtureHash: "fixture", queries: [query], observation: '{"symbols":[]}' };
      const replay = id => collectLayer("managed", { id }, fingerprint, () => true,
        run => acceptManaged({ sample: envelope }, cases, run));
      assert.equal(replay("first").execution.state, "PASS");
      assert.equal(replay("second").execution.state, "NOT_RUN");
      writeFileSync(file, "class Service { public int Read() => 2; }");
      assert.notEqual(fingerprint(), envelope.inputHash);
      const stale = replay("first");
      assert.equal(stale.execution.state, "NOT_RUN");
      assert.equal(stale.data, undefined);
      return { layer: "managed", state: stale.execution.state, reason: stale.execution.message, changedSource: true };
    });
  },
  H() {
    const s = destructor(), cell = "destructors/workspaceSymbols";
    const inventory = Object.fromEntries(Object.entries(read("./language-applicability.json"))
      .map(([reason, cells]) => [reason, cells.filter(c => c.startsWith("destructors/"))]).filter(([, cells]) => cells.length));
    checkApplicability(inventory, [s.feature]);
    const reason = "Workspace search has no independently named destructor declaration to index.";
    s.feature.notApplicable = { ...s.feature.notApplicable, workspaceSymbols: reason };
    assert.throws(() => checkApplicability(inventory, [s.feature]), /Unreviewed applicability change for destructors\/workspaceSymbols/);
    inventory[reason] = [cell];
    checkApplicability(inventory, [s.feature]);
    assert.throws(s.check, /Invalid required assertion binding/);
    s.feature.requiredAssertions = [];
    assert.throws(s.check, /Invalid contract binding/);
    s.contracts.length = 0;
    assert.equal(s.cell().state, "NOT_APPLICABLE");
    return { cell, unilateralRegistryEdit: { schema: "FAIL", message: "Unreviewed applicability change for " + cell },
      coordinatedEdit: { schema: "PASS", capabilityState: s.cell().state, manualReviewRequired: true },
      independentReview: { verdict: "REJECT", reason: "Both destructor declarations are indexed under their own names and declaring types.",
        declarations: s.baseline["ws-documentValue"].filter(item => item.name.startsWith("~")) } };
  },
  I() {
    const s = scenario("shadowing", "nested-shadow-services", "definition");
    const actual = s.external.lsp[s.name];
    assert.notDeepEqual(actual["def-inner"], actual["def-outer"]);
    actual["def-inner"] = structuredClone(actual["def-outer"]);
    const result = outcome(s, "lsp", "FAIL");
    assert.ok(result.assertions.every(a => a.query === "def-inner"));
    return result;
  },
  K() {
    const s = destructor(), c = s.contracts.find(c => c.layer === "lsp");
    assert.ok(s.external.lsp[s.name][c.query].length > 0);
    const predicate = c.assertions[0];
    c.assertions[0] = { id: predicate.id, kind: "nonEmpty", at: predicate.at };
    let schemaError;
    assert.throws(s.check, error => {
      schemaError = error.message;
      return /predicate|assertion/i.test(schemaError) && schemaError.includes("nonEmpty");
    });
    return { feature: s.id, capability: s.operation, state: "FAIL", schemaError };
  },
  L() {
    const s = destructor(), c = s.contracts.find(c => c.layer === "lsp");
    assert.equal(c.assertions.length, 2);
    const skipped = c.assertions.pop();
    const result = outcome(s, "lsp", "MISSING");
    assert.deepEqual(result.assertions.map(a => [a.id, a.state]), [[c.assertions[0].id, "PASS"], [skipped.id, "MISSING"]]);
    return result;
  },
};

export function runExperiment(id) {
  return { id, type: "validator test double", control: "PASS", mutation: experiments[id]() };
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  assert.deepEqual(Object.keys(experiments), requiredExperiments);
  console.log(JSON.stringify({ experiments: requiredExperiments.map(runExperiment) }, null, 2));
}
