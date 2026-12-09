import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { evaluate } from "./feature-coverage.mjs";
import { fixtureSites } from "./fixture-sites.mjs";

const json = path => JSON.parse(readFileSync(new URL(path, import.meta.url), "utf8"));
const fixture = "binary-library";
const base = "../tests/Xenon.LanguageServer.Tests/Fixtures/" + fixture;
const source = json(base + ".fixture.json");
const snapshot = json(base + ".snapshot.json");
const feature = json("./language-feature-registry.json").features.find(row => row.id === "binary-libraries");
const contracts = json("./language-service-contracts.json").filter(row => row.feature === feature.id);
const hints = "check-n-hint-first-binary-libraries";
const hintPosition = fixtureSites(source).get(hints).site("hint-first").range.split("..")[0];
const wire = {
  "specialized-type": snapshot["specialized-type"],
  "client-implementation": snapshot["client-implementation"],
  "incompatible-input": snapshot["incompatible-input"],
  [hints]: [{ position: hintPosition, label: ": Item", kind: 1 }],
};

for (const [operation, query, anchor] of [
  ["typeDefinition", "specialized-type", "source-identity"],
  ["implementation", "client-implementation", "source-slot"],
  ["diagnostics", "incompatible-input", "source-invalid"],
  ["inlayHints", hints, "source-first"],
]) {
  test(`binary-library ${operation} requires the selected metadata symbol at the relevant occurrence`, () => {
    const managed = structuredClone(snapshot);
    const report = () => evaluate([feature], { [fixture]: { fixture: source } }, { [fixture]: managed }, {},
      contracts, { lsp: { [fixture]: wire } })[feature.id];
    function check(expected) {
      const cells = report();
      const compiler = cells.compiler.evidence.find(item => item.query === anchor);
      const service = cells[operation].evidence.find(item => item.layer === "lsp" && item.query === query);
      assert.equal(compiler.state, expected);
      assert.equal(service.state, expected);
      if (expected === "PASS") assert.equal(service.assertions[0].state, "PASS");
      else assert.ok(["FAIL", "NOT_RUN"].includes(service.assertions[0].state));
    }
    check("PASS");
    // Preserve the IDE answer, signature, source ranges and other binary declarations in the same fixture.
    // A source shadow or another library origin must invalidate this occurrence.
    const original = managed[anchor].facts;
    managed[anchor].facts = [];
    check("FAIL");
    managed[anchor].facts = original.map(fact => fact.replace("Resources", "OtherLibrary"));
    check("FAIL");
  });
}
