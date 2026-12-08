import { createHash, randomUUID } from "node:crypto";
import { readFileSync, readdirSync, renameSync, rmSync, statSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { isDeepStrictEqual } from "node:util";

export const digest = bytes => createHash("sha256").update(bytes).digest("hex");

// Frame both paths and contents. Newly added source files and deleted files
// change the hash just as edits do; git HEAD cannot capture a dirty tree.
export function fingerprintInputs(inputs, configuration) {
  const files = [];
  function collect(label, path) {
    if (statSync(path).isDirectory()) {
      for (const name of readdirSync(path).sort()) {
        if (!["obj", "bin", ".git"].includes(name) && !name.endsWith(".actual.json")) collect(label + "/" + name, join(path, name));
      }
    } else files.push([label, digest(readFileSync(path))]);
  }
  for (const [label, path] of inputs) collect(label, path);
  return digest(JSON.stringify([configuration, files]));
}

export function inputFingerprint(root, extension, layer, sdkVersion, filter) {
  const engineering = join(root, "engineering");
  const inputs = readdirSync(engineering).sort().filter(name => name.endsWith(".json") || name.endsWith(".mjs"))
    .map(name => ["engineering/" + name, join(engineering, name)]);
  const dotnet = layer === "managed" || layer === "lsp" || layer === "languageServices";
  if (dotnet) {
    for (const name of ["src", "tests/Xenon.LanguageServer.Tests", ...readdirSync(root).sort().filter(name =>
      /\.(props|targets|sln)$/i.test(name) || /^(global\.json|NuGet\.config|Directory\.Packages\.props)$/i.test(name))])
      inputs.push([name, join(root, name)]);
  } else {
    // The scope collector runs the installed JS and WASM, as well as the
    // checked-in grammar, so bind both the lockfile and the actual modules.
    for (const name of ["package.json", "package-lock.json", "scripts/check-feature-scopes.mjs",
      "syntaxes/xenon.tmLanguage.json", "node_modules/vscode-textmate", "node_modules/vscode-oniguruma"])
      inputs.push(["extension/" + name, join(extension, name)]);
    inputs.push(["Fixtures", join(root, "tests/Xenon.LanguageServer.Tests/Fixtures")]);
  }
  return fingerprintInputs(inputs, { layer, sdkVersion: dotnet ? sdkVersion : undefined,
    filter: dotnet ? filter : undefined, configuration: "Release", node: process.version,
    platform: process.platform, architecture: process.arch });
}

function declaredQueries(fixture, layer, name, methodFor = query => query.method) {
  return fixture.steps.flatMap((step, index) =>
    (layer === "lexical" ? step.lexical ?? [] : step.queries).map(query => layer !== "lexical"
      ? { id: query.id, method: methodFor(query), file: step.file, step: index }
      : { fixture: name, id: query.id, method: "textmate", file: step.file, step: index }));
}

function checkEnvelope(envelope, run, layer, queries, scope) {
  if (envelope?.runId !== run.id || envelope.inputHash !== run.inputHash || envelope.layer !== layer ||
      !isDeepStrictEqual(envelope.queries, queries) || typeof envelope.observation !== "string")
    throw new Error(`Unexpected run identity, source fingerprint or query ledger at ${scope}`);
  const values = JSON.parse(envelope.observation);
  const keys = queries.map(q => layer === "lexical" ? q.fixture + "#" + q.id : q.id);
  if (new Set(keys).size !== keys.length || values === null || typeof values !== "object" || Array.isArray(values) ||
      !isDeepStrictEqual(Object.keys(values).sort(), keys.sort()))
    throw new Error(`Observation identities differ from the executed query ledger at ${scope}`);
  return values;
}

export function acceptManaged(envelopes, cases, run) {
  return acceptFixtureResults(envelopes, cases, run, "managed", () => true);
}

export function acceptFixtureResults(envelopes, cases, run, layer, include, methodFor) {
  if (!isDeepStrictEqual(Object.keys(envelopes).sort(), Object.keys(cases).sort())) throw new Error("Fixture inventory changed: " + layer);
  const observations = {}, results = {};
  for (const [name, { fixture, hash }] of Object.entries(cases)) {
    const envelope = envelopes[name];
    if (envelope?.fixture !== name || envelope.fixtureHash !== hash) throw new Error(`Fixture identity mismatch for ${layer}/${name}`);
    results[name] = checkEnvelope(envelope, run, layer, declaredQueries(fixture, layer, name, methodFor).filter(include), name);
    observations[name] = envelope.observation;
  }
  return { results, observations };
}

export function acceptLexical(envelope, cases, run, grammarHash) {
  const names = Object.keys(cases).sort();
  const hashes = Object.fromEntries(names.map(name => [name, cases[name].hash]));
  if (!isDeepStrictEqual(envelope?.fixtureHashes, hashes) || envelope.grammarHash !== grammarHash)
    throw new Error("TextMate fixture or grammar fingerprint mismatch");
  return checkEnvelope(envelope, run, "lexical",
    names.flatMap(name => declaredQueries(cases[name].fixture, "lexical", name)), "TextMate");
}

// A nonzero producer may leave complete-looking partial files. Consume them
// only after a successful exit and agreement on the whole input inventory.
export function collectLayer(layer, run, fingerprint, launch, accept) {
  const execution = { layer, state: "NOT_RUN" };
  try {
    execution.inputHash = fingerprint();
    const current = { id: run.id, inputHash: execution.inputHash };
    if (!launch(current)) throw new Error("Producer exited unsuccessfully");
    const data = accept(current);
    if (fingerprint() !== execution.inputHash) throw new Error("Inputs changed during collection");
    execution.state = "PASS";
    return { execution, data };
  } catch (error) {
    execution.message = error.message;
    return { execution };
  }
}

// Another producer can take long enough for a previously completed layer's
// inputs to change. Recheck before evaluating the combined observations.
export function confirmInputs(result, fingerprint) {
  if (result.execution.state !== "PASS") return;
  try {
    if (fingerprint() === result.execution.inputHash) return;
    throw new Error("Inputs changed before report evaluation");
  } catch (error) {
    delete result.data;
    result.execution.state = "NOT_RUN";
    result.execution.message = error.message;
  }
}

export function writeRunReport(path, value) {
  if (!path) return;
  const temporary = path + "." + randomUUID() + ".tmp";
  try {
    writeFileSync(temporary, JSON.stringify(value, null, 2) + "\n", { flag: "wx" });
    renameSync(temporary, path);
  } finally {
    rmSync(temporary, { force: true });
  }
}
