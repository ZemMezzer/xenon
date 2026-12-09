import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { acceptsLayer, expandLayerBindings, layers } from "./coverage-layers.mjs";

const registry = JSON.parse(readFileSync(new URL("./language-feature-registry.json", import.meta.url))).features;
const capabilities = new Set(["compiler", "lexical", ...registry.flatMap(f =>
  [...(f.requiredAssertions ?? []).map(a => a.capability), ...Object.keys(f.notApplicable ?? {})])]);
const catalog = expandLayerBindings(JSON.parse(readFileSync(new URL("./language-service-contracts.json", import.meta.url))));
const identity = (feature, operation, binding) => [feature, operation, binding.layer, binding.fixture, binding.query].join("/");
const emptyCounts = () => ({ PASS: 0, FAIL: 0, MISSING: 0, NOT_RUN: 0, NOT_APPLICABLE: 0 });

function sameIds(actual, expected) {
  return Array.isArray(actual) && actual.length === expected.size &&
    new Set(actual).size === actual.length && actual.every(id => expected.has(id));
}

function expectedEvidence() {
  const expected = new Map(), implemented = new Set();
  function add(id, ids) {
    if (expected.has(id) || !ids.length || new Set(ids).size !== ids.length) throw Error("Invalid reviewed binding " + id);
    expected.set(id, new Set(ids));
  }
  for (const feature of registry) {
    for (const anchor of feature.anchors)
      add(identity(feature.id, "compiler", { ...anchor, layer: "compiler" }), [anchor.query]);
    for (const binding of expandLayerBindings(feature.requiredAssertions ?? [], "required assertion"))
      add(identity(feature.id, binding.capability, binding), binding.ids);
  }
  for (const contract of catalog) {
    const id = identity(contract.feature, contract.capability, contract);
    if (!expected.has(id) || implemented.has(id) || !sameIds(contract.assertions.map(a => a.id), expected.get(id)))
      throw Error("Contract and obligation differ for " + id);
    implemented.add(id);
  }
  for (const id of expected.keys())
    if (id.split("/")[2] !== "compiler" && !implemented.has(id)) throw Error("Unimplemented reviewed obligation " + id);
  return expected;
}

function verifyCellEvidence(feature, capability, cell, remaining) {
  if (!Array.isArray(cell.evidence)) throw Error("No evidence list for " + feature + "/" + capability);
  const observedLayers = new Set();
  for (const group of cell.evidence) {
    const key = identity(feature, capability, group), required = remaining.get(key);
    if (!required || !remaining.delete(key) || group.check !== group.fixture + "#" + group.query ||
        group.state !== "PASS" || !Array.isArray(group.assertions) ||
        !sameIds(group.assertions.map(a => a.id), required)) throw Error("Missing, duplicate or incorrect evidence: " + key);
    for (const a of group.assertions) {
      if (a.state !== "PASS" || (group.layer !== "compiler" && a.message !== key + "/" + a.id + ": Matched"))
        throw Error("Unsuccessful or misattributed assertion: " + key + "/" + a.id);
    }
    observedLayers.add(group.layer);
  }
  return observedLayers;
}

function sameCounts(actual, counts) {
  return actual && Object.keys(actual).length === Object.keys(counts).length &&
    Object.entries(counts).every(([key, count]) => actual[key] === count);
}

export function verifyLanguageReport(report, started, expectedId) {
  const timestamp = Date.parse(report?.run?.started), earliest = Date.parse(started);
  if (!Number.isFinite(earliest) || !Number.isFinite(timestamp) || timestamp < earliest || timestamp > Date.now() ||
      !/^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(report?.run?.id) ||
      (expectedId !== undefined && report.run.id !== expectedId) || report.run.mode !== "combined" || report.run.state !== "PASS" ||
      !Array.isArray(report.snapshotErrors) || report.snapshotErrors.length !== 0)
    throw Error("Missing, stale or unsuccessful combined coverage run");
  const producers = ["managed", "lexical", "languageServices", "lsp", "editor"];
  if (Object.keys(report.run.layers ?? {}).length !== producers.length) throw Error("Unexpected producer inventory");
  for (const layer of producers) {
    const producer = report.run.layers?.[layer];
    if (producer?.state !== "PASS" || producer.layer !== layer || !/^[\da-f]{64}$/.test(producer.inputHash))
      throw Error("Missing current producer evidence for " + layer);
  }
  const counts = emptyCounts(), remaining = expectedEvidence();
  const layerCounts = Object.fromEntries(layers.map(layer => [layer, { ...emptyCounts(), PREREQUISITE: 0 }]));
  if (Object.keys(report.features ?? {}).length !== registry.length) throw Error("Incomplete coverage feature inventory");
  for (const f of registry) {
    const row = report.features[f.id];
    if (!row || Object.keys(row).length !== capabilities.size) throw Error("Incomplete coverage row for " + f.id);
    for (const op of capabilities) {
      const cell = row[op], expected = Object.hasOwn(f.notApplicable ?? {}, op) ? "NOT_APPLICABLE" : "PASS";
      if (cell?.state !== expected || cell.requirement !== (expected === "PASS" ? "Required" : "NOT_APPLICABLE"))
        throw Error("Invalid coverage state for " + f.id + "/" + op);
      const observed = verifyCellEvidence(f.id, op, cell, remaining);
      if (Object.keys(cell.layers ?? {}).length !== layers.length) throw Error("Incorrect layer inventory: " + f.id + "/" + op);
      for (const layer of layers) {
        const item = cell.layers?.[layer];
        const applicable = expected === "PASS" && (acceptsLayer(op, layer) || (layer === "compiler" && op !== "lexical"));
        const requirement = applicable ? (layer === "session" ? "Optional" : "Required") : "NOT_APPLICABLE";
        const prerequisite = applicable && layer === "compiler" && op !== "compiler";
        const expectedState = !applicable ? "NOT_APPLICABLE" : observed.has(layer) || prerequisite ? "PASS" : "MISSING";
        if (!item || item.requirement !== requirement || item.state !== expectedState ||
            (requirement === "Required" && expectedState !== "PASS") ||
            item.prerequisite !== (prerequisite ? "compiler" : undefined))
          throw Error("Invalid layer result for " + f.id + "/" + op + "/" + layer);
        layerCounts[layer][prerequisite ? "PREREQUISITE" : expectedState]++;
      }
      counts[cell.state]++;
    }
  }
  if (remaining.size) throw Error("Missing evidence for " + remaining.keys().next().value);
  if (!counts.PASS || !sameCounts(report.counts, counts))
    throw Error("Coverage counts differ from individual outcomes");
  if (Object.keys(report.layerCounts ?? {}).length !== layers.length ||
      layers.some(layer => !sameCounts(report.layerCounts[layer], layerCounts[layer])))
    throw Error("Layer counts differ from individual outcomes");
  return { id: report.run.id, counts };
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [file, started, expectedId] = process.argv.slice(2);
  console.log(JSON.stringify(verifyLanguageReport(JSON.parse(readFileSync(file, "utf8")), started, expectedId)));
}
