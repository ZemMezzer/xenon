import test from "node:test";
import assert from "node:assert/strict";
import { projectServiceRules as rules } from "./project-service-rules.mjs";

test("documentation and directives use compiler trivia at the editor's precise source position", () => {
  const site = { uri: "lib.xe", offset: 30 }, marker = { uri: site.uri, offset: 5, range: "1:0..1:0" };
  const context = { queryAt: "directive", site: () => marker };
  const anchor = { trivia: { kind: "directive", start: 5, spelling: "#if" } };
  const a = { marker: "directive", trivia: "directive", text: "#if", scope: "keyword.control.directive.xenon" };
  const token = { text: "#if", start: 5, scopes: [a.scope] };
  assert.equal(rules.lexicalTrivia.fields.scope("source.xenon"), false);
  assert.ok(rules.lexicalTrivia.matches(a, token, site, anchor, context));
  assert.equal(rules.lexicalTrivia.matches(a, token, site, { trivia: { ...anchor.trivia, start: 30 } }, context), false);
  assert.ok(rules.directiveToken.matches({ marker: "directive", spelling: "#if" }, ["1:0-3 #if | macro"], site, anchor, context));
  assert.equal(rules.directiveToken.matches({ marker: "directive", spelling: "#if" }, ["2:0-3 #if | macro"], site, anchor, context), false);
});

test("observing an inactive declaration's absence requires an unfiltered workspace-symbol search", () => {
  const claim = { name: "Visible", excluded: "Hidden", container: "Data" };
  const site = { uri: "lib.xe", range: "2:7..2:14" };
  const active = { name: "Visible", kind: 23, containerName: "Data", location: site };
  const anchor = { spelling: "Visible", trivia: { kind: "directive" } };
  const matches = (items, search) => rules.conditionalWorkspace.matches(claim, items, site, anchor, { querySearch: search });
  assert.ok(matches([active], ""));
  assert.equal(matches([active], "Visible"), false);
  assert.equal(matches([active, { ...active, name: "Hidden" }], ""), false);
});

test("a same-named source function cannot supply a binary-library rename guarantee", () => {
  const a = { origin: "xelib", message: "No safe identifier." };
  const wire = { wireError: { code: -32602, message: a.message } };
  const ctx = { layer: "lsp" };
  assert.ok(rules.stableRenameRefusal.matches(a, wire, {}, { facts: ["xelib:Resources.Load"] }, ctx));
  assert.equal(rules.stableRenameRefusal.matches(a, wire, {}, { facts: [], symbol: "Item Load(Item item)" }, ctx), false);
});
