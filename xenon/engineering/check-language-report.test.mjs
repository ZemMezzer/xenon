import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import test from "node:test";
import { verifyLanguageReport } from "./check-language-report.mjs";
import { evaluate } from "./feature-coverage.mjs";
import { acceptsLayer, expandLayerBindings, layers } from "./coverage-layers.mjs";

test("the wrapper rejects stale reports, omitted cells and skipped required layers despite a PASS summary", () => {
  const { features } = JSON.parse(readFileSync(new URL("./language-feature-registry.json", import.meta.url)));
  const operations = ["compiler", "tokens", "completion", "hover", "definition", "typeDefinition", "implementation",
    "references", "rename", "signatureHelp", "diagnostics", "documentSymbols", "workspaceSymbols", "inlayHints"];
  const report = { run: { id: "24be453a-8803-49c8-a45b-428378a786ef", scope: "core", mode: "combined", started: "2000-01-01T00:00:00Z",
    state: "PASS", layers: {} }, snapshotErrors: [], features: {}, counts: { PASS: 0, FAIL: 0, MISSING: 0, NOT_RUN: 0, NOT_APPLICABLE: 0 } };
  report.layerCounts = Object.fromEntries(layers.map(l => [l, { ...report.counts, PREREQUISITE: 0 }]));
  for (const layer of ["managed", "languageServices", "lsp"])
    report.run.layers[layer] = { state: "PASS", layer, inputHash: "1".repeat(64) };
  for (const feature of features) {
    const row = report.features[feature.id] = {};
    const bindings = [...feature.anchors.map(a => ({ ...a, layer: "compiler", capability: "compiler", ids: [a.query] })),
      ...expandLayerBindings(feature.requiredAssertions ?? [])];
    for (const op of operations) {
      const applies = !(op in (feature.notApplicable ?? {}));
      const evidence = bindings.filter(b => b.capability === op).map(b => ({ fixture: b.fixture, query: b.query,
        layer: b.layer, check: b.fixture + "#" + b.query, state: "PASS", assertions: b.ids.map(id => ({
          id, state: "PASS", ...(b.layer === "compiler" ? {} : { message: [feature.id, op, b.layer, b.fixture, b.query, id].join("/") + ": Matched" }),
        })) }));
      const cell = row[op] = { state: applies ? "PASS" : "NOT_APPLICABLE", requirement: applies ? "Required" : "NOT_APPLICABLE", layers: {}, evidence };
      report.counts[cell.state]++;
      for (const layer of layers) {
        const active = applies && (acceptsLayer(op, layer) || layer === "compiler");
        const represented = evidence.some(group => group.layer === layer);
        cell.layers[layer] = { state: !active ? "NOT_APPLICABLE" : layer === "session" && !represented ? "MISSING" : "PASS",
          requirement: active ? layer === "session" ? "Optional" : "Required" : "NOT_APPLICABLE" };
        if (layer === "compiler" && active && op !== "compiler") cell.layers[layer].prerequisite = "compiler";
        report.layerCounts[layer][cell.layers[layer].prerequisite ? "PREREQUISITE" : cell.layers[layer].state]++;
      }
    }
  }
  const start = report.run.started;
  assert.equal(verifyLanguageReport(report, start).id, report.run.id);
  assert.equal(verifyLanguageReport(report, start, report.run.id).id, report.run.id);
  assert.throws(() => verifyLanguageReport(report, start, "51c42a26-c906-46f1-b820-6c62e6dbd488"));
  // Exercise the evaluator and the report gate together. Keep the surrounding
  // PASS summary and genuine binding IDs even when a required result is absent.
  const dir = new URL("../tests/Xenon.LanguageServer.Tests/Fixtures/", import.meta.url);
  const read = file => JSON.parse(readFileSync(new URL(file, dir), "utf8"));
  const fixtures = readdirSync(dir).filter(f => f.endsWith(".fixture.json")).map(f => f.slice(0, -13));
  const cases = Object.fromEntries(fixtures.map(name => [name, { fixture: read(name + ".fixture.json") }]));
  const managed = Object.fromEntries(fixtures.map(name => [name, read(name + ".snapshot.json")]));
  const catalog = expandLayerBindings(JSON.parse(readFileSync(new URL("./language-service-contracts.json", import.meta.url))));
  const target = "struct-construction-services", query = "completion";
  const bound = row => row.layer === "lsp" && row.fixture === target && row.query === query;
  const observed = { lsp: { [target]: { [query]: managed[target][query] } } };
  for (const [expected, contracts, external] of [
    ["PASS", catalog, observed],
    ["NOT_RUN", catalog, {}],
    ["MISSING", catalog.filter(c => !bound(c)), observed],
  ]) {
    const cell = evaluate(features, cases, managed, contracts, external).structs.completion;
    const executed = cell.evidence.find(bound);
    assert.equal(executed.assertions[0].id, "bound-candidate");
    assert.equal(executed.assertions[0].state, expected);
    const copy = structuredClone(report);
    copy.features.structs.completion.evidence.find(bound).assertions = executed.assertions;
    if (expected === "PASS") assert.equal(verifyLanguageReport(copy, start).id, report.run.id);
    else assert.throws(() => verifyLanguageReport(copy, start), /Unsuccessful or misattributed assertion/);
  }
  assert.throws(() => verifyLanguageReport(report, "2000-01-02"), /stale/);
  const changes = [
    r => { r.run.scope = "editor"; },
    r => { delete r.run.scope; },
    r => delete r.features.destructors.workspaceSymbols,
    r => { r.features.destructors.workspaceSymbols.state = "NOT_RUN"; },
    r => { r.features.destructors.workspaceSymbols.layers.lsp.state = "NOT_RUN"; },
    r => { r.features.destructors.workspaceSymbols.layers.lsp = { requirement: "NOT_APPLICABLE", state: "NOT_APPLICABLE" }; },
    r => { r.counts.PASS = 0; },
    r => { r.run.layers.lsp.state = "NOT_RUN"; },
    r => { r.snapshotErrors.push("SNAPSHOT FAIL"); },
    r => { for (const row of Object.values(r.features)) for (const cell of Object.values(row)) cell.evidence = []; },
    r => { delete r.layerCounts; },
    r => { r.layerCounts.compiler.PREREQUISITE--; },
    r => { delete r.features.destructors.workspaceSymbols.layers.compiler.prerequisite; },
    r => { r.features.destructors.workspaceSymbols.evidence.pop(); },
    r => { const groups = r.features.destructors.workspaceSymbols.evidence; groups.push(groups[0]); },
    r => { const groups = r.features.destructors.workspaceSymbols.evidence; groups[1] = structuredClone(groups[0]); },
    r => { const groups = r.features.destructors.workspaceSymbols.evidence; groups[1].assertions = groups[0].assertions; },
    r => { r.features.destructors.workspaceSymbols.evidence[0].query = "unrelated"; },
    r => { r.features.destructors.workspaceSymbols.evidence[0].assertions[0].id = "other"; },
    r => { r.features.destructors.workspaceSymbols.evidence[0].assertions[0].state = "NOT_RUN"; },
    r => { const a = r.features.destructors.workspaceSymbols.evidence[0].assertions[0];
      a.message = a.message.replace(": Matched", ": Missing current observation or compiler anchor"); },
    r => { r.features.destructors.compiler.evidence[0].assertions = []; },
    r => { const groups = r.features.destructors.workspaceSymbols.evidence; groups[0].assertions[1] = groups[0].assertions[0]; },
    r => { r.features["free-functions"].hover.layers.session.state = "PASS"; },
    r => { r.features.destructors.workspaceSymbols.layers.session.state = "MISSING"; },
  ];
  for (const change of changes) {
    const bad = structuredClone(report);
    change(bad);
    assert.throws(() => verifyLanguageReport(bad, start));
  }
});
