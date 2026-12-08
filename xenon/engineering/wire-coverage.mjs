import { spawnSync } from "node:child_process";
import { mkdirSync, readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { acceptFixtureResults, collectLayer, inputFingerprint } from "./coverage-run.mjs";

const filter = "FullyQualifiedName~StdioFixtureTests";
const methods = new Set(["textDocument/documentSymbol", "workspace/symbol", "textDocument/definition", "textDocument/implementation",
  "textDocument/inlayHint", "textDocument/completion", "textDocument/hover", "textDocument/typeDefinition",
  "textDocument/references", "textDocument/rename", "textDocument/prepareRename", "textDocument/signatureHelp",
  "textDocument/semanticTokens/full", "textDocument/publishDiagnostics"]);
export function wireMethod(query) {
  const method = { inlayHints: "textDocument/inlayHint", diagnostics: "textDocument/publishDiagnostics" }[query.method] ?? query.method;
  if (query.wireMethod !== undefined && query.wireMethod !== method) throw new Error("Invalid stdio method binding: " + query.id);
  return methods.has(method) ? method : undefined;
}
const supported = query => methods.has(query.method);

export function wireFingerprint(root, extension, sdkVersion) {
  return inputFingerprint(root, extension, "lsp", sdkVersion, filter);
}

export function acceptWire(envelopes, cases, current) {
  const selected = Object.fromEntries(Object.entries(cases).filter(([, scenario]) =>
    scenario.fixture.steps.some(step => step.queries.some(query => methods.has(wireMethod(query))))));
  return acceptFixtureResults(envelopes, selected, current, "lsp", supported, wireMethod).results;
}

export function collectWireCoverage({ root, extension, execution, cases, temp, sdkVersion }) {
  const output = join(temp, "wire");
  return collectLayer("lsp", execution, () => wireFingerprint(root, extension, sdkVersion), current => {
    mkdirSync(output);
    const child = spawnSync("dotnet", ["test", "tests/Xenon.LanguageServer.Tests", "-c", "Release", "-m:1",
      "--filter", filter, "--nologo"], { cwd: root, stdio: "inherit", windowsHide: true,
      env: { ...process.env, XENON_FEATURE_RUN_ID: current.id, XENON_FEATURE_INPUT_HASH: current.inputHash,
        XENON_WIRE_RESULTS: output } });
    if (child.error) throw child.error;
    return child.status === 0;
  }, current => {
    const envelopes = Object.fromEntries(readdirSync(output).map(file => {
      if (!file.endsWith(".json")) throw new Error("Unexpected stdio result file: " + file);
      return [file.slice(0, -5), JSON.parse(readFileSync(join(output, file), "utf8"))];
    }));
    return acceptWire(envelopes, cases, current);
  });
}
