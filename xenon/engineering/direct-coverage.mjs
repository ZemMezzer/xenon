import { spawnSync } from "node:child_process";
import { mkdirSync, readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { acceptFixtureResults, collectLayer, inputFingerprint } from "./coverage-run.mjs";

const filter = "FullyQualifiedName~DirectFixtureTests";
const methods = new Map(Object.entries({
  "textDocument/hover": "GetHoverAsync",
  "textDocument/definition": "GetDefinitionAsync",
  "textDocument/typeDefinition": "GetDefinitionAsync(typeDefinition:true)",
  "textDocument/implementation": "GetImplementationsAsync",
  "textDocument/references": "GetReferencesAsync",
  "textDocument/rename": "GetRenameLocationsAsync",
  "textDocument/signatureHelp": "GetSignatureHelpAsync",
  "textDocument/completion": "GetCompletionsAsync",
  "textDocument/documentSymbol": "GetDocumentSymbolsAsync",
  "workspace/symbol": "GetWorkspaceSymbolsAsync",
  diagnostics: "GetDiagnosticsAsync",
  "textDocument/semanticTokens/full": "GetSemanticClassificationsAsync",
  inlayHints: "GetInlayHintsAsync",
  "textDocument/inlayHint": "GetInlayHintsAsync",
}));

export function directMethod(query) {
  if (query.direct === undefined || query.direct === false) return undefined;
  const method = methods.get(query.method);
  if (query.direct !== true || !method) throw new Error("Invalid typed service method for " + query.id);
  return method;
}

export const directFingerprint = (root, extension, sdkVersion) =>
  inputFingerprint(root, extension, "languageServices", sdkVersion, filter);

export function acceptDirect(envelopes, cases, run) {
  const selected = Object.fromEntries(Object.entries(cases).filter(([, { fixture }]) =>
    fixture.steps.some(step => step.queries.some(query => directMethod(query) !== undefined))));
  return acceptFixtureResults(envelopes, selected, run, "languageServices", entry => entry.method !== undefined, directMethod).results;
}

export function collectDirectCoverage({ root, extension, execution, cases, temp, sdkVersion }) {
  const output = join(temp, "direct");
  return collectLayer("languageServices", execution, () => directFingerprint(root, extension, sdkVersion), current => {
    mkdirSync(output);
    const child = spawnSync("dotnet", ["test", "tests/Xenon.LanguageServer.Tests", "-c", "Release", "-m:1",
      "--filter", filter, "--nologo"], { cwd: root, stdio: "inherit", windowsHide: true, env: { ...process.env,
        XENON_FEATURE_RUN_ID: current.id, XENON_FEATURE_INPUT_HASH: current.inputHash, XENON_DIRECT_RESULTS: output } });
    if (child.error) throw child.error;
    return child.status === 0;
  }, current => {
    const envelopes = Object.fromEntries(readdirSync(output).map(file => {
      if (!file.endsWith(".json")) throw new Error("Unexpected typed service output: " + file);
      return [file.slice(0, -5), JSON.parse(readFileSync(join(output, file), "utf8"))];
    }));
    return acceptDirect(envelopes, cases, current);
  });
}
