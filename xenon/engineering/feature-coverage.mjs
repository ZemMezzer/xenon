import { existsSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { basename, dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { spawnSync } from "node:child_process";
import { isDeepStrictEqual } from "node:util";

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

function hasEvidence(operation, value) {
  const text = v => typeof v === "string" && v.trim().length > 0;
  const any = (list, matches) => Array.isArray(list) && list.some(matches);
  switch (operation) {
    case "compiler": return text(value?.symbol) || any(value?.diagnostics, text) ||
      (Array.isArray(value?.diagnostics) && text(value.tokenKind) && text(value.spelling) && any(value.nodes, text));
    case "lexical": return text(value?.text) && text(value?.scope);
    case "tokens": return any(value, text);
    case "completion": return any(value?.items ?? value, item => text(item?.label));
    case "hover": return text(value?.contents?.value);
    case "signatureHelp": return any(value?.signatures, item => text(item?.label));
    case "definition": case "typeDefinition": case "implementation": case "references":
      return any(value, item => text(item?.uri) && text(item?.range));
    case "rename": return Object.values(value?.changes ?? {}).some(edits =>
      any(edits, item => text(item?.newText) && text(item?.range)));
    case "diagnostics": return any(value, item => text(item?.code) && text(item?.message) && text(item?.range));
    case "documentSymbols": case "workspaceSymbols": return any(value, item => text(item?.name));
    case "inlayHints": return any(value, item => text(item?.type) && Number.isInteger(item.position));
    default: throw new Error(`Unreviewed coverage operation: ${operation}`);
  }
}

function compilerSite(scenario, queryId) {
  const files = { ...scenario?.fixture.files };
  for (const [index, step] of (scenario?.fixture.steps ?? []).entries()) {
    if (step.text !== undefined) files[step.file] = step.text;
    const query = step.queries.find(q => q.id === queryId);
    if (!query) continue;
    if (query.method !== "compiler") return;
    let removed = 0;
    for (const match of files[step.file].matchAll(/\/\*@([\w.-]+)\*\//g)) {
      if (match[1] === query.at) return [index, step.file, match.index - removed];
      removed += match[0].length;
    }
  }
}

function containsOutlineItem(items, selected) {
  return Array.isArray(items) && items.some(item => item.name === selected || item.detail === selected ||
    containsOutlineItem(item.children, selected));
}

export function evaluate(features, cases, results, lexical) {
  if (!features.length) throw new Error("Empty feature registry");
  const rows = new Map();
  const anchors = new Map();
  const owners = new Map();
  for (const feature of features) {
    if (!/^[a-z][a-z0-9-]*$/.test(feature.id) || !feature.name?.trim() || rows.has(feature.id))
      throw new Error(`Invalid or duplicate feature: ${feature.id}`);
    const cells = Object.fromEntries(operations.map(op => [op, { requirement: "Required", state: "Missing coverage", evidence: [] }]));
    for (const [op, reason] of Object.entries(feature.notApplicable ?? {})) {
      if (!operations.includes(op) || op === "compiler" || typeof reason !== "string" || reason.trim().length < 12)
        throw new Error(`Invalid not-applicable exception: ${feature.id}/${op}`);
      cells[op] = { requirement: "Not applicable", state: "Not applicable", reason, evidence: [] };
    }
    rows.set(feature.id, cells);
    if (!Array.isArray(feature.anchors) || !feature.anchors.length) throw new Error(`Missing compiler anchor for ${feature.id}`);
    const states = new Map();
    for (const anchor of feature.anchors) {
      const key = anchor.fixture + "#" + anchor.query;
      const scenario = cases[anchor.fixture];
      const site = compilerSite(scenario, anchor.query);
      if (!site || !anchor.node || !(anchor.editorKind || anchor.tokenKind))
        throw new Error(`Invalid compiler anchor: ${feature.id}/${key}`);
      const baseline = scenario.expected[anchor.query];
      const [step, file, offset] = site;
      if (baseline && (!Number.isInteger(baseline.tokenStart) || !baseline.spelling ||
        offset < baseline.tokenStart || offset >= baseline.tokenStart + baseline.spelling.length))
        throw new Error(`Compiler token does not contain marker: ${feature.id}/${key}`);
      const fingerprint = JSON.stringify([anchor.fixture, step, file, baseline?.tokenStart ?? offset]);
      if (owners.has(fingerprint)) throw new Error(`Duplicate feature anchor: ${feature.id} and ${owners.get(fingerprint)}`);
      owners.set(fingerprint, feature.id);
      const matches = value => value?.nodes?.includes(anchor.node) &&
        ["editorKind", "tokenKind", "spelling"].every(k => anchor[k] === undefined || value[k] === anchor[k]);
      if (baseline && !matches(baseline)) throw new Error(`Snapshot contradicts feature anchor: ${feature.id}/${key}`);
      const observation = results[anchor.fixture]?.[anchor.query];
      const status = observation === undefined || baseline === undefined ? "Missing coverage" :
        matches(observation) && isDeepStrictEqual(observation, baseline) ? "Passing" : "Failing";
      states.set(anchor.fixture, [...(states.get(anchor.fixture) ?? []), status]);
    }
    anchors.set(feature.id, states);
  }
  for (const [name, { fixture, expected }] of Object.entries(cases)) {
    const identifiers = new Set();
    const snapshotIds = new Set();
    for (const step of fixture.steps) {
      const checks = [...step.queries, ...(step.lexical ?? []).map(q => ({ ...q, method: "textmate" }))];
      for (const check of checks) {
        const key = name + "#" + check.id;
        if (!check.id || identifiers.has(check.id)) throw new Error(`Empty or duplicate query: ${key}`);
        identifiers.add(check.id);
        const isLexical = check.method === "textmate";
        if (!isLexical) snapshotIds.add(check.id);
        if (!check.features) continue;
        if (!Array.isArray(check.features) || !check.features.length || new Set(check.features).size !== check.features.length)
          throw new Error(`Invalid feature links: ${key}`);
        const operation = methods[check.method];
        if (!operation) throw new Error(`Unknown coverage method: ${key}/${check.method}`);
        const wanted = isLexical ? { text: check.text, scope: check.scope } : expected[check.id];
        if (isLexical && (!check.at || !check.text?.trim() || !check.scope?.trim() || check.scope === "source.xenon"))
          throw new Error(`Incomplete lexical assertion: ${key}`);
        if (operation === "inlayHints" && !check.at)
          throw new Error(`Inlay hint needs the inferred binding's position: ${key}`);
        const actual = isLexical ? lexical[key] : results[name]?.[check.id];
        let state = "Missing coverage";
        if (wanted !== undefined && actual !== undefined) {
          const matches = isLexical ? actual.text === wanted.text && actual.scopes?.includes(wanted.scope)
            : isDeepStrictEqual(actual, wanted);
          if (!matches) state = "Failing";
          else if (hasEvidence(operation, wanted) || (operation === "rename" && check.errorCode === -32602 &&
            wanted?.error === check.errorCode && wanted?.message?.trim())) state = "Passing";
        }
        for (const id of check.features) {
          const cell = rows.get(id)?.[operation];
          if (!cell) throw new Error(`Unknown feature: ${id} in ${key}`);
          if (cell.requirement === "Not applicable") throw new Error(`Evidence contradicts exception: ${id}/${operation}`);
          const checks = anchors.get(id).get(name);
          if (!checks) throw new Error(`No compiler anchor links ${id} to ${name}`);
          let featureState = state;
          if (operation === "documentSymbols") {
            const selected = check.outlineItems?.[id];
            if (!selected?.trim()) throw new Error(`No document symbol selected for ${id} in ${key}`);
            if (state === "Passing" && !containsOutlineItem(wanted, selected)) featureState = "Missing coverage";
          }
          const statuses = [...checks, featureState];
          cell.evidence.push({ check: key, state: statuses.includes("Failing") ? "Failing" :
            statuses.includes("Missing coverage") ? "Missing coverage" : "Passing" });
        }
      }
    }
    for (const id of Object.keys(expected)) if (!snapshotIds.has(id)) throw new Error(`Stale snapshot: ${name}#${id}`);
  }
  for (const cells of rows.values()) {
    for (const cell of Object.values(cells)) {
      if (cell.requirement !== "Required" || !cell.evidence.length) continue;
      cell.state = cell.evidence.some(e => e.state === "Failing") ? "Failing" :
        cell.evidence.every(e => e.state === "Passing") ? "Passing" : "Missing coverage";
    }
  }
  return Object.fromEntries(rows);
}

function run(command, args, env) {
  const child = spawnSync(command, args, { stdio: "inherit", env, windowsHide: true });
  if (child.error) throw child.error;
  return child.status === 0;
}

function main() {
  const [extensionArg, outputFile] = process.argv.slice(2);
  if (!extensionArg) throw new Error("Usage: node feature-coverage.mjs <extension checkout> [report.json]");
  const extension = resolve(extensionArg);
  const features = read(join(here, "language-feature-registry.json")).features;
  checkInventory(read(join(here, "language-entities.json")).featureFamilies, features);
  const temp = mkdtempSync(join(tmpdir(), "xenon-feature-"));
  try {
    const cases = {};
    for (const file of readdirSync(fixtures).filter(f => f.endsWith(".fixture.json"))) {
      const name = basename(file, ".fixture.json");
      const expected = join(fixtures, name + ".snapshot.json");
      cases[name] = { fixture: read(join(fixtures, file)), expected: existsSync(expected) ? read(expected) : {} };
    }
    const env = { ...process.env, XENON_FEATURE_RESULTS: temp };
    const managedOk = run("dotnet", ["test", testProject, "-c", "Release", "-m:1", "--filter",
      "FullyQualifiedName~LanguageFixtureTests", "--nologo"], env);
    const scopeFile = join(temp, "scope-results.json");
    const lexicalOk = run(process.execPath, [join(extension, "scripts/check-feature-scopes.mjs"), fixtures, scopeFile], env);
    const results = Object.fromEntries(Object.keys(cases).filter(name => existsSync(join(temp, name + ".json")))
      .map(name => [name, read(join(temp, name + ".json"))]));
    const report = evaluate(features, cases,
      results, existsSync(scopeFile) ? read(scopeFile) : {});
    const marks = { "Passing": "PASS", "Failing": "FAIL", "Missing coverage": "MISSING", "Not applicable": "N/A" };
    console.log(["Feature", ...operations].join("\t"));
    for (const [id, cells] of Object.entries(report))
      console.log([id, ...operations.map(op => marks[cells[op].state])].join("\t"));
    if (outputFile) writeFileSync(outputFile, JSON.stringify(report, null, 2) + "\n");
    return managedOk && lexicalOk && Object.values(report).every(cells =>
      Object.values(cells).every(cell => cell.state === "Passing" || cell.state === "Not applicable"));
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url))
  process.exitCode = main() ? 0 : 1;
