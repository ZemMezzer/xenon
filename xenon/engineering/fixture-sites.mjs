// Fixture offsets and LSP character positions both count UTF-16 code units.
function coordinate(source, offset) {
  let line = 0;
  let start = 0;
  for (const match of source.matchAll(/\r\n|\r|\n/g)) {
    if (offset < match.index) break;
    if (offset < match.index + match[0].length) return `${line}:${match.index - start}`;
    start = match.index + match[0].length;
    line++;
  }
  return `${line}:${offset - start}`;
}

function parseFile(marked, uri) {
  if (typeof marked !== "string") throw new Error("Invalid source for " + uri);
  const markers = new Map();
  let removed = 0;
  const source = marked.replace(/\/\*@([\p{L}\p{Mn}\p{Nd}\p{Pc}.-]+)\*\//gu, (comment, id, index) => {
    if (markers.has(id)) throw new Error(`Duplicate marker ${uri}#${id}`);
    markers.set(id, index - removed);
    removed += comment.length;
    return "";
  });
  return { source, markers };
}

export function fixtureSource(marked, uri) {
  return parseFile(marked, fileUri(uri)).source;
}

function fileUri(path) {
  if (typeof path !== "string" || !path || /^[a-z]:/i.test(path))
    throw new Error("Invalid fixture file: " + path);
  const uri = path.replaceAll("\\", "/");
  if (uri.split("/").some(part => !part || part === "." || part === ".."))
    throw new Error("Invalid fixture file: " + path);
  return uri;
}

function querySite(step, file, query, files, sources) {
  const context = `${file}#${query.id} (step ${step})`;
  const locate = (uri, source, offset, end) => ({
    uri, offset, range: coordinate(source, offset) + ".." + coordinate(source, end),
  });

  function site(marker, path = file) {
    const uri = fileUri(path);
    const document = files.get(uri);
    if (!document) throw new Error(`Unknown fixture file ${uri} in ${context}`);
    const { source, markers } = document;
    const offset = markers.get(marker);
    if (offset === undefined) throw new Error(`Missing marker ${uri}#${marker} in ${context}`);
    let end;
    if (marker.endsWith(".start")) {
      end = markers.get(marker.slice(0, -6) + ".end");
      if (end === undefined || end < offset) throw new Error(`Invalid marked range ${uri}#${marker} in ${context}`);
    } else {
      const spelling = source.slice(offset).match(/^[\p{L}\p{Nl}\p{Nd}_][\p{L}\p{Nl}\p{Nd}\p{M}\p{Pc}]*/u);
      end = offset + (spelling?.[0].length ?? 0);
    }
    return locate(uri, source, offset, end);
  }

  function tokenSite(observation) {
    if (query.method !== "compiler") throw new Error("Expected a compiler query in " + context);
    const offset = site(query.at).offset;
    const source = files.get(file).source;
    const { tokenStart, spelling } = observation ?? {};
    if (!Number.isSafeInteger(tokenStart) || tokenStart < 0 || typeof spelling !== "string" || !spelling.length ||
        offset < tokenStart || offset >= tokenStart + spelling.length || !source.startsWith(spelling, tokenStart))
      throw new Error("Observed compiler token does not match the source and marker in " + context);
    return locate(file, source, tokenStart, tokenStart + spelling.length);
  }

  if (query.at !== undefined) site(query.at);
  if (query.selection !== undefined) site(query.selection + ".start");
  // An edit in another file can change the symbol bound at a marker in this file.
  function sharesSource(otherEntry) {
    const observedFiles = sources.get(otherEntry);
    if (files === observedFiles) return true;
    if (!observedFiles || files.size !== observedFiles.size) return false;
    for (const [uri, document] of files)
      if (document.source !== observedFiles.get(uri)?.source) return false;
    return true;
  }
  const entry = Object.freeze({ step, file, query, site, tokenSite, sharesSource, source: files.get(file).source });
  sources.set(entry, files);
  return entry;
}

export function fixtureSites(fixture) {
  let files = new Map();
  for (const [path, text] of Object.entries(fixture.files)) {
    const uri = fileUri(path);
    if (files.has(uri)) throw new Error("Duplicate fixture file: " + uri);
    files.set(uri, parseFile(text, uri));
  }
  const sites = new Map();
  const sources = new WeakMap();
  for (const [index, step] of fixture.steps.entries()) {
    const file = fileUri(step.file);
    if (!files.has(file)) throw new Error("Unknown step file: " + file);
    if (step.text != null) files = new Map(files).set(file, parseFile(step.text, file));
    const queries = [...step.queries, ...(step.lexical ?? []).map(query => ({ ...query, method: "textmate" }))];
    for (const query of queries) {
      if (typeof query.id !== "string" || !query.id.trim() || sites.has(query.id))
        throw new Error("Empty or duplicate fixture query: " + query.id);
      sites.set(query.id, querySite(index, file, query, files, sources));
    }
  }
  return sites;
}
