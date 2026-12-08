export const layers = ["compiler", "lexical", "languageServices", "session", "lsp", "editor"];

export function acceptsLayer(capability, layer) {
  if (capability === "compiler" || capability === "lexical") return layer === capability;
  return ["languageServices", "session", "lsp", "editor"].includes(layer);
}

export function layerObservation(layer, method, fixture, query, managed, lexical, external) {
  if (layer === "lexical") return lexical[fixture + "#" + query];
  if (layer === "lsp" || layer === "editor") return external[layer]?.[fixture]?.[query];
  // Keep this mapping aligned with LanguageFixtureTests' request dispatch.
  // Only methods which actually invoke the typed API belong to languageServices.
  const direct = method === "inlayHints" || method === "directDocumentSymbols" || method === "directCompletion";
  const producer = method === "compiler" ? "compiler" : direct ? "languageServices" : "session";
  return method !== "textmate" && layer === producer ? managed[fixture]?.[query] : undefined;
}

function notApplicable(reason) {
  return { requirement: "NOT_APPLICABLE", state: "NOT_APPLICABLE", reason };
}

export function applyLayers(cells, combinedState) {
  const semantics = combinedState(cells.compiler.evidence);
  for (const [capability, cell] of Object.entries(cells)) {
    cell.layers = {};
    const required = [];
    for (const layer of layers) {
      if (cell.requirement === "NOT_APPLICABLE") {
        cell.layers[layer] = notApplicable(cell.reason);
        continue;
      }
      if (layer === "compiler" && capability !== "compiler" && capability !== "lexical") {
        cell.layers.compiler = { requirement: "Required", state: semantics, prerequisite: "compiler" };
        required.push(cell.layers.compiler);
        continue;
      }
      if (!acceptsLayer(capability, layer)) {
        const reason = capability === "compiler" ? "Compiler semantics are checked directly against compiler observations." :
          capability === "lexical" ? "TextMate scopes are produced by the lexical tokenizer." :
          "TextMate does not execute this semantic editor operation.";
        cell.layers[layer] = notApplicable(reason);
        continue;
      }
      const evidence = cell.evidence.filter(item => item.layer === layer);
      const optional = layer === "session";
      const result = { requirement: optional ? "Optional" : "Required", state: combinedState(evidence) };
      if (optional) result.reason = "A direct session check exercises dispatch without transport or editor integration.";
      cell.layers[layer] = result;
      if (!optional || evidence.length) required.push(result);
    }
    if (cell.requirement !== "NOT_APPLICABLE") cell.state = combinedState(required);
  }
}
