// Contracts are reviewed separately from snapshots. The caller supplies a
// query result and compiler anchors observed in the same fixture run.
import { callAndDiagnosticRules } from "./call-and-diagnostic-rules.mjs";
import { checkCompletionItem, excludesCompletion } from "./completion-edits.mjs";
import { projectServiceRules } from "./project-service-rules.mjs";
import { callableCoverageRules } from "./callable-coverage-rules.mjs";
const text = value => typeof value === "string" && value.trim().length > 0;
const integer = value => Number.isSafeInteger(value) && value >= 0;
const enumValue = (value, maximum) => integer(value) && value >= 1 && value <= maximum;
const symbolKind = value => enumValue(value, 26);
const strings = value => Array.isArray(value) && value.every(text);
const sameSite = (a, b) => a != null && b != null && a.uri === b.uri && a.range === b.range;
const any = (items, predicate) => Array.isArray(items) && items.some(predicate);
const exactlyOne = (items, predicate) => Array.isArray(items) && items.length === 1 && predicate(items[0]);
const identity = ["feature", "capability", "layer", "fixture", "query"];
const describes = (signature, symbol) => text(symbol) && (signature === symbol || signature.endsWith(" " + symbol));
const targetList = value => Array.isArray(value) && value.length > 0 && value.every(t => t && text(t.at) &&
  (t.file === undefined || text(t.file)) && Object.keys(t).every(key => key === "at" || key === "file"));

function equalLocations(items, expected) {
  if (!Array.isArray(items) || items.length !== expected.length) return false;
  const keys = items.map(item => JSON.stringify([item?.uri, item?.range]));
  return new Set(keys).size === expected.length && expected.every(site => items.some(item => sameSite(item, site)));
}

function containsDocumentSymbol(items, predicate, parent) {
  return any(items, item => predicate(item, parent) || containsDocumentSymbol(item?.children, predicate, item));
}

// The fixture clients request single-line semantic tokens without overlap support.
function validTokenRanges(tokens) {
  if (!Array.isArray(tokens)) return false;
  let previousLine = -1, previousEnd = 0;
  for (const token of tokens) {
    const range = typeof token === "string" && /^(\d+):(\d+)-(\d+) /.exec(token);
    if (!range) return false;
    const [line, start, end] = range.slice(1).map(Number);
    if (![line, start, end].every(integer) || end <= start ||
        line < previousLine || (line === previousLine && start < previousEnd)) return false;
    previousLine = line;
    previousEnd = end;
  }
  return true;
}

const rules = {
  ...callableCoverageRules,
  ...callAndDiagnosticRules,
  ...projectServiceRules,
  compiler: {
    capability: "compiler", fields: { node: text, tokenKind: text, spelling: text },
    optional: { editorKind: text, symbol: text },
    matches: (a, value, site, anchor) => integer(value?.tokenStart) && value.tokenStart === anchor.tokenStart &&
      value.spelling === a.spelling && value.tokenKind === a.tokenKind && any(value.nodes, node => node === a.node) &&
      ["editorKind", "symbol"].every(key => a[key] === undefined || value[key] === a[key]),
  },
  lexical: {
    capability: "lexical", cursor: true, fields: { text, scope: value => text(value) && value !== "source.xenon" },
    matches: (a, value, site, anchor) => anchor.spelling === a.text && value?.text === a.text && value.start === anchor.offset &&
      any(value.scopes, scope => scope === a.scope),
  },
  token: {
    capability: "tokens", fields: { text, type: text, modifiers: values => strings(values) && new Set(values).size === values.length },
    matches(a, value, site, anchor) {
      const range = /^(\d+):(\d+)\.\.(\d+):(\d+)$/.exec(anchor.range);
      if (!range || range[1] !== range[3] || anchor.spelling !== a.text) return false;
      const prefix = `${range[1]}:${range[2]}-${range[4]} ${a.text} | `;
      const location = `${range[1]}:${range[2]}-${range[4]} `;
      const tokens = Array.isArray(value) ? value.filter(item => typeof item === "string" && item.startsWith(location)) : [];
      return exactlyOne(tokens, item => {
        if (!item.startsWith(prefix)) return false;
        const [type, ...modifiers] = item.slice(prefix.length).split(" ");
        return type === a.type && modifiers.length === a.modifiers.length && a.modifiers.every(m => modifiers.includes(m));
      });
    },
  },
  completion: {
    capability: "completion", cursor: true, fields: { label: text, itemKind: value => enumValue(value, 25), detail: text },
    matches: (a, value, site, anchor) => (anchor.symbol
      ? a.detail === anchor.symbol || a.detail.startsWith(anchor.symbol + " · ")
      : a.label === anchor.spelling) && any(value?.items ?? value, item =>
        item?.label === a.label && item.kind === a.itemKind && item.detail === a.detail),
  },
  forbiddenCompletion: {
    capability: "completion", cursor: true, fields: { label: text },
    matches: (a, value, site, anchor, context) => context.projected === false &&
      value?.isIncomplete === false && Array.isArray(value.items) &&
      excludesCompletion(context.source, site.offset, value.items, value.itemDefaults, a.label),
  },
  suppressedOrdinaryCompletion: {
    capability: "completion", cursor: true, completionCaret: true, fields: { target: text, local: text, tokenKind: text },
    matches(a, value, site, anchor, context) {
      const visible = context.site(a.target);
      // This string-literal fixture yields a completely empty list in the
      // isolated editor host as well. Do not drop snippet-shaped leaks here.
      return context.projected === false && value?.isIncomplete === false && Array.isArray(value.items) &&
        value.items.length === 0 && anchor.completionContext?.isSuppressed === true && anchor.tokenKind === a.tokenKind &&
        text(anchor.spelling) && anchor.tokenStart < site.offset && site.offset < anchor.tokenStart + anchor.spelling.length &&
        Array.isArray(anchor.completionContext.visibleLocals) && context.anchors.some(other =>
          sameSite(other, visible) && other.editorKind === "LocalVariable" && other.symbol === a.local &&
          anchor.completionContext.visibleLocals.some(local => local.signature === other.symbol &&
            local.declarationStart === other.tokenStart && local.declarationLength === other.spelling.length));
    },
  },
  typedLocalCompletion: {
    capability: "completion", cursor: true, fields: { label: text, detail: text },
    matches: (a, value, site, anchor, context) => context.layer === "languageServices" &&
      anchor.editorKind === "LocalVariable" && anchor.spelling === a.label && anchor.symbol === a.detail &&
      any(value?.items, item => item?.kind === "LocalVariable" && item.label === a.label && item.detail === a.detail),
  },
  returnOperandKeyword: {
    capability: "completion", cursor: true, fields: { label: text, detail: text },
    matches: (a, value, site, anchor, context) => anchor.nodes?.includes("ReturnStatement") &&
      any(value?.items, item => item?.label === a.label && item.detail === a.detail &&
        item.kind === (context.layer === "languageServices" ? "Keyword" : 14)),
  },
  constructorInitializerKeywords: {
    capability: "completion", cursor: true, fields: { selected: text },
    matches(a, value, site, anchor, context) {
      if (anchor.tokenKind !== "ThisKeyword" || anchor.symbol !== a.selected ||
          !anchor.nodes?.includes("ConstructorDeclaration") || context.projected !== false ||
          value?.isIncomplete !== false || !Array.isArray(value.items)) return false;
      const semanticItems = value.items.filter(item =>
        !(context.layer === "editor" && item?.kind === 15 && item.insertTextFormat === 2));
      return semanticItems.length === 2 && ["this", "base"].every(name =>
        semanticItems.some(item => item?.kind === 14 && item.label === name && item.detail === "keyword"));
    },
  },
  protocolMemberList: {
    capability: "completion", cursor: true,
    fields: { ownerSignature: text, hiddenNames: value => strings(value) && value.length > 0 && new Set(value).size === value.length,
      fields: value => strings(value) && value.length > 0 && new Set(value).size === value.length },
    matches(a, value, site, anchor, context) {
      if (!anchor.facts?.includes("owner-member:" + a.ownerSignature) || anchor.editorKind !== "Field" ||
          !a.fields.includes(anchor.symbol) || context.projected !== false || value?.isIncomplete !== false ||
          !Array.isArray(value.items) || value.items.some(item => a.hiddenNames.includes(item?.label))) return false;
      // VS Code independently contributes user and extension snippets alongside semantic candidates.
      const members = value.items.filter(item => !(context.layer === "editor" && item?.kind === 15 && item.insertTextFormat === 2));
      return members.length === a.fields.length && a.fields.every(field => members.some(item => item?.kind === 5 &&
        item.detail === field + " · field" && field.slice(field.lastIndexOf(" ") + 1) === item.label));
    },
  },
  hover: {
    capability: "hover", fields: { signature: text },
    matches: (a, value, site, anchor) => value?.range === site.range &&
      describes(a.signature, anchor.symbol ?? anchor.spelling) && typeof value.contents?.value === "string" &&
      value.contents.value.split(/\r?\n/).includes(a.signature),
  },
  hoverDisplay: {
    capability: "hover", cursor: true,
    fields: { spelling: text, lines: value => strings(value) && value.length > 0 },
    optional: { documentation: text },
    matches(a, value, site, anchor) {
      if (anchor.spelling !== a.spelling || value?.range !== anchor.range ||
          value.contents?.kind !== "markdown" || !text(value.contents.value)) return false;
      const lines = value.contents.value.replaceAll("\r\n", "\n").trim().split("\n");
      const end = lines.indexOf("```", 1);
      return lines[0] === "```xenon" && end === a.lines.length + 1 &&
        a.lines.every((line, index) => lines[index + 1] === line) &&
        (!a.documentation || lines.slice(end + 1).includes(a.documentation));
    },
  },
  location: {
    capability: ["definition", "typeDefinition", "implementation", "references"], fields: { target: text },
    optional: { onlyTarget: value => value === true },
    matches: (a, value, site, anchor, context) => any(value, item => sameSite(item, context.site(a.target))) &&
      (!a.onlyTarget || value.length === 1) &&
      (context.queryAt === a.at || sameSite(site, context.site(a.target))),
  },
  locationSet: {
    capability: ["definition", "typeDefinition", "implementation", "references"], cursor: true, tokenOffset: true,
    fields: { targets: targetList },
    matches: (a, value, site, anchor, context) => equalLocations(value, a.targets.map(t => context.site(t.at, t.file))),
  },
  renameEdits: {
    capability: "rename", cursor: true, tokenOffset: true, fields: { targets: targetList, newText: text },
    matches(a, value, site, anchor, context) {
      if (!value?.changes || Object.keys(value).some(k => k !== "changes")) return false;
      const edits = [];
      for (const [uri, changes] of Object.entries(value.changes)) {
        if (!Array.isArray(changes) || !changes.length || changes.some(edit => edit?.newText !== a.newText)) return false;
        edits.push(...changes.map(edit => ({ uri, range: edit.range })));
      }
      return equalLocations(edits, a.targets.map(t => context.site(t.at, t.file)));
    },
  },
  rename: {
    capability: "rename", fields: { target: text, newText: text },
    matches(a, value, site, anchor, context) {
      const target = context.site(a.target);
      return target && (context.queryAt === a.at || sameSite(site, target)) &&
        any(value?.changes?.[target.uri], edit => edit?.range === target.range && edit.newText === a.newText);
    },
  },
  renameRejected: {
    capability: "rename", cursor: true, fields: { message: text },
    matches: (a, value) => value?.error === -32602 && value.message === a.message,
  },
  typedRenameRejected: {
    capability: "rename", cursor: true, tokenOffset: true, fields: { message: text, symbol: text },
    matches: (a, value, site, anchor, context) => context.layer === "languageServices" &&
      anchor.symbol === a.symbol && value?.exception === "RenameException" && value.message === a.message,
  },
  wireRenameRejected: {
    capability: "rename", cursor: true, tokenOffset: true, fields: { message: text, symbol: text },
    matches: (a, value, site, anchor, context) => context.layer === "lsp" && anchor.symbol === a.symbol &&
      value?.wireError?.code === -32602 && value.wireError.message === a.message,
  },
  editorRenameRejected: {
    capability: "rename", cursor: true, tokenOffset: true, fields: { message: text, symbol: text },
    matches: (a, value, site, anchor, context) => context.layer === "editor" &&
      anchor.symbol === a.symbol && value?.editorError === a.message,
  },
  receiverCompletion: {
    capability: "completion", cursor: true,
    fields: { label: text, receiver: value => text(value) && value.startsWith("this "),
      signature: text, itemKind: value => enumValue(value, 25) },
    matches(a, value, site, anchor, context) {
      const opening = a.signature.indexOf("(");
      if (opening < 0 || !a.signature.endsWith(")")) return false;
      const remaining = a.signature.slice(opening + 1, -1);
      const full = a.signature.slice(0, opening + 1) + a.receiver + (remaining ? ", " + remaining : "") + ")";
      return context.projected === false && value?.isIncomplete === false && anchor.symbol === full &&
        anchor.spelling === a.label && any(value.items, item => item?.label === a.label &&
          item.kind === a.itemKind && item.detail === a.signature + " · method");
    },
  },
  signature: {
    capability: "signatureHelp", cursor: true, fields: { label: text, parameter: integer, parameters: strings },
    matches(a, value, site, anchor) {
      if (!integer(value?.activeSignature) || !describes(a.label, anchor.symbol)) return false;
      const selected = value?.signatures?.[value.activeSignature];
      return selected?.label === a.label && value.activeParameter === a.parameter &&
        Array.isArray(selected.parameters) && selected.parameters.length === a.parameters.length &&
        selected.parameters.every((p, i) => p.label === a.parameters[i]);
    },
  },
  diagnostic: {
    capability: "diagnostics", fields: { code: text, message: text, severity: value => enumValue(value, 4) },
    matches: (a, value, site) => any(value, item => item?.code === a.code && item.message === a.message &&
      item.severity === a.severity && item.range === site.range),
  },
  documentSymbol: {
    capability: "documentSymbols", fields: { name: text, symbolKind, detail: text },
    optional: { parent: text, topLevel: value => value === true,
      childDetails: value => strings(value) && value.length > 0 && new Set(value).size === value.length },
    matches: (a, value, site) => containsDocumentSymbol(value, (item, parent) => item?.name === a.name &&
      item.kind === a.symbolKind && item.detail === a.detail && item.selectionRange === site.range &&
      (a.parent === undefined || parent?.name === a.parent) &&
      (!a.topLevel || !parent) &&
      (a.childDetails ?? []).every(detail => any(item.children, child => child.detail === detail))),
  },
  aliasCompletion: {
    capability: "completion", cursor: true, fields: { name: text, resolved: text, detail: text, itemKind: value => enumValue(value, 25) },
    matches: (a, value, site, anchor) => anchor.spelling === a.name && anchor.symbol === a.resolved &&
      any(value?.items, item => item?.label === a.name && item.kind === a.itemKind && item.detail === a.detail),
  },
  bindingCompletion: {
    capability: "completion", cursor: true, fields: { name: text, signature: text },
    matches: (a, value, site, anchor, context) => context.projected === false && value?.isIncomplete === false &&
      anchor.spelling === a.name && anchor.symbol === a.signature && anchor.editorKind === "LocalVariable" &&
      Array.isArray(value.items) && exactlyOne(value.items.filter(item => item?.label === a.name),
        item => item.kind === 6 && item.detail === a.signature + " · local"),
  },
  workspaceSymbol: {
    capability: "workspaceSymbols", fields: { name: text, symbolKind, container: value => typeof value === "string" },
    optional: { resultCount: value => integer(value) && value > 0 },
    matches: (a, value, site) => (a.resultCount === undefined || value?.length === a.resultCount) &&
      any(value, item => item?.name === a.name && item.kind === a.symbolKind &&
      item.containerName === a.container && sameSite(item.location, site)),
  },
  unresolvedWorkspaceSymbol: {
    capability: "workspaceSymbols", fields: { name: text, code: text, node: text },
    matches: (a, value, site, anchor, context) => context.querySearch === a.name && anchor.spelling === a.name && anchor.nodes?.includes(a.node) &&
      anchor.diagnostics?.includes(a.code) && !anchor.symbol && Array.isArray(value) && value.length === 0,
  },
  inlayHint: {
    capability: "inlayHints", fields: { type: text },
    matches: (a, value, site) => integer(site.offset) && any(value, item => item?.position === site.offset && item.type === a.type),
  },
  inferredLocalHint: {
    capability: "inlayHints", fields: { type: text },
    matches: (a, value, site, anchor) => anchor.editorKind === "LocalVariable" &&
      anchor.symbol === a.type + " " + anchor.spelling && integer(site.offset) && exactlyOne(value,
        item => item?.position === site.offset + anchor.spelling.length && item.type === a.type),
  },
  inferredProtocolHint: {
    capability: "inlayHints", fields: { type: text },
    optional: { initializer: text, expressionKind: text, sourceSymbol: text },
    matches(a, value, site, anchor, context) {
      const endpoint = site.range.split("..")[1];
      const start = context.queryAt && context.site(context.queryAt);
      return start?.uri === site.uri && start.range.split("..")[0] === endpoint &&
        (!a.initializer || anchor.initializer?.text === a.initializer) &&
        (!a.expressionKind || anchor.initializer?.kind === a.expressionKind) &&
        (!a.sourceSymbol || anchor.initializer?.symbol === a.sourceSymbol) &&
        anchor.editorKind === "LocalVariable" && anchor.symbol === a.type + " " + anchor.spelling &&
        exactlyOne(value, item => item?.position === endpoint && item.kind === 1 && item.label === ": " + a.type);
    },
  },
};

export function checkContract(contract, context) {
  for (const key of identity) {
    if (!text(contract[key]) || contract[key] !== context[key])
      throw new Error(`Contract ${key} mismatch: ${contract[key]} vs ${context[key]}`);
  }
  const label = identity.map(key => contract[key]).join("/");
  if (!Array.isArray(contract.assertions) || !contract.assertions.length) throw new Error(`No assertions for ${label}`);
  const seen = new Set();
  const predicates = new Set();
  const assertions = contract.assertions.map(assertion => {
    const rule = Object.hasOwn(rules, assertion.kind) && rules[assertion.kind];
    if (!rule || ![rule.capability].flat().includes(contract.capability))
      throw new Error(`Invalid assertion kind ${assertion.kind} for ${label}`);
    const fields = { id: text, kind: text, at: text, ...rule.fields };
    const options = { ...rule.optional };
    if (contract.capability === "completion" && assertion.kind !== "forbiddenCompletion" &&
        ("label" in rule.fields || "name" in rule.fields)) Object.assign(options, { insertText: text, filterText: text, sortText: text });
    for (const key of Object.keys(assertion)) {
      if (!(Object.hasOwn(fields, key) || Object.hasOwn(options, key)))
        throw new Error(`Unknown assertion field ${key} for ${label}/${assertion.id}`);
    }
    for (const [key, validate] of Object.entries({ ...options, ...fields })) {
      if (Object.hasOwn(options, key) && !Object.hasOwn(assertion, key)) continue;
      if (!validate(assertion[key])) throw new Error(`Invalid assertion ${key} for ${label}/${assertion.id}`);
    }
    if (seen.has(assertion.id)) throw new Error(`Duplicate assertion ${label}/${assertion.id}`);
    seen.add(assertion.id);
    if (assertion.kind === "forbiddenCompletion" && !contract.assertions.some(other =>
      ["completion", "typedLocalCompletion"].includes(other.kind) && other.at === assertion.at))
      throw new Error(`Forbidden completion needs a positive assertion at the same site: ${label}/${assertion.id}`);
    const result = (state, detail) => ({ id: assertion.id, state, message: `${label}/${assertion.id}: ${detail}` });
    const site = context.site(assertion.at);
    if (!text(site?.range) || !text(site?.uri)) throw new Error(`Unknown source marker ${assertion.at} for ${label}`);
    if (assertion.target && !context.site(assertion.target))
      throw new Error(`Unknown target marker ${assertion.target} for ${label}`);
    const { id, ...fieldsAtSite } = assertion;
    fieldsAtSite.at = [site.uri, site.range];
    for (const field of ["target", "symptom", "cursor"]) {
      if (!assertion[field]) continue;
      const marker = context.site(assertion[field]);
      if (!text(marker?.uri) || !text(marker.range)) throw new Error(`Unknown ${field} in ${label}/${id}`);
      fieldsAtSite[field] = [marker.uri, marker.range];
    }
    if (assertion.targets) {
      const sites = assertion.targets.map(t => context.site(t.at, t.file));
      if (sites.some(target => !text(target?.uri) || !text(target?.range)) || !equalLocations(sites, sites))
        throw new Error(`Invalid or duplicate expected locations in ${label}/${id}`);
      fieldsAtSite.targets = sites.map(t => JSON.stringify([t.uri, t.range])).sort();
    }
    if (assertion.modifiers) fieldsAtSite.modifiers = [...assertion.modifiers].sort();
    if (assertion.childDetails) fieldsAtSite.childDetails = [...assertion.childDetails].sort();
    const predicate = JSON.stringify(Object.entries(fieldsAtSite).sort(([a], [b]) => a.localeCompare(b, "en")));
    if (predicates.has(predicate)) throw new Error(`Duplicate assertion predicate ${label}/${id}`);
    predicates.add(predicate);
    context.registerPredicate?.(predicate);
    if (context.actual === undefined || !context.anchors?.length)
      return result("NOT_RUN", "Missing current observation or compiler anchor");
    if (contract.capability === "tokens" && !validTokenRanges(context.actual))
      return result("FAIL", "Invalid, out-of-order or overlapping semantic token ranges");
    // The compiler supplies the full lexical range, including punctuation and
    // suffixes that a point marker alone cannot delimit.
    const anchor = context.anchors.find(candidate => rule.completionCaret
      ? candidate.uri === site.uri && candidate.completionContext?.offset === site.offset
      : (rule.tokenOffset || ["lexical", "token", "hoverDisplay"].includes(assertion.kind))
      ? candidate.uri === site.uri && integer(candidate.offset) && candidate.offset === site.offset
      : sameSite(candidate, site));
    if (!anchor) return result("FAIL", `No compiler anchor for this feature at ${assertion.at}`);
    if (rule.cursor && assertion.at !== context.queryAt)
      return result("FAIL", `Request site ${context.queryAt} differs from ${assertion.at}`);
    let value = context.actual;
    if (contract.capability === "completion") {
      const list = Array.isArray(value) ? value : value?.items;
      if (!Array.isArray(list)) return result("FAIL", "Expected a completion item list");
      const semantic = context.layer === "editor" && !rule.completionCaret ? list.filter(item =>
        !(item?.kind === 15 && item.insertTextFormat === 2)) : list;
      value = Array.isArray(value) ? semantic : { ...value, items: semantic };
      if (assertion.kind !== "forbiddenCompletion" && !rule.completionCaret) {
        const labels = assertion.kind === "protocolMemberList" ? assertion.fields.map(field => field.slice(field.lastIndexOf(" ") + 1))
          : assertion.kind === "constructorInitializerKeywords" ? ["this", "base"] : [assertion.label ?? assertion.name];
        for (const label of labels) {
          const candidates = semantic.filter(item => item?.label === label);
          if (!candidates.length || !candidates.every(item => checkCompletionItem(
            context.source, site.offset, item, value.itemDefaults, { ...assertion, label })))
            return result("FAIL", `Invalid completion behavior for ${label} at ${site.uri} ${site.range}`);
        }
      }
    }
    return rule.matches(assertion, value, site, anchor, context)
      ? result("PASS", "Matched")
      : result("FAIL", `Expected ${JSON.stringify(assertion)} at ${site.uri} ${site.range}`);
  });
  const firstIssue = assertions.find(a => a.state === "FAIL") ?? assertions.find(a => a.state === "NOT_RUN");
  return { state: firstIssue?.state ?? "PASS", message: firstIssue?.message, assertions };
}
