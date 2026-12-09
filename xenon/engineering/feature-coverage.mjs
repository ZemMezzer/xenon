import { mkdtempSync, readFileSync, readdirSync, rmSync } from "node:fs";
import { randomUUID } from "node:crypto";
import { tmpdir } from "node:os";
import { basename, dirname, isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { spawnSync } from "node:child_process";
import { checkContract } from "./semantic-contracts.mjs";
import { fixtureSites } from "./fixture-sites.mjs";
import { acceptsLayer, applyLayers, expandLayerBindings, layerObservation, layers } from "./coverage-layers.mjs";
import { inventoryErrors, readSnapshot, updateSnapshot, verifySnapshots } from "./fixture-snapshots.mjs";
import { acceptLexical, acceptManaged, collectLayer, confirmInputs, digest, inputFingerprint, writeRunReport } from "./coverage-run.mjs";
import { collectWireCoverage, wireFingerprint } from "./wire-coverage.mjs";
import { collectDirectCoverage, directFingerprint, directMethod } from "./direct-coverage.mjs";
import { collectEditorCoverage, confirmEditorInputs } from "./editor-coverage.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const testProject = resolve(here, "../tests/Xenon.LanguageServer.Tests");
const fixtures = join(testProject, "Fixtures");
const methods = {
  compiler: "compiler", textmate: "lexical", "textDocument/semanticTokens/full": "tokens",
  "textDocument/completion": "completion", directCompletion: "completion", "textDocument/hover": "hover",
  "textDocument/definition": "definition", "textDocument/typeDefinition": "typeDefinition",
  "textDocument/implementation": "implementation", "textDocument/references": "references",
  "textDocument/rename": "rename", "textDocument/signatureHelp": "signatureHelp",
  diagnostics: "diagnostics", "textDocument/documentSymbol": "documentSymbols", directDocumentSymbols: "documentSymbols",
  "workspace/symbol": "workspaceSymbols", inlayHints: "inlayHints",
};
const operations = [...new Set(Object.values(methods))];
const read = file => JSON.parse(readFileSync(file, "utf8").replace(/^\uFEFF/, ""));

export function checkInventory(families, features) {
  const required = Object.values(families).flat();
  const registered = new Set(features.map(feature => feature.id));
  const missing = required.filter(id => !registered.has(id));
  const extra = [...registered].filter(id => !required.includes(id));
  if (!required.length || new Set(required).size !== required.length || missing.length || extra.length)
    throw new Error(`Feature inventory mismatch (missing: ${missing.join(", ")}; unlisted: ${extra.join(", ")})`);
}

// Changing a required cell to an exception also changes the reviewed applicability inventory.
export function checkApplicability(inventory, features) {
  const approved = new Map();
  for (const [reason, cells] of Object.entries(inventory)) {
    if (!Array.isArray(cells) || !cells.length) throw new Error("Invalid applicability inventory");
    for (const cell of cells) {
      if (approved.has(cell)) throw new Error(`Duplicate applicability decision: ${cell}`);
      approved.set(cell, reason);
    }
  }
  for (const feature of features) {
    for (const [capability, reason] of Object.entries(feature.notApplicable ?? {})) {
      const cell = feature.id + "/" + capability;
      if (approved.get(cell) !== reason) throw new Error(`Unreviewed applicability change for ${cell}`);
      approved.delete(cell);
    }
  }
  if (approved.size) throw new Error(`Unused applicability decisions: ${[...approved.keys()].join(", ")}`);
}

function requiredCell() {
  return { requirement: "Required", state: "MISSING", evidence: [] };
}

function requestIdentity(entry, capability) {
  const { query, file } = entry;
  if (capability === "workspaceSymbols") return [query.search ?? ""];
  if (["diagnostics", "documentSymbols", "tokens"].includes(capability)) return [file];
  const position = query.at ? entry.site(query.at).offset : 0;
  return capability === "rename" ? [file, position, query.newName] : [file, position];
}

function combinedState(evidence) {
  if (evidence.some(item => item.state === "FAIL")) return "FAIL";
  if (evidence.some(item => item.state === "MISSING") || !evidence.length) return "MISSING";
  if (evidence.some(item => item.state === "NOT_RUN")) return "NOT_RUN";
  return "PASS";
}

function compilerAnchor(feature, anchor, sites, results, owners) {
  const { fixture, query } = anchor;
  const key = fixture + "#" + query;
  const entry = sites.get(fixture)?.get(query);
  if (entry?.query.method !== "compiler" || !anchor.node || !(anchor.editorKind || anchor.tokenKind))
    throw new Error(`Invalid compiler anchor: ${feature}/${key}`);
  if (anchor.diagnosticFree !== undefined && anchor.diagnosticFree !== true)
    throw new Error(`Invalid diagnostic-free requirement: ${feature}/${key}`);
  if (anchor.completionSuppressed !== undefined &&
      (typeof anchor.completionSuppressed !== "boolean" || entry.query.completionContext !== true))
    throw new Error(`Invalid completion-context anchor: ${feature}/${key}`);
  if (anchor.facts !== undefined && (!entry.query.compilerFacts || !Array.isArray(anchor.facts) ||
      !anchor.facts.length || !anchor.facts.every(fact => typeof fact === "string" && fact.trim()) ||
      new Set(anchor.facts).size !== anchor.facts.length))
    throw new Error(`Invalid compiler facts: ${feature}/${key}`);
  const matches = value => value?.nodes?.includes(anchor.node) &&
    (anchor.completionSuppressed === undefined ||
      (value.completionContext?.isSuppressed === anchor.completionSuppressed &&
        value.completionContext.offset === entry.site(entry.query.at).offset)) &&
    (!anchor.diagnosticFree || Array.isArray(value.diagnostics) && value.diagnostics.length === 0) &&
    (anchor.facts ?? []).every(fact => value.facts?.includes(fact)) &&
    ["editorKind", "tokenKind", "spelling", "symbol"].every(k => anchor[k] === undefined || value[k] === anchor[k]);
  const observation = results[fixture]?.[query];
  let observedSite;
  let message;
  if (observation !== undefined) {
    try { observedSite = entry.tokenSite(observation); }
    catch (error) { message = error.message; }
  }
  const location = observedSite ?? entry.site(entry.query.at);
  const identity = JSON.stringify([fixture, location.uri, location.offset]);
  const previous = owners.get(identity) ?? [];
  const duplicate = previous.find(other => entry.sharesSource(other.entry));
  if (duplicate) throw new Error(`Duplicate feature anchor: ${feature} and ${duplicate.feature}`);
  previous.push({ feature, entry });
  owners.set(identity, previous);
  let state = "NOT_RUN";
  if (observation !== undefined) {
    state = observedSite && matches(observation) ? "PASS" : "FAIL";
  }
  return { fixture, entry, anchor: state === "PASS" ? { ...observation, ...observedSite } : undefined,
    evidence: { check: key, layer: "compiler", fixture, query, assertions: [{ id: query, state, message }], state } };
}

export function evaluate(features, cases, results, lexical, contracts = [], external = {}) {
  contracts = expandLayerBindings(contracts);
  if (!features.length) throw new Error("Empty feature registry");
  const rows = new Map();
  const anchors = new Map();
  const owners = new Map();
  const required = new Map();
  const sites = new Map(Object.entries(cases).map(([name, scenario]) => [name, fixtureSites(scenario.fixture)]));
  for (const feature of features) {
    if (!/^[a-z][a-z0-9-]*$/.test(feature.id) || !feature.name?.trim() || rows.has(feature.id))
      throw new Error(`Invalid or duplicate feature: ${feature.id}`);
    const cells = Object.fromEntries(operations.map(op => [op, requiredCell()]));
    for (const [op, reason] of Object.entries(feature.notApplicable ?? {})) {
      if (!operations.includes(op) || op === "compiler" || typeof reason !== "string" || reason.trim().length < 12)
        throw new Error(`Invalid not-applicable exception: ${feature.id}/${op}`);
      cells[op] = { requirement: "NOT_APPLICABLE", state: "NOT_APPLICABLE", reason, evidence: [] };
    }
    rows.set(feature.id, cells);
    for (const obligation of expandLayerBindings(feature.requiredAssertions ?? [], "required assertion")) {
      const { fixture, query, capability, layer, ids } = obligation;
      const identity = JSON.stringify([feature.id, capability, layer, fixture, query]);
      if (!operations.includes(capability) || cells[capability].requirement !== "Required" ||
          !acceptsLayer(capability, layer) || !fixture || !query ||
          !Array.isArray(ids) || !ids.length || ids.some(id => typeof id !== "string" || !id.trim()) ||
          new Set(ids).size !== ids.length || required.has(identity))
        throw new Error(`Invalid required assertion binding: ${identity}`);
      required.set(identity, { ...obligation, feature: feature.id });
    }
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
        if (rows.get(id)[operation].requirement === "NOT_APPLICABLE") throw new Error(`Evidence contradicts exception: ${id}/${operation}`);
      }
    }
  }

  const identities = new Set();
  const witnesses = new Map();
  for (const contract of contracts) {
    const { feature, capability, fixture, query, layer } = contract;
    const entry = sites.get(fixture)?.get(query);
    const cell = rows.get(feature)?.[capability];
    if (!entry || !cell || cell.requirement !== "Required" || methods[entry.query.method] !== capability || !acceptsLayer(capability, layer))
      throw new Error(`Invalid contract binding: ${feature}/${capability} at ${fixture}#${query}`);
    const identity = JSON.stringify([feature, capability, layer, fixture, query]);
    if (identities.has(identity)) throw new Error(`Duplicate contract: ${identity}`);
    identities.add(identity);
    const obligation = required.get(identity);
    if (!obligation || contract.assertions.some(a => !obligation.ids.includes(a.id)))
      throw new Error(`Unregistered assertion: ${identity}`);
    const evidence = anchors.get(feature).filter(a => a.fixture === fixture);
    if (!evidence.length) throw new Error(`Missing feature anchor: ${identity}`);
    const actual = layerObservation(layer, entry.query.method, fixture, query, results, lexical, external,
      directMethod(entry.query) !== undefined);
    const registerPredicate = predicate => {
      const key = JSON.stringify([feature, layer, capability, fixture, requestIdentity(entry, capability), predicate]);
      const prior = witnesses.get(key) ?? [];
      if (prior.some(other => entry.sharesSource(other))) throw new Error(`Duplicate assertion witness: ${identity}`);
      prior.push(entry);
      witnesses.set(key, prior);
    };
    const execution = checkContract(contract, { feature, capability, layer, fixture, query, actual,
      queryAt: entry.query.at, querySearch: entry.query.search, projected: entry.query.label !== undefined &&
        (layer === "session" || (layer === "languageServices" && !entry.query.direct)),
      site: entry.site, source: entry.source, registerPredicate,
      anchors: evidence.filter(e => e.anchor && entry.sharesSource(e.entry)).map(e => e.anchor) });
    const assertions = [...execution.assertions];
    for (const id of obligation.ids) {
      if (!assertions.some(a => a.id === id)) assertions.push({ id, state: "MISSING", message: "Required assertion has no definition" });
    }
    cell.evidence.push({ fixture, query, check: fixture + "#" + query, layer, assertions,
      state: combinedState([...evidence.map(e => e.evidence), ...assertions]) });
  }
  for (const [identity, obligation] of required) {
    if (identities.has(identity)) continue;
    const { feature, capability, fixture, query, layer, ids } = obligation;
    rows.get(feature)[capability].evidence.push({ fixture, query, check: fixture + "#" + query, layer, state: "MISSING",
      assertions: ids.map(id => ({ id, state: "MISSING", message: "Required contract has no definition" })) });
  }
  for (const cells of rows.values()) applyLayers(cells, combinedState);
  return Object.fromEntries(rows);
}

export function contractFailures(report) {
  const failures = [];
  for (const [feature, cells] of Object.entries(report)) {
    for (const [operation, cell] of Object.entries(cells)) {
      for (const evidence of cell.evidence) {
        if (evidence.state !== "PASS") failures.push({ feature, operation, evidence });
      }
    }
  }
  return failures;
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
  if (fixture && process.env.CI === "true") throw new Error("Snapshot approval is a local review operation");
  // A report destination must not overwrite the source files used as evidence.
  if (outputFile && [here, fixtures].some(dir => {
    const path = relative(dir, resolve(outputFile));
    return !isAbsolute(path) && path !== ".." && !path.startsWith(".." + sep);
  })) throw new Error("Choose a report destination outside the registry and fixture source directories");
  const execution = { id: randomUUID(), mode, started: new Date().toISOString(), state: "NOT_RUN", layers: {} };
  if (mode === "combined" && outputFile) console.log("Xenon combined coverage run " + execution.id);
  writeRunReport(outputFile, { run: execution, features: {} });
  const names = readdirSync(fixtures).filter(file => file.endsWith(".fixture.json"))
    .map(file => basename(file, ".fixture.json")).sort();
  if (!names.length) throw new Error("No language fixtures found");
  if (fixture && !names.includes(fixture)) throw new Error(`Unknown fixture: ${fixture}`);
  const compare = mode === "--snapshots" || mode === "combined";
  const snapshotInventory = compare || fixture ? inventoryErrors(fixtures, names, "SNAPSHOT", fixture) : [];
  if (fixture && snapshotInventory.length) throw new Error(snapshotInventory.join("\n"));
  const baseline = Object.fromEntries((compare ? names : fixture ? [fixture] : [])
    .map(name => [name, readSnapshot(join(fixtures, name + ".snapshot.json"))]));
  const temp = mkdtempSync(join(tmpdir(), "xenon-feature-"));
  try {
    const cases = Object.fromEntries(names.map(name => {
      const bytes = readFileSync(join(fixtures, name + ".fixture.json"));
      return [name, { fixture: JSON.parse(bytes.toString("utf8").replace(/^\uFEFF/, "")), hash: digest(bytes), expected: {} }];
    }));
    const root = resolve(here, "..");
    const filter = "FullyQualifiedName~LanguageFixtureTests";
    const sdkVersion = () => {
      const sdk = spawnSync("dotnet", ["--version"], { cwd: root, encoding: "utf8", windowsHide: true });
      if (sdk.status !== 0) throw new Error("Could not resolve the active .NET SDK");
      return sdk.stdout.trim();
    };
    const fingerprint = layer => inputFingerprint(root, extension, layer, layer === "managed" ? sdkVersion() : undefined, filter);
    const environment = current => ({ ...process.env, XENON_FEATURE_RESULTS: temp, XENON_FEATURE_COLLECT_ONLY: "1",
      XENON_FEATURE_RUN_ID: current.id, XENON_FEATURE_INPUT_HASH: current.inputHash });
    const managed = collectLayer("managed", execution, () => fingerprint("managed"),
      current => run("dotnet", ["test", testProject, "-c", "Release", "-m:1", "--filter", filter, "--nologo"], environment(current)),
      current => {
        const errors = inventoryErrors(temp, names, "COLLECTION");
        if (errors.length) throw new Error(errors.join("; "));
        return acceptManaged(Object.fromEntries(names.map(name => [name, read(join(temp, name + ".json"))])), cases, current);
      });
    execution.layers.managed = managed.execution;
    const checkSnapshots = () => {
      if (!managed.data) console.error(`MANAGED NOT_RUN: ${managed.execution.message}`);
      const errors = compare ? [...snapshotInventory, ...verifySnapshots(names, baseline, managed.data?.observations ?? {})] : [];
      for (const message of errors) console.error(message);
      if (compare && !errors.length && managed.data) console.log(`SNAPSHOTS PASS: ${names.length} fixtures`);
      return errors;
    };
    if (mode === "--snapshots") return checkSnapshots().length === 0 && Boolean(managed.data);

    const features = read(join(here, "language-feature-registry.json")).features;
    checkInventory(read(join(here, "language-entities.json")).featureFamilies, features);
    checkApplicability(read(join(here, "language-applicability.json")), features);
    const scopeFile = join(temp, "scope-results.json");
    const lexical = collectLayer("lexical", execution, () => fingerprint("lexical"),
      current => run(process.execPath, [join(extension, "scripts/check-feature-scopes.mjs"), fixtures, scopeFile], environment(current)),
      current => acceptLexical(read(scopeFile), cases, current, digest(readFileSync(join(extension, "syntaxes/xenon.tmLanguage.json")))));
    execution.layers.lexical = lexical.execution;
    const contracts = expandLayerBindings(read(join(here, "language-service-contracts.json")));
    if (!Array.isArray(contracts) || !contracts.length) throw new Error("No reviewed semantic contracts");
    const args = { root, extension, execution, cases, contracts, temp };
    const external = {};
    if (Object.values(cases).some(({ fixture }) => fixture.steps.some(step => step.queries.some(q => directMethod(q) !== undefined)))) {
      try { external.languageServices = collectDirectCoverage({ ...args, sdkVersion: sdkVersion() }); }
      catch (error) { external.languageServices = { execution: { layer: "languageServices", state: "NOT_RUN", message: error.message } }; }
    }
    if (contracts.some(c => c.layer === "lsp")) {
      try { external.lsp = collectWireCoverage({ ...args, sdkVersion: sdkVersion() }); }
      catch (error) { external.lsp = { execution: { layer: "lsp", state: "NOT_RUN", message: error.message } }; }
    }
    if (contracts.some(c => c.layer === "editor")) external.editor = collectEditorCoverage(args);
    if (external.editor) confirmEditorInputs(external.editor, args);
    if (external.lsp) confirmInputs(external.lsp, () => wireFingerprint(root, extension, sdkVersion()));
    if (external.languageServices) confirmInputs(external.languageServices, () => directFingerprint(root, extension, sdkVersion()));
    confirmInputs(lexical, () => fingerprint("lexical"));
    confirmInputs(managed, () => fingerprint("managed"));
    const snapshotErrors = checkSnapshots();
    if (!lexical.data) console.error(`LEXICAL NOT_RUN: ${lexical.execution.message}`);
    const observations = {};
    let contractsOk = Boolean(managed.data && lexical.data);
    for (const [layer, collected] of Object.entries(external)) {
      execution.layers[layer] = collected.execution;
      if (collected.data) observations[layer] = collected.data;
      else {
        contractsOk = false;
        console.error(`${layer} NOT_RUN: ${collected.execution.message}`);
      }
    }
    const report = evaluate(features, cases, managed.data?.results ?? {}, lexical.data ?? {}, contracts, observations);
    for (const { feature, operation, evidence } of contractFailures(report)) {
      contractsOk = false;
      const detail = evidence.assertions?.filter(a => a.state !== "PASS").map(a => a.message).join("; ");
      console.error(`CONTRACT ${evidence.state}: ${feature}/${operation}/${evidence.layer} ${evidence.check} ${detail ?? ""}`);
    }
    if (contractsOk) console.log(`CONTRACTS PASS: ${contracts.length} registered contracts and their compiler anchors`);
    if (mode === "--contracts") return contractsOk;
    if (fixture) {
      if (!contractsOk) return false;
      updateSnapshot(join(fixtures, fixture + ".snapshot.json"), managed.data.observations[fixture], baseline[fixture]);
      console.log(`Updated ${fixture}.snapshot.json from this run; review the diff before committing.`);
      return true;
    }
    console.log(["Feature", ...operations].join("\t"));
    for (const [id, cells] of Object.entries(report))
      console.log([id, ...operations.map(op => cells[op].state)].join("\t"));
    const counts = { PASS: 0, FAIL: 0, MISSING: 0, NOT_RUN: 0, NOT_APPLICABLE: 0 };
    const layerCounts = Object.fromEntries(layers.map(layer => [layer, { ...counts, PREREQUISITE: 0 }]));
    for (const cell of Object.values(report).flatMap(Object.values)) {
      if (!Object.hasOwn(counts, cell.state)) throw new Error(`Unknown coverage state ${cell.state}`);
      counts[cell.state]++;
      for (const layer of layers) {
        const result = cell.layers[layer];
        // A row refers back to its compiler check. Count that check only once.
        layerCounts[layer][result.prerequisite ? "PREREQUISITE" : result.state]++;
      }
    }
    console.log("Coverage totals", counts);
    console.table(layerCounts);
    const ok = contractsOk && !snapshotErrors.length && !counts.FAIL && !counts.MISSING && !counts.NOT_RUN;
    execution.state = ok ? "PASS" : "FAIL";
    writeRunReport(outputFile, { run: execution, counts, layerCounts, snapshotErrors, features: report });
    return ok;
  } catch (error) {
    execution.state = "FAIL";
    writeRunReport(outputFile, { run: execution, error: error.message, features: {} });
    throw error;
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url))
  process.exitCode = main() ? 0 : 1;
