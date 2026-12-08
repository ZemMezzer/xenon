const text = value => typeof value === "string" && value.trim().length > 0;
const index = value => Number.isSafeInteger(value) && value >= 0;

function containsRange(outer, inner) {
  const coordinates = range => typeof range === "string" && /^(\d+):(\d+)\.\.(\d+):(\d+)$/.exec(range)?.slice(1).map(Number);
  const a = coordinates(outer), b = coordinates(inner);
  if (!a || !b) return false;
  const before = (l, c, line, column) => l < line || l === line && c <= column;
  return before(a[0], a[1], b[0], b[1]) && before(b[2], b[3], a[2], a[3]);
}

export const callAndDiagnosticRules = {
  syntheticRenameRejected: {
    capability: "rename", cursor: true, fields: { message: text },
    matches(a, actual, site, anchor, context) {
      if (!anchor.facts?.includes("synthetic-member")) return false;
      if (context.layer === "editor") return actual?.editorError === a.message;
      if (context.layer === "languageServices") return actual?.exception === "RenameException" && actual.message === a.message;
      if (context.layer === "lsp") return actual?.wireError?.code === -32602 && actual.wireError.message === a.message;
      return context.layer === "session" && actual?.error === -32602 && actual.message === a.message;
    },
  },
  readonlyOwnerHint: {
    capability: "inlayHints",
    fields: { type: text },
    matches(a, actual, site, anchor, context) {
      const start = context.queryAt && context.site(context.queryAt);
      const endpoint = site.range.split("..")[1];
      return anchor.editorKind === "LocalVariable" && anchor.symbol === a.type + " readonly " + anchor.spelling &&
        start?.uri === site.uri && start.range.split("..")[0] === endpoint && Array.isArray(actual) &&
        actual.length === 1 && actual[0]?.position === endpoint && actual[0].kind === 1 && actual[0].label === ": " + a.type;
    },
  },
  literalDelimiter: {
    capability: "lexical", cursor: true, tokenOffset: true,
    fields: { quote: value => value === "'" || value === '"', scope: value => text(value) && value !== "source.xenon" },
    matches(a, actual, site, anchor) {
      const kind = a.quote === "'" ? "CharacterLiteralToken" : "StringLiteralToken";
      return anchor.tokenKind === kind && anchor.spelling.startsWith(a.quote) && anchor.spelling.endsWith(a.quote) &&
        actual?.text === a.quote && actual.start === anchor.offset && actual.scopes?.includes(a.scope);
    },
  },
  callSignature: {
    capability: "signatureHelp",
    fields: { cursor: text, label: text, parameter: index, parameters: value => Array.isArray(value) && value.every(text) },
    optional: { boundReceiver: value => text(value) && value.startsWith("this "), indirectCallable: value => value === true,
      documentation: text, activeParameterDocumentation: text },
    matches(a, actual, site, anchor, context) {
      const cursor = context.site(a.cursor);
      const span = anchor.callArguments;
      const open = a.label.indexOf("(");
      const symbol = a.boundReceiver === undefined ? a.label : open < 0 ? undefined :
        a.label.slice(0, open + 1) + a.boundReceiver + (a.parameters.length ? ", " : "") + a.label.slice(open + 1);
      const bound = a.indirectCallable ? a.boundReceiver === undefined && a.label.startsWith("function ") &&
        ["Parameter", "LocalVariable", "Field"].includes(anchor.editorKind) && anchor.symbol === a.label + " " + anchor.spelling :
        symbol && (symbol === anchor.symbol || (a.boundReceiver === undefined && anchor.intrinsicForms?.includes(symbol)));
      if (context.queryAt !== a.cursor || site.uri !== cursor.uri || !index(span?.start) || !index(span?.end) ||
          anchor.nestedArguments?.some(child => child.start <= cursor.offset && cursor.offset <= child.end) ||
          span.start > cursor.offset || cursor.offset > span.end || !anchor.nodes?.some(node =>
            ["CallExpression", "IndexExpression", "FreeExpression", "TypeLayoutExpression", "CastExpression",
              "ConstructorDeclaration", "NewExpression", "StructPositionalConstructionExpression"].includes(node)) ||
          !bound ||
          !index(actual?.activeSignature) || actual.activeParameter !== a.parameter) return false;
      const selected = actual.signatures?.[actual.activeSignature];
      const prose = doc => typeof doc === "string" ? doc : doc?.value;
      if (a.documentation && (anchor.documentedSummary !== a.documentation || prose(selected?.documentation) !== a.documentation)) return false;
      if (a.activeParameterDocumentation && prose(selected?.parameters?.[a.parameter]?.documentation) !== a.activeParameterDocumentation) return false;
      return selected?.label === a.label && Array.isArray(selected.parameters) &&
        selected.parameters.length === a.parameters.length && selected.parameters.every((p, i) => p.label === a.parameters[i]);
    },
  },
  diagnosticAtConstruct: {
    capability: "diagnostics", tokenOffset: true,
    fields: { symptom: text, code: text, severity: value => index(value) && value >= 1 && value <= 4, message: text },
    optional: { receiverType: text },
    matches(a, actual, site, anchor, context) {
      const symptom = context.site(a.symptom);
      return site.uri === symptom.uri && containsRange(anchor.range, symptom.range) &&
        (a.receiverType === undefined || anchor.receiverType === a.receiverType) &&
        anchor.diagnostics?.includes(a.code) && Array.isArray(actual) &&
        actual.some(diagnostic => diagnostic?.code === a.code && diagnostic.severity === a.severity &&
          diagnostic.message === a.message && diagnostic.range === symptom.range &&
          (diagnostic.uri === undefined || diagnostic.uri === symptom.uri));
    },
  },
};
