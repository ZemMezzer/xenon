export const layers = ["compiler", "languageServices", "session", "lsp"];

export function acceptsLayer(capability, layer) {
  if (capability === "compiler") return layer === capability;
  return ["languageServices", "session", "lsp"].includes(layer);
}

// A group shares reviewed expectations. Each expanded binding still requires
// an independent observation from its own layer.
export function expandLayerBindings(rows, label = "contract", accepts = acceptsLayer) {
  if (!Array.isArray(rows)) throw new Error("Expected an array of " + label + "s");
  const seen = new Set();
  const result = [];
  for (const row of rows) {
    if (!row || typeof row !== "object" || Array.isArray(row)) throw new Error("Invalid " + label);
    const grouped = Object.hasOwn(row, "layers");
    if (grouped && (Object.hasOwn(row, "layer") || !Array.isArray(row.layers) || row.layers.length < 2))
      throw new Error("Invalid layer group for " + label);
    for (const layer of grouped ? row.layers : [row.layer]) {
      if (!accepts(row.capability, layer)) throw new Error("Invalid " + label + " binding: " + layer);
      const identity = JSON.stringify([label === "contract" ? row.feature : undefined, row.capability, row.fixture, row.query, layer]);
      if (seen.has(identity)) throw new Error("Duplicate " + label + ": " + identity);
      seen.add(identity);
      if (grouped) {
        const binding = structuredClone(row);
        delete binding.layers;
        binding.layer = layer;
        result.push(binding);
      } else result.push(row);
    }
  }
  return result;
}

export function layerObservation(layer, method, fixture, query, managed, external, separateDirect = false) {
  if (layer === "languageServices" && separateDirect) return external.languageServices?.[fixture]?.[query];
  if (layer === "lsp") return external[layer]?.[fixture]?.[query];
  // Keep this mapping aligned with LanguageFixtureTests' request dispatch.
  // Only methods which actually invoke the typed API belong to languageServices.
  const direct = method === "inlayHints" || method === "directDocumentSymbols" || method === "directCompletion";
  const producer = method === "compiler" ? "compiler" : direct ? "languageServices" : "session";
  return layer === producer ? managed[fixture]?.[query] : undefined;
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
      if (layer === "compiler" && capability !== "compiler") {
        cell.layers.compiler = { requirement: "Required", state: semantics, prerequisite: "compiler" };
        required.push(cell.layers.compiler);
        continue;
      }
      if (!acceptsLayer(capability, layer)) {
        const reason = capability === "compiler" ? "Compiler semantics are checked directly against compiler observations." :
          "This layer does not execute this semantic operation.";
        cell.layers[layer] = notApplicable(reason);
        continue;
      }
      const evidence = cell.evidence.filter(item => item.layer === layer);
      const optional = layer === "session";
      const result = { requirement: optional ? "Optional" : "Required", state: combinedState(evidence) };
      if (optional) result.reason = "A direct session check exercises dispatch without transport.";
      cell.layers[layer] = result;
      if (!optional || evidence.length) required.push(result);
    }
    if (cell.requirement !== "NOT_APPLICABLE") cell.state = combinedState(required);
  }
}
