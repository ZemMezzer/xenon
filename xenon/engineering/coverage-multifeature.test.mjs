import assert from "node:assert/strict";
import { expandLayerBindings } from "./coverage-layers.mjs";
import { createHash } from "node:crypto";
import { readFileSync, readdirSync } from "node:fs";
import test from "node:test";
import { evaluate } from "./feature-coverage.mjs";

const read = name => readFileSync(new URL(name, import.meta.url), "utf8");

test("the audit accounts for each original fixture, query and feature assignment", () => {
  let fixture;
  const assignments = [];
  const queries = new Set();
  for (const line of read("./coverage-multifeature.md").split(/\r?\n/)) {
    if (line.startsWith("## ")) fixture = line.slice(3);
    const row = /^\| `([^`]+)` \| ([^|]+) \|/.exec(line);
    if (!row) continue;
    assert.ok(fixture);
    const [, query, tags] = row;
    const key = fixture + "#" + query;
    assert.ok(!queries.has(key), "Repeated audit row: " + key);
    queries.add(key);
    for (const [, feature] of tags.matchAll(/`([a-z][a-z0-9-]*)`/g)) assignments.push([fixture, query, feature]);
  }
  assert.equal(queries.size, 47);
  assert.equal(assignments.length, 129);
  // Generated independently from the sorted [fixture, query, feature] triples in revision 4c3055a.
  const digest = createHash("sha256").update(JSON.stringify(assignments.sort())).digest("hex");
  assert.equal(digest, "be9fb9983cfdc11a0e3cc8cff7d284b2ca9893d5fb822158001ce8a5a2aadc2b");
});

test("multi-feature queries can only name features with reviewed contracts", () => {
  const contracts = expandLayerBindings(JSON.parse(read("./language-service-contracts.json")));
  const directory = new URL("../tests/Xenon.LanguageServer.Tests/Fixtures/", import.meta.url);
  for (const file of readdirSync(directory).filter(name => name.endsWith(".fixture.json"))) {
    const name = file.slice(0, -".fixture.json".length);
    const fixture = JSON.parse(readFileSync(new URL(file, directory), "utf8"));
    for (const { queries, lexical = [] } of fixture.steps) {
      for (const query of [...queries, ...lexical]) {
        if ((query.features?.length ?? 0) < 2) continue;
        for (const id of query.features)
          assert.ok(contracts.some(contract => contract.feature === id && contract.fixture === name &&
            contract.query === query.id && contract.assertions.length), name + "#" + query.id + ": " + id);
      }
    }
  }
});

test("two valid compiler anchors and an unrelated completion cannot generate two completion passes", () => {
  const features = ["left", "right"].map(id => ({ id, name: id,
    anchors: [{ fixture: "example", query: id, node: "StructDeclaration", tokenKind: "IdentifierToken", spelling: id }],
  }));
  const fixture = { files: { "main.xe": "struct /*@left*/left {} struct /*@right*/right {}" }, steps: [{
    file: "main.xe", queries: [
      ...features.map(({ id }) => ({ id, method: "compiler", at: id })),
      { id: "suggest", method: "textDocument/completion", at: "right", features: ["left", "right"] },
    ],
  }] };
  const observation = {
    left: { tokenStart: 7, tokenKind: "IdentifierToken", nodes: ["StructDeclaration"], spelling: "left" },
    right: { tokenStart: 22, tokenKind: "IdentifierToken", nodes: ["StructDeclaration"], spelling: "right" },
    suggest: { items: [{ label: "unrelated", kind: 22, detail: "unrelated · struct" }] },
  };
  const report = evaluate(features, { example: { fixture, expected: structuredClone(observation) } },
    { example: observation }, {});
  for (const { id } of features) {
    assert.equal(report[id].compiler.state, "PASS");
    assert.equal(report[id].completion.state, "MISSING");
    assert.deepEqual(report[id].completion.evidence, []);
  }
});
