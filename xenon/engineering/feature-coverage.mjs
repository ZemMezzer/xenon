import { existsSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { basename, dirname, isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { spawnSync } from "node:child_process";
import { checkContract } from "./semantic-contracts.mjs";
import { fixtureSites } from "./fixture-sites.mjs";
import { inventoryErrors, readSnapshot, updateSnapshot, verifySnapshots } from "./fixture-snapshots.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const testProject = resolve(here, "../tests/Xenon.LanguageServer.Tests");
const fixtures = join(testProject, "Fixtures");
const methods = {
  compiler: "compiler", textmate: "lexical", "textDocument/semanticTokens/full": "tokens",
  "textDocument/completion": "completion", "textDocument/hover": "hover",
  "textDocument/definition": "definition", "textDocument/typeDefinition": "typeDefinition",
  "textDocument/implementation": "implementation", "textDocument/references": "references",
  "textDocument/rename": "rename", "textDocument/signatureHelp": "signatureHelp",
  diagnostics: "diagnostics", "textDocument/documentSymbol": "documentSymbols",
  "workspace/symbol": "workspaceSymbols", inlayHints: "inlayHints",
};
const operations = Object.values(methods);
const read = file => JSON.parse(readFileSync(file, "utf8").replace(/^\uFEFF/, ""));

export function checkInventory(families, features) {
  const required = Object.values(families).flat();
  const registered = new Set(features.map(feature => feature.id));
  const missing = required.filter(id => !registered.has(id));
  const extra = [...registered].filter(id => !required.includes(id));
  if (!required.length || new Set(required).size !== required.length || missing.length || extra.length)
    throw new Error(`Feature inventory mismatch (missing: ${missing.join(", ")}; unlisted: ${extra.join(", ")})`);
}

const layerFor = operation => ({
  compiler: "compiler", lexical: "lexical", inlayHints: "languageServices"
})[operation] ?? "lsp";

function requiredCell() {
  return { requirement: "Required", state: "Missing coverage", evidence: [] };
}

function combinedState(evidence) {
  if (evidence.some(item => item.state === "Failing")) return "Failing";
  if (evidence.some(item => item.state === "Missing coverage") || !evidence.length) return "Missing coverage";
  return "Passing";
}

function compilerAnchor(feature, anchor, sites, results, owners) {
  const { fixture, query } = anchor;
  const key = fixture + "#" + query;
  const entry = sites.get(fixture)?.get(query);
  if (entry?.query.method !== "compiler" || !anchor.node || !(anchor.editorKind || anchor.tokenKind))
    throw new Error(`Invalid compiler anchor: ${feature}/${key}`);
  const matches = value => value?.nodes?.includes(anchor.node) &&
    ["editorKind", "tokenKind", "spelling", "symbol"].every(k => anchor[k] === undefined || value[k] === anchor[k]);
  const observation = results[fixture]?.[query];
  const location = observation === undefined ? entry.site(entry.query.at) : entry.tokenSite(observation);
  const identity = JSON.stringify([fixture, entry.step, location.uri, location.offset]);
  if (owners.has(identity)) throw new Error(`Duplicate feature anchor: ${feature} and ${owners.get(identity)}`);
  owners.set(identity, feature);
  let state = "Missing coverage";
  let observedSite;
  if (observation !== undefined) {
    state = "Failing";
    if (matches(observation)) {
      observedSite = location;
      state = "Passing";
    }
  }
  return { fixture, entry, anchor: observedSite && { ...observation, ...observedSite }, evidence: { check: key, state } };
}

export function evaluate(features, cases, results, lexical, contracts = []) {
  if (!features.length) throw new Error("Empty feature registry");
  const rows = new Map();
  const anchors = new Map();
  const owners = new Map();
  const sites = new Map(Object.entries(cases).map(([name, scenario]) => [name, fixtureSites(scenario.fixture)]));
  for (const feature of features) {
    if (!/^[a-z][a-z0-9-]*$/.test(feature.id) || !feature.name?.trim() || rows.has(feature.id))
      throw new Error(`Invalid or duplicate feature: ${feature.id}`);
    const cells = Object.fromEntries(operations.map(op => [op, requiredCell()]));
    for (const [op, reason] of Object.entries(feature.notApplicable ?? {})) {
      if (!operations.includes(op) || op === "compiler" || typeof reason !== "string" || reason.trim().length < 12)
        throw new Error(`Invalid not-applicable exception: ${feature.id}/${op}`);
      cells[op] = { requirement: "Not applicable", state: "Not applicable", reason, evidence: [] };
    }
    rows.set(feature.id, cells);
    if (!Array.isArray(feature.anchors) || !feature.anchors.length) throw new Error(`Missing compiler anchor for ${feature.id}`);
    const checked = feature.anchors.map(anchor => compilerAnchor(feature.id, anchor, sites, results, owners));
    cells.compiler.evidence.push(...checked.map(c => c.evidence));
    anchors.set(feature.id, checked);
  }

  // Legacy feature tags describe scenarios. Only independently owned contracts can grant coverage.
  for (const [name, entries] of sites) {
    for (const { query } of entries.values()) {
      if (query.features === undefined) continue;
      const key = name + "#" + query.id;
      if (!Array.isArray(query.features) || !query.features.length || new Set(query.features).size !== query.features.length)
        throw new Error(`Invalid feature links: ${key}`);
      const operation = methods[query.method];
      if (!operation) throw new Error(`Unknown coverage method: ${key}/${query.method}`);
      if (operation === "inlayHints" && !query.at) throw new Error(`Inlay hint needs the inferred binding's position: ${key}`);
      if (operation === "lexical" && (!query.at || !query.text?.trim() || !query.scope?.trim() || query.scope === "source.xenon"))
        throw new Error(`Incomplete lexical assertion: ${key}`);
      for (const id of query.features) {
        if (!rows.has(id)) throw new Error(`Unknown feature: ${id} in ${key}`);
        if (rows.get(id)[operation].requirement === "Not applicable") throw new Error(`Evidence contradicts exception: ${id}/${operation}`);
      }
    }
  }

  const identities = new Set();
  for (const contract of contracts) {
    const { feature, capability, fixture, query } = contract;
    const entry = sites.get(fixture)?.get(query);
    const cell = rows.get(feature)?.[capability];
    if (!entry || !cell || cell.requirement !== "Required" || methods[entry.query.method] !== capability)
      throw new Error(`Invalid contract binding: ${feature}/${capability} at ${fixture}#${query}`);
    const layer = layerFor(capability);
    const identity = JSON.stringify([feature, capability, layer, fixture, query]);
    if (identities.has(identity)) throw new Error(`Duplicate contract: ${identity}`);
    identities.add(identity);
    const evidence = anchors.get(feature).filter(a => a.fixture === fixture);
    if (!evidence.length) throw new Error(`Missing feature anchor: ${identity}`);
    const actual = capability === "lexical" ? lexical[fixture + "#" + query] : results[fixture]?.[query];
    const execution = checkContract(contract, { feature, capability, layer, fixture, query, actual,
      queryAt: entry.query.at, projected: entry.query.label !== undefined, site: entry.site,
      anchors: evidence.filter(e => e.anchor && entry.sharesSource(e.entry)).map(e => e.anchor) });
    const state = { PASS: "Passing", FAIL: "Failing", NOT_RUN: "Missing coverage" }[execution.state];
    if (!state) throw new Error(`Unknown assertion outcome: ${execution.state}`);
    cell.evidence.push({ check: fixture + "#" + query, layer, assertions: execution.assertions,
      state: combinedState([...evidence.map(e => e.evidence), { state }]) });
  }
  for (const cells of rows.values()) {
    for (const cell of Object.values(cells)) if (cell.requirement === "Required") cell.state = combinedState(cell.evidence);
  }
  return Object.fromEntries(rows);
}

function run(command, args, env) {
  const child = spawnSync(command, args, { cwd: resolve(here, ".."), stdio: "inherit", env, windowsHide: true });
  if (child.error) throw child.error;
  return child.status === 0;
}

const usage = "Usage: node feature-coverage.mjs [--snapshots | --contracts | --coverage | --update-snapshot <fixture>] <extension-checkout> [report.json]";

export function parseMode(args) {
  const inputs = [...args];
  const mode = inputs[0]?.startsWith("--") ? inputs.shift() : "combined";
  if (!["combined", "--snapshots", "--contracts", "--coverage", "--update-snapshot"].includes(mode)) throw new Error(usage);
  const fixture = mode === "--update-snapshot" ? inputs.shift() : undefined;
  if (mode === "--update-snapshot" && !/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(fixture ?? "")) throw new Error(usage);
  const [extension, outputFile] = inputs;
  if (!extension || inputs.some(input => input.startsWith("--")) || inputs.length > 2 ||
      (outputFile && !["combined", "--coverage"].includes(mode))) throw new Error(usage);
  return { mode, fixture, extension: resolve(extension), outputFile };
}

function main() {
  const args = process.argv.slice(2);
  if (args.length === 1 && args[0] === "--help") {
    console.log(usage);
    return true;
  }
  const { mode, fixture, extension, outputFile } = parseMode(args);
  const names = readdirSync(fixtures).filter(file => file.endsWith(".fixture.json"))
    .map(file => basename(file, ".fixture.json")).sort();
  if (!names.length) throw new Error("No language fixtures found");
  if (fixture && !names.includes(fixture)) throw new Error(`Unknown fixture: ${fixture}`);
  if (fixture && process.env.CI === "true") throw new Error("Snapshot approval is a local review operation");
  // A report destination must not overwrite the source files used as evidence.
  if (outputFile && [here, fixtures].some(dir => {
    const path = relative(dir, resolve(outputFile));
    return !isAbsolute(path) && path !== ".." && !path.startsWith(".." + sep);
  })) throw new Error("Choose a report destination outside the registry and fixture source directories");
  const compare = mode === "--snapshots" || mode === "combined";
  const snapshotInventory = compare || fixture ? inventoryErrors(fixtures, names, "SNAPSHOT", fixture) : [];
  if (fixture && snapshotInventory.length) throw new Error(snapshotInventory.join("\n"));
  const baseline = Object.fromEntries((compare ? names : fixture ? [fixture] : [])
    .map(name => [name, readSnapshot(join(fixtures, name + ".snapshot.json"))]));
  const temp = mkdtempSync(join(tmpdir(), "xenon-feature-"));
  try {
    const env = { ...process.env, XENON_FEATURE_RESULTS: temp, XENON_FEATURE_COLLECT_ONLY: "1" };
    const managedOk = run("dotnet", ["test", testProject, "-c", "Release", "-m:1", "--filter",
      "FullyQualifiedName~LanguageFixtureTests", "--nologo"], env);
    const collectionErrors = inventoryErrors(temp, names, "COLLECTION");
    for (const message of collectionErrors) console.error(message);
    const cases = Object.fromEntries(names.map(name => [name, { fixture: read(join(fixtures, name + ".fixture.json")), expected: {} }]));
    const observations = Object.fromEntries(names.map(name => [name, readSnapshot(join(temp, name + ".json"))]));
    const results = {};
    let complete = managedOk && collectionErrors.length === 0;
    for (const name of names) {
      const observation = observations[name];
      if (observation !== undefined) results[name] = JSON.parse(observation);
      const expectedIDs = cases[name].fixture.steps.flatMap(step => step.queries.map(query => query.id));
      if (!results[name] || expectedIDs.length === 0 || new Set(expectedIDs).size !== expectedIDs.length ||
          expectedIDs.length !== Object.keys(results[name]).length ||
          expectedIDs.some(id => !Object.hasOwn(results[name], id))) {
        console.error(`COLLECTION NOT_RUN: missing or unexpected query observations for ${name}`);
        complete = false;
      }
    }
    const snapshotErrors = compare ? [...snapshotInventory, ...verifySnapshots(names, baseline, observations)] : [];
    for (const message of snapshotErrors) console.error(message);
    if (compare && !snapshotErrors.length && complete) console.log(`SNAPSHOTS PASS: ${names.length} fixtures`);
    if (mode === "--snapshots") return complete && snapshotErrors.length === 0;

    const features = read(join(here, "language-feature-registry.json")).features;
    checkInventory(read(join(here, "language-entities.json")).featureFamilies, features);
    const scopeFile = join(temp, "scope-results.json");
    const lexicalOk = run(process.execPath, [join(extension, "scripts/check-feature-scopes.mjs"), fixtures, scopeFile], env);
    const contracts = read(join(here, "language-service-contracts.json"));
    if (!Array.isArray(contracts) || !contracts.length) throw new Error("No reviewed semantic contracts");
    const report = evaluate(features, cases,
      results, existsSync(scopeFile) ? read(scopeFile) : {}, contracts);
    let contractsOk = complete && lexicalOk && existsSync(scopeFile);
    for (const [feature, cells] of Object.entries(report)) {
      for (const [operation, cell] of Object.entries(cells)) {
        for (const evidence of cell.evidence) {
          if (evidence.state === "Passing") continue;
          contractsOk = false;
          const detail = evidence.assertions?.filter(a => a.state !== "PASS").map(a => a.message).join("; ");
          console.error(`CONTRACT ${evidence.state}: ${feature}/${operation} ${evidence.check} ${detail ?? ""}`);
        }
      }
    }
    if (contractsOk) console.log(`CONTRACTS PASS: ${contracts.length} registered contracts and their compiler anchors`);
    if (mode === "--contracts") return contractsOk;
    if (fixture) {
      if (!contractsOk) return false;
      updateSnapshot(join(fixtures, fixture + ".snapshot.json"), observations[fixture], baseline[fixture]);
      console.log(`Updated ${fixture}.snapshot.json from this run; review the diff before committing.`);
      return true;
    }
    const marks = { "Passing": "PASS", "Failing": "FAIL", "Missing coverage": "MISSING", "Not applicable": "N/A" };
    console.log(["Feature", ...operations].join("\t"));
    for (const [id, cells] of Object.entries(report))
      console.log([id, ...operations.map(op => marks[cells[op].state])].join("\t"));
    if (outputFile) writeFileSync(outputFile, JSON.stringify(report, null, 2) + "\n");
    return contractsOk && snapshotErrors.length === 0 && Object.values(report).every(cells =>
      Object.values(cells).every(cell => cell.state === "Passing" || cell.state === "Not applicable"));
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url))
  process.exitCode = main() ? 0 : 1;
