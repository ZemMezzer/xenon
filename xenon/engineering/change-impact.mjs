import { spawnSync } from "node:child_process";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { expandLayerBindings } from "./coverage-layers.mjs";

const directory = "xenon/engineering/change-impact/";
const catalog = "xenon/engineering/";
const sensitive = path => path.startsWith("xenon/src/");
const nonempty = value => Array.isArray(value) && value.length > 0;
const regular = path => typeof path === "string" && path.length > 0 &&
  !path.includes("\\") && !path.includes("\0") && !path.split("/").some(p => ["", ".", ".."].includes(p));

function requireThat(ok, message) {
  if (!ok) throw new Error(message);
}

function shape(value, keys, context) {
  requireThat(value && typeof value === "object" && !Array.isArray(value) &&
    Object.keys(value).length === keys.length && keys.every(key => Object.hasOwn(value, key)), "Invalid fields in " + context);
}

function unique(items, key, context) {
  requireThat(nonempty(items), "Expected a nonempty list: " + context);
  requireThat(new Set(items.map(key)).size === items.length, "Duplicate entry: " + context);
}

function git(cwd, args, accepted = [0]) {
  const result = spawnSync("git", ["--no-replace-objects", ...args], { cwd, encoding: "utf8", windowsHide: true,
    maxBuffer: 64 * 1024 * 1024 });
  if (result.error) throw result.error;
  requireThat(accepted.includes(result.status), "git " + args[0] + " failed: " + result.stderr.trim());
  return result;
}

function history(cwd, baseRef, headRef) {
  const root = git(cwd, ["rev-parse", "--show-toplevel"]).stdout.trimEnd();
  const run = (args, accepted) => git(root, args, accepted);
  const commit = ref => {
    requireThat(typeof ref === "string" && ref.length && !ref.startsWith("-"), "Expected a Git revision");
    return run(["rev-parse", "--verify", "--end-of-options", ref + "^{commit}"]).stdout.trim();
  };
  const base = commit(baseRef), head = commit(headRef);
  const ancestors = new Map();
  function ancestor(a, b) {
    const key = a + ":" + b;
    if (!ancestors.has(key)) ancestors.set(key, a === b || run(["merge-base", "--is-ancestor", a, b], [0, 1]).status === 0);
    return ancestors.get(key);
  }
  requireThat(ancestor(base, head), "Impact base must be an ancestor of head");
  const cache = new Map();
  function read(rev, path) {
    requireThat(regular(path), "Invalid Git path: " + path);
    const key = rev + ":" + path;
    if (!cache.has(key)) cache.set(key, run(["cat-file", "blob", key]).stdout);
    return cache.get(key);
  }
  const json = (rev, path) => JSON.parse(read(rev, path).replace(/^\uFEFF/, ""));
  const comparisons = new Map();
  function changes(from, to) {
    const key = from + ":" + to;
    if (!comparisons.has(key)) {
      const raw = run(["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--raw", "--no-abbrev", "-z", from, to, "--"]).stdout;
      const fields = raw.split("\0");
      const result = new Map();
      for (let i = 0; i < fields.length - 1; i += 2) {
        const [,, oldId, newId] = fields[i].split(" ");
        const path = fields[i + 1];
        const oid = id => /^0+$/.test(id) ? null : id;
        result.set(path, { path, before: oid(oldId), after: oid(newId) });
      }
      comparisons.set(key, result);
    }
    return comparisons.get(key);
  }
  const introduced = path => run(["--literal-pathspecs", "log", "-1", "--format=%H", head, "--", path]).stdout.trim();
  function unchangedSinceFork(a, b, path) {
    if (a === b) return true;
    const fork = run(["merge-base", a, b]).stdout.trim();
    return [a, b].every(rev => fork === rev || !run(["--literal-pathspecs", "log", "--format=%H", "-1",
      fork + ".." + rev, "--", path]).stdout.trim());
  }
  return { base, head, commit, ancestor, changes, json, read, introduced, unchangedSinceFork, testRefs: new Map() };
}

const testRoots = { compilerTests: "xenon/tests/Xenon.Compiler.Tests/", lspTests: "xenon/tests/Xenon.LanguageServer.Tests/" };

// Mask comments and literals before identifying a real xUnit declaration. Masking
// preserves offsets and braces, including nested blocks inside the method body.
function identifyTest(source, method) {
  const masked = source.replace(/\/\/[^\r\n]*|\/\*[\s\S]*?\*\/|("{3,})[\s\S]*?\1|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'/g,
    match => match.replace(/[^\r\n]/g, " "));
  let conditional = 0;
  const code = masked.replace(/^[^\r\n]+/gm, line => {
    const directive = /^\s*#\s*(if|elif|else|endif)\b/.exec(line)?.[1];
    if (directive === "if") conditional++;
    const hide = conditional > 0 || directive !== undefined;
    if (directive === "endif") conditional--;
    return hide ? line.replace(/./g, "~") : line;
  });
  const declarations = /((?:\[[^\[\]]*\]\s*)+)public\s+(?:async\s+)?(?:void|Task|ValueTask)\s+(\w+)\s*\([^;{}]*\)\s*(\{|=>)/g;
  const namespaces = [...code.matchAll(/^\s*namespace\s+([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\s*;/gm)];
  if (namespaces.length !== 1) return null;
  const matches = [];
  for (const match of code.matchAll(declarations)) {
    if (match[2] !== method || !/\[\s*(?:Xunit\.)?(?:Fact|Theory)(?:Attribute)?\b/.test(match[1]) || /\b(?:Skip\w*|Explicit)\s*=/.test(match[1])) continue;
    const start = match.index + match[0].length;
    let end = start;
    if (match[3] === "=>") end = code.indexOf(";", start);
    else {
      let depth = 1;
      while (end < code.length && depth) {
        if (code[end] === "{") depth++;
        else if (code[end] === "}") depth--;
        end++;
      }
      if (depth) continue;
    }
    if (end <= start) continue;
    let depth = 0, owner, pending;
    for (const token of code.slice(0, match.index).matchAll(/\bclass\s+([A-Za-z_]\w*)|[{};]/g)) {
      if (token[1] && !depth) pending = token[1];
      else if (token[0] === "{") {
        if (!depth) owner = pending;
        depth++;
      } else if (token[0] === "}") {
        if (!--depth) owner = pending = undefined;
      } else if (!depth) pending = undefined;
    }
    if (depth === 1 && owner)
      matches.push({ className: namespaces[0][1] + "." + owner, body: code.slice(start, end) });
  }
  return matches.length === 1 ? matches[0] : null;
}

function tests(refs, category, repo) {
  unique(refs, ref => ref?.file + ":" + ref?.method, category);
  for (const ref of refs) {
    shape(ref, ["file", "method"], category);
    requireThat(regular(ref.file) && ref.file.startsWith(testRoots[category]) &&
      !ref.file.split("/").some(part => /^(bin|obj|CMakeFiles)$/i.test(part)) &&
      ref.file.endsWith(".cs") && /^[A-Za-z_]\w*$/.test(ref.method), "Invalid test identity in " + category);
    const test = identifyTest(repo.read(repo.head, ref.file), ref.method);
    requireThat(test, "Unknown or skipped xUnit test: " + ref.file + "#" + ref.method);
    const { body, className } = test;
    if (category === "lspTests")
      requireThat(/\bnew\s+LspProcessClient\s*\(/.test(body) && /\.RequestAsync\s*\(/.test(body) ||
        ref.file === testRoots.lspTests + "StdioFixtureTests.cs" && /\bLanguageFixtureTests\.RunWireFixture\s*\(/.test(body),
        "Expected a real stdio test: " + ref.file + "#" + ref.method);
    repo.testRefs.set(ref.file + "#" + ref.method, { ...ref, className });
  }
}

function rationale(value, label) {
  requireThat(typeof value === "string" && value.trim().length >= 24 && value.trim().split(/\s+/).length >= 4 &&
    !/^(?:no language behavio[u]?r impact|n\/a|not applicable|todo|tbd)[.! ]*$/i.test(value.trim()),
    "Expected an explanation for " + label);
}

function exception(value, feature, repo) {
  shape(value, ["capability", "reason"], "applicability exception");
  const approved = repo.json(repo.head, catalog + "language-applicability.json");
  requireThat(typeof value.capability === "string" && typeof value.reason === "string" &&
    feature.notApplicable?.[value.capability] === value.reason &&
    approved[value.reason]?.includes(feature.id + "/" + value.capability), "Unreviewed applicability exception for " + feature.id);
}

// Earlier Git trees also contain downstream clients. A historical tree may
// substantiate only the compiler-owned layer explicitly named in a declaration.
function coreBindings(rows, label) {
  const selected = [];
  for (const row of rows) {
    const layers = (row.layers ?? [row.layer]).filter(layer => ["languageServices", "session", "lsp", "compiler"].includes(layer));
    if (!layers.length) continue;
    const { layer: original, layers: group, ...identity } = row;
    selected.push(layers.length === 1 ? { ...identity, layer: layers[0] } : { ...identity, layers });
  }
  return expandLayerBindings(selected, label);
}

function features(rows, repo) {
  unique(rows, row => row?.id, "features");
  const registry = repo.json(repo.head, catalog + "language-feature-registry.json").features;
  const contracts = coreBindings(repo.json(repo.head, catalog + "language-service-contracts.json"));
  for (const row of rows) {
    shape(row, ["id", "description", "compilerTests", "ideAssertions", "lspTests",
      ...(Object.hasOwn(row, "exceptions") ? ["exceptions"] : [])], "feature impact");
    const feature = registry.find(f => f.id === row.id);
    requireThat(feature, "Unknown language feature: " + row.id);
    const required = coreBindings(feature.requiredAssertions ?? [], "required assertion");
    rationale(row.description, row.id);
    tests(row.compilerTests, "compilerTests", repo);
    if (Object.hasOwn(row, "exceptions")) {
      unique(row.exceptions, value => value?.capability, "operation exceptions");
      for (const value of row.exceptions) exception(value, feature, repo);
    }
    requireThat(Array.isArray(row.ideAssertions), "Expected a positive registered IDE assertion for " + row.id);
    unique(row.ideAssertions, ref => [ref?.capability, ref?.layer, ref?.fixture, ref?.query, ref?.assertion].join("/"), "ideAssertions");
    let positive = false;
    for (const ref of row.ideAssertions) {
      shape(ref, ["capability", "layer", "fixture", "query", "assertion"], "IDE assertion");
      const binds = c => ["capability", "layer", "fixture", "query"].every(k => c[k] === ref[k]);
      const rule = contracts.find(c => c.feature === row.id && binds(c))?.assertions.find(a => a.id === ref.assertion);
      requireThat(!Object.hasOwn(feature.notApplicable ?? {}, ref.capability) &&
        ["languageServices", "session", "lsp"].includes(ref.layer) && rule &&
        required.some(c => binds(c) && c.ids.includes(ref.assertion)),
        "Unknown registered IDE assertion for " + row.id + ": " + JSON.stringify(ref));
      if (typeof rule.kind === "string" && rule.kind !== "forbiddenCompletion") positive = true;
    }
    requireThat(positive, "Expected a positive registered IDE assertion for " + row.id);
    tests(row.lspTests, "lspTests", repo);
  }
}

function validateRecord(repo, path) {
  const record = repo.json(repo.head, path);
  const noImpact = Object.hasOwn(record, "noLanguageBehaviorImpact");
  const historical = Object.hasOwn(record, "revision");
  shape(record, ["version", "base", "changes", ...(historical ? ["revision"] : []),
    noImpact ? "noLanguageBehaviorImpact" : "features"], path);
  const exactCommit = ref => typeof ref === "string" && ref.length === repo.head.length &&
    /^[a-f0-9]+$/.test(ref) && repo.commit(ref) === ref;
  requireThat(record.version === 1 && exactCommit(record.base), "Invalid record base for " + path);
  const declared = repo.introduced(path);
  const end = historical ? record.revision : declared;
  requireThat(!historical || exactCommit(end) && repo.ancestor(end, declared), "Invalid historical revision for " + path);
  requireThat(record.base !== end && repo.ancestor(record.base, end), "Declaration base does not precede its committed version: " + path);
  const diff = repo.changes(record.base, end);
  unique(record.changes, entry => entry?.path, "changes in " + path);
  for (const entry of record.changes) {
    shape(entry, ["path", "before", "after"], path);
    const actual = diff.get(entry.path);
    requireThat(regular(entry.path) && sensitive(entry.path) && actual &&
      entry.before === actual.before && entry.after === actual.after, "Impact content mismatch: " + entry.path + " in " + path);
  }
  if (noImpact) rationale(record.noLanguageBehaviorImpact, path);
  else features(record.features, repo);
  return { ...record, end };
}

export function checkChanges(cwd, base, head, list = false) {
  const repo = history(cwd, base, head);
  const diff = [...repo.changes(repo.base, repo.head).values()];
  const affected = diff.filter(entry => sensitive(entry.path));
  if (list === true) return affected;
  const declarations = diff.filter(entry => entry.path.startsWith(directory) && entry.path.endsWith(".json") && entry.after)
    .map(entry => validateRecord(repo, entry.path));
  for (const file of affected) {
    // A series of declarations can describe successive versions. Advance only
    // across an ancestor edge, with no outstanding file diff before that edge.
    const proven = new Set([repo.base]);
    for (let size = -1; size !== proven.size;) {
      size = proven.size;
      for (const record of declarations) {
        if (proven.has(record.end) || repo.ancestor(record.end, repo.base) || !record.changes.some(entry => entry.path === file.path)) continue;
        if ([...proven].some(rev => repo.unchangedSinceFork(rev, record.base, file.path)))
          proven.add(record.end);
      }
    }
    requireThat([...proven].some(rev => !repo.changes(rev, repo.head).has(file.path)),
      "Missing impact declaration for " + file.path);
  }
  if (list === "test-refs") return [...repo.testRefs.values()];
  return { files: affected.length, declarations: declarations.length };
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const args = process.argv.slice(2);
    const list = args[0] === "--changes" || (args[0] === "--test-refs" ? "test-refs" : false);
    if (list) args.shift();
    requireThat(args.length === 2, "Usage: node change-impact.mjs [--changes|--test-refs] <base> <head>");
    const result = checkChanges(process.cwd(), ...args, list);
    console.log(list ? JSON.stringify(result, null, 2) :
      "Change impact passed for " + result.files + " source paths and " + result.declarations + " declarations.");
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
