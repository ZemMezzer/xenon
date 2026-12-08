import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { basename, dirname, extname, join } from "node:path";
import { isDeepStrictEqual } from "node:util";
import { collectLayer, confirmInputs, digest, fingerprintInputs } from "./coverage-run.mjs";
import { fixtureSites, fixtureSource } from "./fixture-sites.mjs";

function appHost(root) {
  const result = spawnSync("dotnet", ["msbuild", "src/Xenon.Cli/Xenon.Cli.csproj", "-getProperty:TargetPath",
    "-p:Configuration=Release"], { cwd: root, encoding: "utf8", windowsHide: true });
  if (result.status !== 0) throw new Error("Could not locate the freshly built Xenon CLI");
  const dll = result.stdout.trim();
  return join(dirname(dll), basename(dll, extname(dll)) + (process.platform === "win32" ? ".exe" : ""));
}

function fingerprint({ root, extension }, executable) {
  const paths = ["package.json", "package-lock.json", "esbuild.mjs", "src", "test/feature-coverage",
    "node_modules/vscode-languageclient", "node_modules/vscode-languageserver-protocol",
    "node_modules/vscode-languageserver-types", "node_modules/vscode-jsonrpc", "node_modules/@vscode/test-electron"];
  return fingerprintInputs([...paths.map(path => [path, join(extension, path)]),
    ["server", dirname(executable)], ["fixtures", join(root, "tests/Xenon.LanguageServer.Tests/Fixtures")],
    ["engineering", join(root, "engineering/editor-coverage.mjs")]], { adapter: "editor", platform: process.platform,
    node: process.version, version: process.env.XENON_TEST_VSCODE_VERSION ?? "1.135.0" });
}

export function confirmEditorInputs(result, args) {
  confirmInputs(result, () => fingerprint(args, appHost(args.root)));
}

export function acceptEditor(envelope, current, plans) {
  if (envelope?.layer !== "editor" || envelope.runId !== current.id || envelope.inputHash !== current.inputHash ||
      !Array.isArray(envelope.records) || envelope.records.length !== plans.length)
    throw new Error("Editor execution identity or result count differs");
  const results = {};
  for (const [i, { observation, ...identity }] of envelope.records.entries()) {
    if (!isDeepStrictEqual(identity, plans[i]) || observation === undefined)
      throw new Error("Editor document, method or query identity differs");
    (results[identity.fixture] ??= {})[identity.query] = observation;
  }
  return results;
}

export function collectEditorCoverage(args) {
  const { root, extension, contracts, execution, cases, temp } = args;
  const requested = contracts.filter(contract => contract.layer === "editor");
  const workspace = join(temp, "editor-workspace");
  const journal = join(temp, "editor-run.json");
  const output = join(temp, "editor-output.json");
  let executable;
  const plans = [];
  return collectLayer("editor", execution, () => fingerprint(args, executable ??= appHost(root)), current => {
    if (!requested.length || !existsSync(executable)) throw new Error("No registered editor checks or built server");
    mkdirSync(join(workspace, ".vscode"), { recursive: true });
    writeFileSync(join(workspace, ".vscode/settings.json"), JSON.stringify({ "xenon.executablePath": executable }));
    for (const { fixture, query } of requested) {
      if (plans.some(plan => plan.fixture === fixture && plan.query === query)) continue;
      const record = cases[fixture];
      const entry = fixtureSites(record.fixture).get(query);
      if (record.fixture.entry !== entry.file || entry.step !== 0 ||
          Object.keys(record.fixture.files).length !== 1 || record.fixture.steps[0].text != null ||
          record.fixture.libraries || !["textDocument/documentSymbol", "textDocument/completion", "inlayHints"].includes(entry.query.method))
        throw new Error("Unsupported editor fixture or request: " + fixture + "#" + query);
      const source = fixtureSource(record.fixture.files[entry.file], entry.file);
      const file = join(workspace, fixture, entry.file);
      mkdirSync(dirname(file), { recursive: true });
      writeFileSync(file, source);
      const plan = { fixture, query, method: entry.query.method, file: entry.file, sourceHash: digest(source),
        fixtureHash: record.hash };
      if (entry.query.method === "inlayHints") {
        plan.method = "textDocument/inlayHint";
        plan.start = entry.site(entry.query.at).offset;
        plan.end = Math.min(source.length, plan.start + 1);
      }
      if (entry.query.method === "textDocument/completion") plan.start = entry.site(entry.query.at).offset;
      plans.push(plan);
    }
    writeFileSync(journal, JSON.stringify({ ...current, plans, workspace, output }));
    const run = spawnSync(process.execPath, [join(extension, "test/feature-coverage/run.cjs"), journal], {
      cwd: extension, stdio: "inherit", windowsHide: true, timeout: 150000 });
    return run.status === 0;
  }, current => acceptEditor(JSON.parse(readFileSync(output, "utf8")), current, plans));
}
