const text = value => typeof value === "string" && value.trim().length > 0;
const prose = documentation => typeof documentation === "string" ? documentation : documentation?.value;

export const projectServiceRules = {
  conditionalWorkspace: {
    capability: "workspaceSymbols", fields: { name: text, excluded: text, container: text },
    matches(a, value, site, anchor, context) {
      return context.querySearch === "" && anchor.spelling === a.name && anchor.trivia?.kind === "directive" && Array.isArray(value) &&
        value.some(item => item?.name === a.name && item.kind === 23 && item.containerName === a.container &&
          item.location?.uri === site.uri && item.location?.range === site.range) &&
        !value.some(item => item?.name === a.excluded && item.containerName === a.container);
    },
  },
  lexicalTrivia: {
    capability: "lexical", fields: { marker: text, text, scope: scope => text(scope) && scope !== "source.xenon", trivia: kind => ["documentation", "directive"].includes(kind) },
    matches(a, value, site, anchor, context) {
      const marker = context.site(a.marker);
      return context.queryAt === a.marker && site.uri === marker.uri && anchor.trivia?.start === marker.offset &&
        anchor.trivia.kind === a.trivia && anchor.trivia.spelling.startsWith(a.text) &&
        value?.text === a.text && value.start === marker.offset && value.scopes?.includes(a.scope);
    },
  },
  directiveToken: {
    capability: "tokens", fields: { marker: text, spelling: text },
    matches(a, value, site, anchor, context) {
      const marker = context.site(a.marker);
      if (marker.uri !== site.uri || anchor.trivia?.kind !== "directive" || anchor.trivia.start !== marker.offset ||
          anchor.trivia.spelling !== a.spelling) return false;
      const [line, column] = marker.range.split("..")[0].split(":").map(Number);
      const wanted = `${line}:${column}-${column + a.spelling.length} ${a.spelling} | macro`;
      return Array.isArray(value) && value.includes(wanted);
    },
  },
  documentedCompletion: {
    capability: "completion", cursor: true, fields: { label: text, detail: text, summary: text },
    matches(a, value, site, anchor) {
      const items = value?.items ?? value;
      return anchor.documentedSummary === a.summary && anchor.spelling === a.label && a.detail === anchor.symbol + " · function" &&
        Array.isArray(items) && items.some(item => item?.label === a.label && item.kind === 3 && item.detail === a.detail &&
          prose(item.documentation) === a.summary);
    },
  },
  documentedRecovery: {
    capability: "diagnostics", fields: { summary: text },
    matches(a, value, site, anchor) {
      return anchor.documentedSummary === a.summary && Array.isArray(anchor.diagnostics) && !anchor.diagnostics.length &&
        Array.isArray(value) && !value.length;
    },
  },
  stableRenameRefusal: {
    capability: "rename", cursor: true, fields: { origin: kind => ["namespace", "xelib"].includes(kind), message: text },
    matches(a, actual, site, anchor, context) {
      if (a.origin === "namespace" ? anchor.editorKind !== "Namespace" : !anchor.facts?.some(fact => fact.startsWith("xelib:"))) return false;
      if (context.layer === "editor") return actual?.editorError === a.message;
      if (context.layer === "languageServices") return actual?.exception === "RenameException" && actual.message === a.message;
      if (context.layer === "lsp") return actual?.wireError?.code === -32602 && actual.wireError.message === a.message;
      return context.layer === "session" && actual?.error === -32602 && actual.message === a.message;
    },
  },
};
