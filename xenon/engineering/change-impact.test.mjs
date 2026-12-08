import test from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync, renameSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { checkChanges } from "./change-impact.mjs";

const parser = "xenon/src/Xenon.Compiler/Syntax/Parser.cs";
const binder = "xenon/src/Xenon.Compiler/Semantics/Binder.cs";
const recordPath = id => "xenon/engineering/change-impact/" + id + ".json";
const rationale = "Only a private local name changes, preserving the same diagnostic and type resolution.";
const compilerTest = { file: "xenon/tests/Xenon.Compiler.Tests/BindingsTests.cs", method: "BindsLocal" };
const stdioTest = { file: "xenon/tests/Xenon.LanguageServer.Tests/BindingsTests.cs", method: "RequestsCompletion" };
const assertion = { capability: "completion", layer: "lsp", fixture: "bindings", query: "complete", assertion: "visible-local" };
const feature = { id: "locals", description: "Completion shows the local binding in the return operand.",
  compilerTests: [compilerTest], lspTests: [stdioTest], ideAssertions: [assertion] };

function repository(t, grouped = false) {
  const root = mkdtempSync(join(tmpdir(), "xenon-impact-"));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  const git = (...args) => {
    const result = spawnSync("git", ["-c", "user.name=Impact Test", "-c", "user.email=impact@example.test",
      "-c", "commit.gpgSign=false", ...args], { cwd: root, encoding: "utf8", windowsHide: true });
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
  };
  const write = (path, contents) => {
    const target = join(root, path);
    mkdirSync(dirname(target), { recursive: true });
    writeFileSync(target, typeof contents === "string" ? contents : JSON.stringify(contents));
  };
  const commit = () => {
    git("add", "-A");
    git("commit", "-qm", "Test transition");
    return git("rev-parse", "HEAD");
  };
  git("init", "-q", "-b", "trunk");
  git("config", "core.autocrlf", "false");
  git("config", "core.hooksPath", join(root, "empty-hooks"));
  write(parser, "parser one\n");
  write(binder, "binder one\n");
  write(compilerTest.file, 'namespace Compiler.Tests;\npublic class Binding { [Fact] public void BindsLocal() { Assert.True(true); } }');
  write(stdioTest.file, 'namespace Lsp.Tests;\npublic class Protocol { [Fact] public async Task RequestsCompletion() { var client = new LspProcessClient("xenon"); await client.RequestAsync("textDocument/completion", param); } }');
  const { layer, assertion: id, ...identity } = assertion;
  const binding = { ...identity, ...(grouped ? { layers: ["languageServices", layer] } : { layer }) };
  write("xenon/engineering/language-feature-registry.json", { features: [{ id: "locals",
    requiredAssertions: [{ ...binding, ids: [id] }], notApplicable: { rename: "The implicit name has no editable declaration." } }] });
  write("xenon/engineering/language-service-contracts.json", [{ ...binding, feature: "locals", assertions: [{ id, kind: "completion" }] }]);
  write("xenon/engineering/language-applicability.json", { "The implicit name has no editable declaration.": ["locals/rename"] });
  const base = commit();
  const changes = (from, to) => checkChanges(root, from, to, true);
  const record = (from, to) => ({ version: 1, base: from, changes: changes(from, to), noLanguageBehaviorImpact: rationale });
  return { root, base, git, write, commit, changes, record, check: (a, b) => checkChanges(root, a, b) };
}

test("source changes, including both names of a rename and deletion, require exact committed blobs", t => {
  const r = repository(t);
  const newPath = "xenon/src/Xenon.Compiler/Syntax/New Parser.cs";
  renameSync(join(r.root, parser), join(r.root, newPath));
  rmSync(join(r.root, binder));
  const changed = r.commit();
  assert.throws(() => r.check(r.base, changed), /Missing impact declaration/);
  const doc = r.record(r.base, changed);
  assert.equal(doc.changes.length, 3);
  assert.equal(doc.changes.find(c => c.path === parser).after, null);
  assert.equal(doc.changes.find(c => c.path === newPath).before, null);
  r.write(recordPath("rename"), doc);
  const approved = r.commit();
  assert.deepEqual(r.check(r.base, approved), { files: 3, declarations: 1 });
  doc.changes[0].after = "1".repeat(40);
  r.write(recordPath("rename"), doc);
  assert.throws(() => r.check(r.base, r.commit()), /Impact content mismatch/);
});

test("push ranges can join declarations for successive changes to the same grammar file", t => {
  const r = repository(t);
  r.write(parser, "parser two");
  const first = r.commit();
  r.write(recordPath("first"), r.record(r.base, first));
  const firstRecord = r.commit();
  r.write(parser, "parser three");
  const second = r.commit();
  assert.throws(() => r.check(r.base, second), /Missing impact declaration/);
  r.write(recordPath("second"), r.record(firstRecord, second));
  const tip = r.commit();
  assert.deepEqual(r.check(r.base, tip), { files: 1, declarations: 2 });
  r.write(parser, "parser one\n");
  const reverted = r.commit();
  r.write(parser, "parser two");
  r.write(recordPath("replay"), r.record(r.base, first));
  assert.throws(() => r.check(reverted, r.commit()), /Missing impact declaration/);
});

test("a synthetic PR merge accepts a branch declaration when the target independently changes another path", t => {
  const r = repository(t);
  r.git("switch", "-qc", "topic");
  r.write(parser, "parser two\n");
  const modified = r.commit();
  r.write(recordPath("topic"), r.record(r.base, modified));
  r.commit();
  r.git("switch", "-q", "trunk");
  r.write(binder, "independent target branch change");
  const target = r.commit();
  r.git("merge", "--no-ff", "-qm", "synthetic merge", "topic");
  assert.deepEqual(r.check(target, "HEAD"), { files: 1, declarations: 1 });
  assert.throws(() => r.check("not-a-commit", "HEAD"), /rev-parse failed/);
  assert.throws(() => r.check("HEAD", "missing-head"), /rev-parse failed/);
});

test("feature declarations validate every test and each registered assertion against the head revision", t => {
  const r = repository(t, true);
  r.write(parser, "parser two");
  const modified = r.commit();
  const doc = { version: 1, base: r.base, changes: r.changes(r.base, modified), features: [feature] };
  const check = value => { r.write(recordPath("locals"), value); return r.check(r.base, r.commit()); };
  assert.equal(check(doc).files, 1);
  assert.deepEqual(checkChanges(r.root, r.base, "HEAD", "test-refs"), [
    { ...compilerTest, className: "Compiler.Tests.Binding" }, { ...stdioTest, className: "Lsp.Tests.Protocol" },
  ]);
  const excluded = { capability: "rename", reason: "The implicit name has no editable declaration." };
  assert.equal(check({ ...doc, features: [{ ...feature, exceptions: [excluded] }] }).files, 1);
  for (const [change, failure] of [
    [{ id: "absent" }, /Unknown language feature/],
    [{ description: "" }, /Expected an explanation/],
    [{ compilerTests: [{ ...compilerTest, method: "NotATest" }] }, /Unknown or skipped/],
    [{ lspTests: [{ ...stdioTest, file: compilerTest.file }] }, /Invalid test identity/],
    [{ ideAssertions: [{ ...assertion, layer: "editor" }] }, /Unknown registered IDE assertion/],
    [{ ideAssertions: [{ ...assertion, assertion: "unregistered" }] }, /Unknown registered IDE assertion/],
    [{ lspTests: excluded, ideAssertions: excluded }, /positive registered IDE assertion/],
    [{ lspTests: excluded }, /nonempty list/],
    [{ exceptions: [{ capability: "rename", reason: "irrelevant" }] }, /Unreviewed applicability/],
  ]) assert.throws(() => check({ ...doc, features: [{ ...feature, ...change }] }), failure);
  r.write(stdioTest.file, "namespace Lsp.Tests;\npublic class Protocol { [Fact] public void RequestsCompletion() { /* new LspProcessClient(); c.RequestAsync(); */ } }");
  assert.throws(() => check(doc), /Expected a real stdio test/);
  r.write(compilerTest.file, 'namespace Compiler.Tests;\npublic class Binding { public string Example = """[Fact] public void BindsLocal() { }"""; }');
  assert.throws(() => check(doc), /Unknown or skipped/);
});

test("excluded build directories, skipped tests and conditionally compiled test methods cannot supply evidence", t => {
  const r = repository(t);
  r.write(parser, "parser two");
  const modified = r.commit();
  const doc = { version: 1, base: r.base, changes: r.changes(r.base, modified), features: [feature] };
  r.write(recordPath("feature"), doc);
  for (const directory of ["bin", "obj", "CMakeFiles"]) {
    const file = "xenon/tests/Xenon.Compiler.Tests/" + directory + "/Excluded.cs";
    r.write(file, "namespace Compiler.Tests;\npublic class Excluded { [Fact] public void BindsLocal() {} }");
    r.write(recordPath("feature"), { ...doc, features: [{ ...feature, compilerTests: [{ file, method: compilerTest.method }] }] });
    assert.throws(() => r.check(r.base, r.commit()), /Invalid test identity/);
  }
  r.write(recordPath("feature"), doc);
  for (const ref of [compilerTest, stdioTest]) {
    const body = "var client = new LspProcessClient(); await client.RequestAsync();";
    for (const declaration of [
      "#if false\n[Fact] public async Task " + ref.method + "() { " + body + " }\n#endif",
      "[Fact(SkipUnless = nameof(Available))] public async Task " + ref.method + "() { " + body + " }",
    ]) {
      r.write(ref.file, "namespace Test.Assembly;\npublic class Masked {\n" + declaration + "\n}");
      assert.throws(() => r.check(r.base, r.commit()), /Unknown or skipped/);
    }
    r.git("restore", "--source=" + r.base, "--", ref.file);
  }
});

test("a no-impact decision needs reviewable reasoning and fail-closed base and head revisions", t => {
  const r = repository(t);
  r.write(parser, "parser two\n");
  const changed = r.commit();
  const doc = r.record(r.base, changed);
  r.write(recordPath("refactor"), { ...doc, noLanguageBehaviorImpact: "No language behavior impact" });
  assert.throws(() => r.check(r.base, r.commit()), /explanation/);
  r.write(recordPath("refactor"), { ...doc, base: "1".repeat(40) });
  assert.throws(() => r.check(r.base, r.commit()), /rev-parse failed/);
});
