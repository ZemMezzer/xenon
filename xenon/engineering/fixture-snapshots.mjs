import { readFileSync, readdirSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { randomUUID } from "node:crypto";

// LanguageFixtureTests compares serialized JSON text after ReplaceLineEndings
// and TrimEnd. In particular, reordering JSON properties is observable.
function normalized(text) {
  return text.replace(/^\uFEFF/, "").replace(/\r\n|[\r\n\f\u0085\u2028\u2029]/g, "\n").trimEnd();
}

export function readSnapshot(path) {
  try {
    return normalized(readFileSync(path, "utf8"));
  } catch (error) {
    if (error.code === "ENOENT") return undefined;
    throw error;
  }
}

// Snapshot files share a directory with their inputs. The collector instead
// owns a fresh directory in which every entry must be an expected result.
export function inventoryErrors(directory, names, kind, allowMissing) {
  const snapshots = kind === "SNAPSHOT";
  const suffix = snapshots ? ".snapshot.json" : ".json";
  const expected = new Set(names.map(name => name + suffix));
  const found = new Set(readdirSync(directory).filter(name => !snapshots || name.endsWith(suffix)));
  return [
    ...[...found].filter(name => !expected.has(name)).map(name => `${kind} UNEXPECTED: ${name}`),
    ...[...expected].filter(name => !found.has(name) && !(allowMissing && name === allowMissing + suffix))
      .map(name => `${kind} MISSING: ${name}`),
  ];
}

export function verifySnapshots(names, baseline, observed) {
  return names.flatMap(name => {
    if (observed[name] === undefined) return [`SNAPSHOT NOT_RUN: ${name}`];
    if (baseline[name] === undefined) return [`SNAPSHOT MISSING: ${name}`];
    const actual = normalized(observed[name]);
    const expected = normalized(baseline[name]);
    if (actual === expected) return [];
    const lines = expected.split("\n");
    const received = actual.split("\n");
    const mismatch = lines.findIndex((line, i) => line !== received[i]);
    const line = mismatch === -1 ? lines.length : mismatch;
    return [`SNAPSHOT FAIL: ${name} line ${line + 1}, expected ${lines[line] ?? "<end>"}, received ${received[line] ?? "<end>"}`];
  });
}

export function updateSnapshot(path, observed, baseline) {
  if (observed === undefined) throw new Error("Cannot approve an unobserved snapshot");
  if (readSnapshot(path) !== baseline) throw new Error(`Snapshot changed during collection: ${path}`);
  if (normalized(observed) === baseline) return;
  const temporary = path + "." + randomUUID() + ".tmp";
  try {
    writeFileSync(temporary, normalized(observed) + "\n", { flag: "wx" });
    renameSync(temporary, path);
  } finally {
    rmSync(temporary, { force: true });
  }
}
