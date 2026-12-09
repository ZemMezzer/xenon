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

export function inputFingerprint(root, layer, sdkVersion, filter) {
  const engineering = join(root, "engineering");
  const inputs = readdirSync(engineering).sort().filter(name => name.endsWith(".json") || name.endsWith(".mjs"))
    .map(name => ["engineering/" + name, join(engineering, name)]);
  if (!["managed", "lsp", "languageServices"].includes(layer)) throw new Error("Unknown producer " + layer);
  for (const name of ["src", "tests/Xenon.LanguageServer.Tests", ...readdirSync(root).sort().filter(name =>
    /\.(props|targets|sln)$/i.test(name) || /^(global\.json|NuGet\.config|Directory\.Packages\.props)$/i.test(name))])
    inputs.push([name, join(root, name)]);

  return fingerprintInputs(inputs, { layer, sdkVersion,
    filter, configuration: "Release", node: process.version,
    platform: process.platform, architecture: process.arch });
}

function declaredQueries(fixture, methodFor = query => query.method) {
  return fixture.steps.flatMap((step, index) =>
    step.queries.map(query => ({ id: query.id, method: methodFor(query), file: step.file, step: index })));
}

export function checkEnvelope(envelope, run, layer, queries, scope, key = query => query.id) {
  if (envelope?.runId !== run.id || envelope.inputHash !== run.inputHash || envelope.layer !== layer ||
      !isDeepStrictEqual(envelope.queries, queries) || typeof envelope.observation !== "string")
    throw new Error('Unexpected run identity, source fingerprint or query ledger at ' + scope);
  const values = JSON.parse(envelope.observation);
  const keys = queries.map(key);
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
    results[name] = checkEnvelope(envelope, run, layer, declaredQueries(fixture, methodFor).filter(include), name);
    observations[name] = envelope.observation;
  }
  return { results, observations };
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
