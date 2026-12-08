// Contracts are reviewed separately from snapshots. The caller supplies a
// query result and compiler anchors observed in the same fixture run.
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

function containsDocumentSymbol(items, predicate, parent) {
  return any(items, item => predicate(item, parent) || containsDocumentSymbol(item?.children, predicate, item));
}

const rules = {
  compiler: {
    capability: "compiler", fields: { node: text, tokenKind: text, spelling: text },
    optional: { editorKind: text, symbol: text },
    matches: (a, value, site, anchor) => integer(value?.tokenStart) && value.tokenStart === anchor.tokenStart &&
      value.spelling === a.spelling && value.tokenKind === a.tokenKind && any(value.nodes, node => node === a.node) &&
      ["editorKind", "symbol"].every(key => a[key] === undefined || value[key] === a[key]),
  },
  lexical: {
    capability: "lexical", cursor: true, fields: { text, scope: value => text(value) && value !== "source.xenon" },
    matches: (a, value, site, anchor) => anchor.spelling === a.text && value?.text === a.text &&
      any(value.scopes, scope => scope === a.scope),
  },
  token: {
    capability: "tokens", fields: { text, type: text, modifiers: values => strings(values) && new Set(values).size === values.length },
    matches(a, value, site, anchor) {
      const range = /^(\d+):(\d+)\.\.(\d+):(\d+)$/.exec(site.range);
      if (!range || range[1] !== range[3] || anchor.spelling !== a.text) return false;
      const prefix = `${range[1]}:${range[2]}-${range[4]} ${a.text} | `;
      return any(value, item => {
        if (typeof item !== "string" || !item.startsWith(prefix)) return false;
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
      value.items.every(item => text(item?.label) && item.label !== a.label),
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
  hover: {
    capability: "hover", fields: { signature: text },
    matches: (a, value, site, anchor) => value?.range === site.range &&
      describes(a.signature, anchor.symbol ?? anchor.spelling) && typeof value.contents?.value === "string" &&
      value.contents.value.split(/\r?\n/).includes(a.signature),
  },
  location: {
    capability: ["definition", "typeDefinition", "implementation", "references"], fields: { target: text },
    optional: { onlyTarget: value => value === true },
    matches: (a, value, site, anchor, context) => any(value, item => sameSite(item, context.site(a.target))) &&
      (!a.onlyTarget || value.length === 1) &&
      (context.queryAt === a.at || sameSite(site, context.site(a.target))),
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
    optional: { parent: text, childDetails: value => strings(value) && value.length > 0 && new Set(value).size === value.length },
    matches: (a, value, site) => containsDocumentSymbol(value, (item, parent) => item?.name === a.name &&
      item.kind === a.symbolKind && item.detail === a.detail && item.selectionRange === site.range &&
      (a.parent === undefined || parent?.name === a.parent) &&
      (a.childDetails ?? []).every(detail => any(item.children, child => child.detail === detail))),
  },
  workspaceSymbol: {
    capability: "workspaceSymbols", fields: { name: text, symbolKind, container: value => typeof value === "string" },
    matches: (a, value, site) => any(value, item => item?.name === a.name && item.kind === a.symbolKind &&
      item.containerName === a.container && sameSite(item.location, site)),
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
    matches(a, value, site, anchor, context) {
      const endpoint = site.range.split("..")[1];
      const start = context.queryAt && context.site(context.queryAt);
      return start?.uri === site.uri && start.range.split("..")[0] === endpoint &&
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
    for (const key of Object.keys(assertion)) {
      if (!(Object.hasOwn(fields, key) || Object.hasOwn(rule.optional ?? {}, key)))
        throw new Error(`Unknown assertion field ${key} for ${label}/${assertion.id}`);
    }
    for (const [key, validate] of Object.entries({ ...rule.optional, ...fields })) {
      if (Object.hasOwn(rule.optional ?? {}, key) && !Object.hasOwn(assertion, key)) continue;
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
    if (assertion.target) {
      const target = context.site(assertion.target);
      fieldsAtSite.target = [target.uri, target.range];
    }
    if (assertion.modifiers) fieldsAtSite.modifiers = [...assertion.modifiers].sort();
    if (assertion.childDetails) fieldsAtSite.childDetails = [...assertion.childDetails].sort();
    const predicate = JSON.stringify(Object.entries(fieldsAtSite).sort(([a], [b]) => a.localeCompare(b, "en")));
    if (predicates.has(predicate)) throw new Error(`Duplicate assertion predicate ${label}/${id}`);
    predicates.add(predicate);
    context.registerPredicate?.(predicate);
    if (context.actual === undefined || !context.anchors?.length)
      return result("NOT_RUN", "Missing current observation or compiler anchor");
    const anchor = context.anchors.find(candidate => sameSite(candidate, site));
    if (!anchor) return result("FAIL", `No compiler anchor for this feature at ${assertion.at}`);
    if (rule.cursor && assertion.at !== context.queryAt)
      return result("FAIL", `Request site ${context.queryAt} differs from ${assertion.at}`);
    return rule.matches(assertion, context.actual, site, anchor, context)
      ? result("PASS", "Matched")
      : result("FAIL", `Expected ${JSON.stringify(assertion)} at ${site.uri} ${site.range}`);
  });
  const firstIssue = assertions.find(a => a.state === "FAIL") ?? assertions.find(a => a.state === "NOT_RUN");
  return { state: firstIssue?.state ?? "PASS", message: firstIssue?.message, assertions };
}
