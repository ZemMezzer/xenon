import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import test from "node:test";
import { parseMode } from "./feature-coverage.mjs";
import { inventoryErrors, readSnapshot, updateSnapshot, verifySnapshots } from "./fixture-snapshots.mjs";

test("snapshot comparison preserves serializer ordering and reports the first differing line", () => {
  const baseline = { sample: '{"b":2,\r\n"a":1}\r\n' };
  assert.deepEqual(verifySnapshots(["sample"], baseline, { sample: '\uFEFF{"b":2,\n"a":1}' }), []);
  assert.match(verifySnapshots(["sample"], baseline, { sample: '{"a":1,\n"b":2}' })[0], /SNAPSHOT FAIL: sample line 1/);
  assert.match(verifySnapshots(["sample"], {}, baseline)[0], /SNAPSHOT MISSING/);
  assert.match(verifySnapshots(["sample"], baseline, {})[0], /SNAPSHOT NOT_RUN/);
});

test("snapshot and collection inventories reject orphan files, including when approving another fixture", t => {
  const directory = mkdtempSync(join(tmpdir(), "xenon-inventory-"));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  writeFileSync(join(directory, "kept.fixture.json"), "{}");
  writeFileSync(join(directory, "removed.snapshot.json"), "{}");
  assert.deepEqual(inventoryErrors(directory, ["kept"], "SNAPSHOT"), [
    "SNAPSHOT UNEXPECTED: removed.snapshot.json", "SNAPSHOT MISSING: kept.snapshot.json",
  ]);
  assert.deepEqual(inventoryErrors(directory, ["kept"], "SNAPSHOT", "kept"), ["SNAPSHOT UNEXPECTED: removed.snapshot.json"]);
  assert.deepEqual(inventoryErrors(directory, ["kept", "other"], "SNAPSHOT", "kept"), [
    "SNAPSHOT UNEXPECTED: removed.snapshot.json", "SNAPSHOT MISSING: other.snapshot.json",
  ]);
  writeFileSync(join(directory, "kept.json"), "{}");
  assert.deepEqual(inventoryErrors(directory, ["kept"], "COLLECTION").sort(), [
    "COLLECTION UNEXPECTED: kept.fixture.json", "COLLECTION UNEXPECTED: removed.snapshot.json",
  ]);
});

test("approval writes exactly the selected snapshot and refuses missing results or concurrent edits", t => {
  const directory = mkdtempSync(join(tmpdir(), "xenon-approve-"));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  const path = join(directory, "sample.snapshot.json");
  const contracts = join(directory, "contracts.json");
  writeFileSync(contracts, "reviewed");
  assert.equal(readSnapshot(path), undefined);
  assert.throws(() => updateSnapshot(path, undefined, undefined), /unobserved/);
  updateSnapshot(path, '{"b":2,"a":1}', undefined);
  assert.equal(readFileSync(path, "utf8"), '{"b":2,"a":1}\n');
  assert.throws(() => updateSnapshot(path, "{}", undefined), /changed during collection/);
  assert.equal(readFileSync(contracts, "utf8"), "reviewed");
  assert.deepEqual(readdirSync(directory).sort(), ["contracts.json", "sample.snapshot.json"]);
});

test("CLI keeps the old combined mode and limits approval to a named fixture", () => {
  assert.equal(parseMode(["extension", "report.json"]).mode, "combined");
  for (const mode of ["--snapshots", "--contracts", "--coverage"])
    assert.equal(parseMode([mode, "extension"]).mode, mode);
  assert.equal(parseMode(["--update-snapshot", "public-api", "extension"]).fixture, "public-api");
  for (const args of [[], ["--all"], ["--update-snapshot", "../outside", "ext"], ["--update-snapshot", "*", "ext"],
    ["--update-snapshot", "public-api"], ["--update-snapshot", "public-api", "ext", "report.json"],
    ["--snapshots", "--coverage"], ["--contracts", "ext", "report.json"]])
    assert.throws(() => parseMode(args), /Usage/);
});
