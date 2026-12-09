import assert from "node:assert/strict";
import { expandLayerBindings } from "./coverage-layers.mjs";
import { readFileSync } from "node:fs";
import test from "node:test";
import { fixtureSites } from "./fixture-sites.mjs";
import { checkContract } from "./semantic-contracts.mjs";

const read = relative => JSON.parse(readFileSync(new URL(relative, import.meta.url), "utf8"));

// Replay reviewed responses as controlled unit inputs. The coverage CLI
// obtains its own compiler observations and protocol results on every run.
function experiment(feature, fixture, query, layer = "session") {
  const contract = expandLayerBindings(read("./language-service-contracts.json")).find(c =>
    c.layer === layer && c.feature === feature && c.fixture === fixture && c.query === query);
  assert.ok(contract, `Missing reviewed contract for ${feature}/${fixture}/${query}`);
  const path = `../tests/Xenon.LanguageServer.Tests/Fixtures/${fixture}`;
  const sites = fixtureSites(read(path + ".fixture.json"));
  const responses = read(path + ".snapshot.json");
  const entry = sites.get(query);
  const anchors = read("./language-feature-registry.json").features.find(f => f.id === feature).anchors
    .filter(a => a.fixture === fixture && entry.sharesSource(sites.get(a.query)))
    .map(anchor => ({ ...responses[anchor.query], ...sites.get(anchor.query).tokenSite(responses[anchor.query]) }));
  const actual = responses[query];
  const check = () => checkContract(contract, { feature, fixture, query, layer, capability: contract.capability,
    actual, anchors, site: entry.site, source: entry.source, queryAt: entry.query.at });
  assert.equal(check().state, "PASS");
  return { actual, check };
}

test("retaining the base destructor cannot cover a missing override in workspace symbols", () => {
  const { actual, check } = experiment("destructors", "allocator-lifecycle", "ws-documentValue");
  const override = actual.find(symbol => symbol.name === "~ChildValue");
  assert.ok(override);
  actual.splice(actual.indexOf(override), 1);
  const states = Object.fromEntries(check().assertions.map(a => [a.id, a.state]));
  assert.equal(states["value-destructor-declaration"], "PASS");
  assert.equal(states["child-destructor-override"], "FAIL");
});

test("same-named constructor overloads require distinct declaration locations", () => {
  const { actual, check } = experiment("constructors", "allocator-lifecycle", "ws-documentValue");
  const overloads = actual.filter(symbol => symbol.name === "Value" && symbol.kind === 9);
  assert.equal(overloads.length, 2);
  assert.notDeepEqual(overloads[0].location, overloads[1].location);
  overloads[1].location = overloads[0].location;
  assert.deepEqual(check().assertions.map(a => a.state).sort(), ["FAIL", "PASS"]);
});

test("an implicit conversion outline entry cannot stand in for its explicit sibling", () => {
  const { actual, check } = experiment("explicit-conversions", "user-operators", "ds-document");
  const members = actual.find(symbol => symbol.name === "Arithmetic").children.find(symbol => symbol.name === "Number").children;
  const explicit = members.find(symbol => symbol.name === "operator explicit");
  const implicit = members.find(symbol => symbol.name === "operator implicit");
  explicit.selectionRange = implicit.selectionRange;
  assert.equal(check().state, "FAIL");
});

test("resolving a conversion cannot also return an unrelated declaration", () => {
  const { actual, check } = experiment("implicit-conversions", "user-operators", "df-input");
  actual.push({ uri: "main.xe", range: "4:31..4:39" });
  assert.equal(check().state, "FAIL");
});

test("the derived destructor must be nested in its declaring type", () => {
  const { actual, check } = experiment("destructors", "allocator-lifecycle", "ds-document");
  const types = actual.find(ns => ns.name === "Allocation").children;
  const base = types.find(type => type.name === "Value");
  const derived = types.find(type => type.name === "ChildValue");
  const index = derived.children.findIndex(member => member.name === "~ChildValue");
  assert.ok(index >= 0);
  base.children.push(...derived.children.splice(index, 1));
  assert.equal(check().state, "FAIL");
});

test("the direct language-service outline verifies the base and derived destructor independently", () => {
  const { actual, check } = experiment("destructors", "allocator-lifecycle", "direct-destructor-outline", "languageServices");
  const derived = actual.find(ns => ns.name === "Allocation").children.find(type => type.name === "ChildValue");
  derived.children = derived.children.filter(member => member.name !== "~ChildValue");
  assert.deepEqual(check().assertions.map(a => [a.id, a.state]), [
    ["value-destructor-declaration", "PASS"], ["child-destructor-override", "FAIL"],
  ]);
});
