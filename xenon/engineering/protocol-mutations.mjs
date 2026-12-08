import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { basename, dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { parseArgs } from "node:util";

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, "../..");
const project = "tests/Xenon.LanguageServer.Tests/Xenon.LanguageServer.Tests.csproj";
const dispatch = "src/Xenon.LanguageServer/Server/LanguageServerSession.cs";
const names = {
  hints: "ProcessProtocolParityTests.InlayHintsMatchTypedServiceInUtf16RangesAndFollowTheOverlay",
  completion: "ProcessProtocolParityTests.CompletionAfterAnEditKeepsStaticAndInstanceMembersSeparate",
  registry: "ProtocolMutationProbe.CollectRegisteredHint",
  reviewed: "ProtocolMutationProbe.CompareReviewedWireHints",
  overlay: "ProtocolMutationProbe.CollectOverlayVersions",
};
const mutations = {
  E: ['            "textDocument/inlayHint" when _inlayHints =>\n' +
    '                ExecuteCoreDocumentRequestAsync(method, RequireParams(parameters), cancellationToken),\n', ""],
  J: ["                        DidChange(RequireParams(parameters), cancellationToken);",
    "                        // Mutation: accept this notification without applying its content changes."],
};
const read = file => JSON.parse(readFileSync(file, "utf8").replace(/^\uFEFF/, ""));
const hash = bytes => createHash("sha256").update(bytes).digest("hex");

function command(executable, args, cwd, env = process.env) {
  const result = spawnSync(executable, args, { cwd, env, encoding: "utf8", windowsHide: true,
    maxBuffer: 16 * 1024 * 1024, timeout: 8 * 60 * 1000 });
  if (result.error) throw result.error;
  if (result.signal || result.status === null) throw new Error(`${executable} terminated: ${result.signal}`);
  return { status: result.status, log: result.stdout + result.stderr };
}
function success(executable, args, cwd, env) {
  const { status, log } = command(executable, args, cwd, env);
  if (status !== 0) throw new Error(`${basename(executable)} ${args[0]} exited ${status}\n${log}`);
  return log.trim();
}

export function mutateDispatch(source, id) {
  const [original, replacement] = mutations[id];
  const before = source.includes("\r\n") ? original.replaceAll("\n", "\r\n") : original;
  const i = source.indexOf(before);
  if (i < 0 || source.indexOf(before, i + before.length) >= 0) throw new Error(`Mutation ${id} requires exactly one matching dispatch site`);
  return source.slice(0, i) + replacement + source.slice(i + before.length);
}

function copyInputs(scratch) {
  const files = success("git", ["ls-files", "-z", "--", "xenon", "icon.png", "LICENSE", "cmake/GenerateWindowsIcon.ps1"], repo);
  for (const file of files.split("\0").filter(Boolean)) {
    const target = join(scratch, file);
    mkdirSync(dirname(target), { recursive: true });
    copyFileSync(join(repo, file), target);
  }
  const root = join(scratch, "xenon");
  copyFileSync(join(here, "protocol-mutations.probe.cs"), join(root, dirname(project), "ProtocolMutationProbe.cs"));
  return root;
}

function selectDotnet() {
  const sdks = success("dotnet", ["msbuild", project, "-getProperty:MSBuildSDKsPath"], join(repo, "xenon"));
  const host = join(resolve(sdks, "../../.."), process.platform === "win32" ? "dotnet.exe" : "dotnet");
  assert.ok(existsSync(host), `Cannot find SDK host for ${sdks}`);
  return host;
}

function build(root, host, scratch, env) {
  const args = ["-p:Configuration=Release", "-p:XenonRootBuildDirectory=" + join(scratch, "outputs")];
  success(host, ["build", project, ...args, "-m:1", "--nologo"], root, env);
  const dll = success(host, ["msbuild", project, ...args, "-getProperty:TargetPath"], root, env);
  const assemblies = Object.fromEntries(["Xenon.LanguageServer.dll", "Xenon.ProjectSystem.dll", "Xenon.Compiler.dll", "xenon.dll",
    basename(dll)].map(name => [name, hash(readFileSync(join(dirname(dll), name)))]));
  return { dll, assemblies };
}

function test(root, host, dll, dir, env, method, outcome = "Passed", failure) {
  const name = "Xenon.LanguageServer.Tests." + method;
  const file = basename(method) + ".trx";
  const { status, log } = command(host, ["vstest", dll, "--TestCaseFilter:FullyQualifiedName=" + name,
    "--ResultsDirectory:" + dir, "--Logger:trx;LogFileName=" + file], root, env);
  const trx = join(dir, file);
  if (!existsSync(trx)) throw new Error(`No TRX for ${name} (exit ${status})\n${log}`);
  const xml = readFileSync(trx, "utf8");
  const tests = [...xml.matchAll(/<UnitTestResult\b([^>]+)>/g)].map(([, attrs]) =>
    [attrs.match(/\btestName="([^"]+)"/)?.[1], attrs.match(/\boutcome="([^"]+)"/)?.[1]]);
  assert.deepEqual(tests, [[name, outcome]], log);
  assert.equal(status, outcome === "Passed" ? 0 : 1, log);
  const message = xml.match(/<Message>([\s\S]*?)<\/Message>/)?.[1];
  if (failure) assert.match(message ?? "", failure, log);
  return { name, outcome, ...(failure && { message }) };
}

async function registered(root, dir, run) {
  const module = name => import(pathToFileURL(join(root, "engineering", name)).href);
  const { acceptManaged, digest } = await module("coverage-run.mjs");
  const { acceptWire } = await module("wire-coverage.mjs");
  const { evaluate } = await module("feature-coverage.mjs");
  const folder = join(root, dirname(project), "Fixtures"), cases = {};
  for (const f of readdirSync(folder).filter(f => f.endsWith(".fixture.json"))) {
    cases[f.slice(0, -13)] = { fixture: read(join(folder, f)), hash: digest(readFileSync(join(folder, f))) };
  }
  const fixture = "bindings-and-scope", query = "check-n-hint-result-type-inference";
  const one = { [fixture]: cases[fixture] };
  const managed = acceptManaged({ [fixture]: read(join(dir, fixture + ".json")) }, one, run).results;
  const wire = acceptWire({ [fixture]: read(join(dir, "wire", fixture + ".json")) }, one, run);
  const rows = evaluate(read(join(root, "engineering/language-feature-registry.json")).features, cases, managed, {},
    read(join(root, "engineering/language-service-contracts.json")), { lsp: wire });
  const evidence = layer => {
    const matched = rows["type-inference"].inlayHints.evidence.filter(e => e.fixture === fixture && e.query === query && e.layer === layer);
    assert.equal(matched.length, 1);
    return matched[0];
  };
  return { fixture, query, typed: { response: managed[fixture][query], evidence: evidence("languageServices") },
    wire: { response: wire[fixture][query], evidence: evidence("lsp") } };
}

function overlay(dir, stale) {
  const data = read(join(dir, "overlay.json"));
  assert.equal(data.before.length, data.after.length);
  assert.notEqual(data.before, data.after);
  const observed = [data.version1, data.version2].map((reply, index) => {
    const label = index === 0 || stale ? ": int" : ": bool";
    assert.equal(reply.jsonrpc, "2.0");
    assert.deepEqual(reply.result, [{ position: { line: 0, character: data.end }, label, kind: 1 }]);
    return reply.result;
  });
  assert.notEqual(data.version1.id, data.version2.id);
  return { before: data.before, after: data.after, version1: observed[0], version2: observed[1] };
}

async function experiment(phase, root, host, scratch, env) {
  const { dll, assemblies } = build(root, host, scratch, env);
  const dir = join(scratch, phase);
  mkdirSync(join(dir, "wire"), { recursive: true });
  const run = { id: randomUUID(), inputHash: hash(JSON.stringify(assemblies)) };
  const record = { assemblies, run, tests: [] };
  const runTest = (method, expected, failure, extra) => record.tests.push(test(root, host, dll, dir,
    { ...env, ...extra }, method, expected, failure));
  if (phase !== "J") {
    runTest(names.registry, "Passed", undefined, { XENON_FEATURE_RESULTS: dir, XENON_FEATURE_COLLECT_ONLY: "1",
      XENON_FEATURE_RUN_ID: run.id, XENON_FEATURE_INPUT_HASH: run.inputHash, XENON_WIRE_RESULTS: join(dir, "wire") });
    record.hints = await registered(root, dir, run);
    assert.equal(record.hints.typed.evidence.state, "PASS");
    const state = phase === "E" ? "FAIL" : "PASS";
    assert.equal(record.hints.wire.evidence.state, state);
    assert.ok(record.hints.wire.evidence.assertions.some(a => a.id === "inferred-data-after-result" && a.state === state));
    if (phase === "E") assert.equal(record.hints.wire.response.wireError.code, -32601);
    runTest(names.reviewed, phase === "E" ? "Failed" : "Passed", phase === "E"
      ? /bindings-and-scope#inferred-types:[\s\S]*: Data[\s\S]*received[\s\S]*-32601/ : undefined);
    runTest(names.hints, phase === "E" ? "Failed" : "Passed", phase === "E" ? /KeyNotFoundException/ : undefined);
  }
  if (phase !== "E") {
    runTest(names.overlay, "Passed", undefined, { XENON_OVERLAY_OBSERVATION: join(dir, "overlay.json") });
    record.overlay = overlay(dir, phase === "J");
    runTest(names.completion, phase === "J" ? "Failed" : "Passed", phase === "J"
      ? /Assert\.Contains\(\) Failure[\s\S]*Not found: Count[\s\S]*\["Value"\]/ : undefined);
  }
  return record;
}

async function main() {
  const { values } = parseArgs({ options: { output: { type: "string" }, "temp-root": { type: "string" } } });
  const parent = resolve(values["temp-root"] ?? tmpdir());
  const report = { state: "FAIL", revision: success("git", ["rev-parse", "HEAD"], repo), experiments: {} };
  mkdirSync(parent, { recursive: true });
  const scratch = mkdtempSync(join(parent, "xenon-protocol-mutations-"));
  try {
    const host = selectDotnet(), root = copyInputs(scratch), file = join(root, dispatch);
    const env = { ...process.env, DOTNET_ROOT: dirname(host), DOTNET_HOST_PATH: host };
    for (const key of Object.keys(env)) {
      if (/^XENON_(FEATURE_|WIRE_RESULTS|DIRECT_RESULTS|OVERLAY_OBSERVATION)/i.test(key)) delete env[key];
    }
    const original = readFileSync(file);
    report.source = { path: dispatch, hash: hash(original) };
    console.error("Building and testing the baseline protocol implementation");
    report.baseline = await experiment("baseline", root, host, scratch, env);
    for (const id of ["E", "J"]) {
      const changed = mutateDispatch(original.toString("utf8"), id);
      assert.deepEqual(readFileSync(file), original);
      writeFileSync(file, changed);
      try {
        console.error(`Building and testing protocol mutation ${id}`);
        const measured = await experiment(id, root, host, scratch, env);
        assert.notEqual(report.baseline.assemblies["Xenon.LanguageServer.dll"], measured.assemblies["Xenon.LanguageServer.dll"]);
        assert.equal(report.baseline.assemblies["Xenon.ProjectSystem.dll"], measured.assemblies["Xenon.ProjectSystem.dll"]);
        report.experiments[id] = { state: "DETECTED", sourceHash: hash(changed), ...measured };
      } finally {
        writeFileSync(file, original);
        assert.deepEqual(readFileSync(file), original);
      }
    }
    report.state = "PASS";
  } catch (error) {
    report.error = error.stack;
  } finally {
    try {
      assert.equal(dirname(scratch), parent);
      assert.ok(basename(scratch).startsWith("xenon-protocol-mutations-"));
      rmSync(scratch, { recursive: true, force: true, maxRetries: 3 });
      report.cleaned = !existsSync(scratch);
    } catch (error) {
      report.state = "FAIL";
      report.cleanupError = error.message;
    }
  }
  const json = JSON.stringify(report, null, 2) + "\n";
  if (values.output) writeFileSync(values.output, json);
  process.stdout.write(json);
  if (report.state !== "PASS") process.exitCode = 1;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) await main();
