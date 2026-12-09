const text = value => typeof value === "string" && value.trim().length > 0;
const same = (a, b) => a && b && a.uri === b.uri && a.range === b.range;

// Overload and generic completion describe the candidate declaration, while the
// compiler at the use may have already selected a different specialization.
export const callableCoverageRules = {
  taskWorkspaceSymbols: {
    capability: "workspaceSymbols",
    fields: { name: text, namespace: text, resolve: text, reject: text, await: text },
    matches(a, value, site, anchor, context) {
      const roles = ["resolve", "reject", "await"];
      const memberOwner = a.namespace + "." + a.name;
      return anchor.spelling === a.name && anchor.editorKind === "Struct" && Array.isArray(value) &&
        value.some(row => row.name === a.name && row.kind === 23 && row.containerName === a.namespace && same(row.location, site)) &&
        roles.every(role => anchor.facts?.includes("protocol-" + role) && value.some(row =>
          row.name === "operator " + role && row.kind === 6 && row.containerName === memberOwner &&
          same(row.location, context.site(a[role]))));
    },
  },
  declaredCandidates: {
    capability: "completion", cursor: true,
    fields: {
      label: text, selected: text,
      candidates: items => Array.isArray(items) && items.length > 0 && items.every(item =>
        item && text(item.at) && text(item.symbol) && text(item.detail) &&
        Number.isInteger(item.kind) && item.kind >= 1 && item.kind <= 25 &&
        Object.keys(item).length === 4) && new Set(items.map(item => item.detail)).size === items.length,
    },
    matches(a, value, site, anchor, context) {
      if (context.projected || value?.isIncomplete !== false || !Array.isArray(value.items) ||
          anchor.spelling !== a.label || anchor.symbol !== a.selected) return false;
      const candidates = value.items.filter(item => item.label === a.label);
      return candidates.length === a.candidates.length && a.candidates.every(expected => {
        const declaration = context.site(expected.at);
        return context.anchors.some(a => same(a, declaration) && a.spelling === anchor.spelling && a.symbol === expected.symbol) &&
          candidates.some(item => item.kind === expected.kind && item.detail === expected.detail);
      });
    },
  },
};
