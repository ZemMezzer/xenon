import { spawnSync } from "node:child_process";
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from "node:fs";
import { basename, dirname, extname, join } from "node:path";
import { isDeepStrictEqual } from "node:util";
import { collectLayer, confirmInputs, digest, fingerprintInputs } from "./coverage-run.mjs";
import { fixtureSites, fixtureSource } from "./fixture-sites.mjs";
import { wireMethod } from "./wire-coverage.mjs";

function appHost(root) {
  const result = spawnSync("dotnet", ["msbuild", "src/Xenon.Cli/Xenon.Cli.csproj", "-getProperty:TargetPath",
    "-p:Configuration=Release"], { cwd: root, encoding: "utf8", windowsHide: true });
  if (result.status !== 0) throw new Error("Could not locate the freshly built Xenon CLI");
  const dll = result.stdout.trim();
  return join(dirname(dll), basename(dll, extname(dll)) + (process.platform === "win32" ? ".exe" : ""));
}

export function editorFingerprint({ root, extension }, executable) {
  const paths = ["package.json", "package-lock.json", "esbuild.mjs", "src", "test/feature-coverage",
    "resources/xenon.code-snippets", "language-configuration.json", "syntaxes/xenon.tmLanguage.json",
    "node_modules/vscode-languageclient", "node_modules/vscode-languageserver-protocol",
    "node_modules/vscode-languageserver-types", "node_modules/vscode-jsonrpc", "node_modules/@vscode/test-electron"];
  return fingerprintInputs([...paths.map(path => [path, join(extension, path)]),
    ["server", dirname(executable)], ["fixtures", join(root, "tests/Xenon.LanguageServer.Tests/Fixtures")],
    ...["editor-coverage.mjs", "wire-coverage.mjs", "fixture-sites.mjs"].map(file => [file, join(root, "engineering", file)])], { adapter: "editor", platform: process.platform,
    node: process.version, version: process.env.XENON_TEST_VSCODE_VERSION ?? "1.135.0" });
}

export function confirmEditorInputs(result, args) {
  confirmInputs(result, () => editorFingerprint(args, appHost(args.root)));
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

export function editorScenario(name, record, requests) {
  if (!/^[\w.-]+$/.test(name) || name === "." || name === "..") throw new Error("Invalid fixture name: " + name);
  const fixture = record.fixture;
  const sites = fixtureSites(fixture);
  const files = Object.fromEntries(Object.entries(fixture.files).map(([path, marked]) => [path, fixtureSource(marked, path)]));
  const effective = { ...files };
  const steps = fixture.steps.map((step, index) => {
    if (step.text != null) effective[step.file] = fixtureSource(step.text, step.file);
    const source = effective[step.file];
    const generation = digest(JSON.stringify(Object.keys(effective).sort().map(path => [path, digest(effective[path])])));
    const plans = [];
    for (const query of step.queries) {
      if (!requests.has(query.id)) continue;
      const method = wireMethod(query);
      if (!method) throw new Error("Unsupported editor request: " + name + "#" + query.id);
      const plan = { fixture: name, query: query.id, method, step: index, file: step.file,
        sourceHash: digest(source), fixtureHash: record.hash, generation };
      if (query.at != null) plan.start = sites.get(query.id).site(query.at).offset;
      if (method === "textDocument/inlayHint") {
        plan.start ??= 0;
        plan.end = query.at == null ? source.length : Math.min(source.length, plan.start + 1);
      }
      if (method === "workspace/symbol") plan.search = query.search ?? "";
      if (method === "textDocument/rename") plan.newName = query.newName;
      if (query.errorCode != null) plan.expectedErrorCode = query.errorCode;
      plans.push(plan);
    }
    return { file: step.file, source, generation, plans };
  });
  const plans = steps.flatMap(step => step.plans);
  if (plans.length !== requests.size) throw new Error("Unknown editor query in " + name);
  return { name, files, steps, plans };
}

function materializeLibraries(scenario, libraries, temp, workspace, executable) {
  const hashes = {};
  for (const [name, source] of Object.entries(libraries ?? {})) {
    if (!/^[\w-]+$/.test(name)) throw new Error("Invalid binary library name " + name);
    const folder = join(temp, "editor-libraries", scenario, name);
    mkdirSync(folder, { recursive: true });
    writeFileSync(join(folder, "lib.xe"), source);
    const project = join(folder, name + ".xeproj");
    writeFileSync(project, '[project]\nname="' + name + '"\ntype="xenon-library"\n[source]\nroot="."\n');
    const result = spawnSync(executable, ["build", project], { cwd: folder, encoding: "utf8", windowsHide: true });
    if (result.status !== 0) throw new Error("Fixture library build failed: " + result.stdout + result.stderr);
    const builds = join(folder, "build");
    const matches = readdirSync(builds, { recursive: true }).filter(file => basename(file) === name + ".xelib");
    if (matches.length !== 1) throw new Error("Expected one freshly compiled library for " + name);
    const target = name + ".xelib";
    copyFileSync(join(builds, matches[0]), join(workspace, target));
    hashes[target] = digest(readFileSync(join(workspace, target)));
  }
  return hashes;
}

export function collectEditorCoverage(args) {
  const { root, extension, contracts, execution, cases, temp } = args;
  const requested = contracts.filter(contract => contract.layer === "editor");
  const workspace = join(temp, "editor-workspace");
  const journal = join(temp, "editor-run.json");
  const output = join(temp, "editor-output.json");
  let executable;
  const plans = [];
  return collectLayer("editor", execution, () => editorFingerprint(args, executable ??= appHost(root)), current => {
    if (!requested.length || !existsSync(executable)) throw new Error("No registered editor checks or built server");
    const scenarios = [];
    for (const name of new Set(requested.map(c => c.fixture))) {
      const record = cases[name];
      const requests = new Set(requested.filter(c => c.fixture === name).map(c => c.query));
      const scenario = editorScenario(name, record, requests);
      const directory = join(workspace, name);
      mkdirSync(join(directory, ".vscode"), { recursive: true });
      writeFileSync(join(directory, ".vscode/settings.json"), JSON.stringify({ "xenon.executablePath": executable,
        "editor.wordBasedSuggestions": "off", "editor.quickSuggestions": false }));
      for (const [path, contents] of Object.entries(scenario.files)) {
        const file = join(directory, path);
        mkdirSync(dirname(file), { recursive: true });
        writeFileSync(file, contents);
      }
      const hashes = Object.fromEntries(Object.entries(scenario.files).map(([path, source]) => [path, digest(source)]));
      Object.assign(hashes, materializeLibraries(name, record.fixture.libraries, temp, directory, executable));
      scenarios.push({ name, directory, sourceFiles: Object.keys(scenario.files), hashes, steps: scenario.steps });
      plans.push(...scenario.plans);
    }
    writeFileSync(journal, JSON.stringify({ ...current, scenarios, output }));
    const run = spawnSync(process.execPath, [join(extension, "test/feature-coverage/run.cjs"), journal], {
      cwd: extension, stdio: "inherit", windowsHide: true, timeout: 150000 * scenarios.length });
    return run.status === 0;
  }, current => acceptEditor(JSON.parse(readFileSync(output, "utf8")), current, plans));
}
