// VS Code and LSP count UTF-16 code units. The fixtures use Xenon identifiers
// (without dots or pointer operators) as the default completion word.
const wordBefore = /[\p{L}\p{Nl}\p{Nd}\p{M}\p{Pc}]+$/u;
const wordAfter = /^[\p{L}\p{Nl}\p{Nd}\p{M}\p{Pc}]+/u;
const own = (object, key) => Object.hasOwn(object, key);
const object = value => value !== null && typeof value === "object" && !Array.isArray(value);
function requireValue(ok, reason) {
  if (!ok) throw new Error(reason);
}
function wordAt(source, offset) {
  requireValue(typeof source === "string" && Number.isSafeInteger(offset) && offset >= 0 && offset <= source.length,
    "Completion cursor outside source");
  return { start: offset - (source.slice(0, offset).match(wordBefore)?.[0].length ?? 0),
    end: offset + (source.slice(offset).match(wordAfter)?.[0].length ?? 0) };
}
function sourceOffset(source, point) {
  requireValue(object(point) && Number.isSafeInteger(point.line) && point.line >= 0 &&
    Number.isSafeInteger(point.character) && point.character >= 0, "Invalid UTF-16 position");
  let start = 0, line = 0;
  for (const match of source.matchAll(/\r\n|\n|\r/g)) {
    if (line === point.line) {
      requireValue(point.character <= match.index - start, "Position past line end");
      return start + point.character;
    }
    line++;
    start = match.index + match[0].length;
  }
  requireValue(point.line === line && point.character <= source.length - start, "Position past document end");
  return start + point.character;
}
function offsets(source, range) {
  requireValue(object(range), "Invalid edit range");
  const start = sourceOffset(source, range.start), end = sourceOffset(source, range.end);
  requireValue(start <= end, "Reversed edit range");
  return { start, end };
}
function primaryOffsets(source, offset, range, mode) {
  const dual = object(range) && (own(range, "insert") || own(range, "replace"));
  requireValue(!dual || !(own(range, "start") || own(range, "end")), "Ambiguous completion range");
  const insert = dual ? range.insert : range, replace = dual ? range.replace : range;
  const i = offsets(source, insert), r = offsets(source, replace);
  requireValue(insert.start.line === insert.end.line && replace.start.line === replace.end.line &&
    i.start === r.start && i.end <= r.end && i.start <= offset && offset <= i.end, "Invalid completion edit at cursor");
  return mode === "insert" ? i : r;
}
function setting(item, defaults, key, fallback) {
  return own(item, key) ? item[key] : own(defaults, key) ? defaults[key] : fallback;
}
function textOrLabel(item, key) {
  if (!own(item, key)) return item.label;
  requireValue(typeof item[key] === "string", "Invalid completion " + key);
  return item[key] || item.label;
}
function onlyPrimaryEdit(item) {
  return !own(item, "command") && (!own(item, "additionalTextEdits") ||
    (Array.isArray(item.additionalTextEdits) && item.additionalTextEdits.length === 0));
}

// The server supplies plain identifier/keyword edits. Editor snippets have
// their own expansion semantics and cannot serve as Xenon symbol witnesses.
export function applyCompletionItem(source, offset, item, itemDefaults = {}, mode = "replace") {
  const word = wordAt(source, offset);
  requireValue(object(item) && typeof item.label === "string" && item.label.length &&
    object(itemDefaults) && (mode === "replace" || mode === "insert"), "Invalid completion item or defaults");
  requireValue(setting(item, itemDefaults, "insertTextFormat", 1) === 1, "Expected plain-text insertion");
  requireValue([1, 2].includes(setting(item, itemDefaults, "insertTextMode", 1)), "Invalid insertion mode");
  let primary, newText;
  if (own(item, "textEdit")) {
    const edit = item.textEdit;
    requireValue(object(edit) && (own(edit, "range")
      ? object(edit.range) && own(edit.range, "start") && own(edit.range, "end") && !own(edit, "insert") && !own(edit, "replace")
      : own(edit, "insert") && own(edit, "replace")),
      "Expected a single TextEdit or InsertReplaceEdit");
    primary = primaryOffsets(source, offset, own(edit, "range") ? edit.range : edit, mode);
    newText = edit.newText;
  } else if (own(itemDefaults, "editRange")) {
    primary = primaryOffsets(source, offset, itemDefaults.editRange, mode);
    newText = own(item, "textEditText") ? item.textEditText : item.label;
  } else {
    primary = { start: word.start, end: mode === "insert" ? offset : word.end };
    newText = textOrLabel(item, "insertText");
  }
  requireValue(typeof newText === "string", "Missing effective insertion text");
  const edits = [{ ...primary, newText }];
  if (own(item, "additionalTextEdits")) {
    requireValue(Array.isArray(item.additionalTextEdits), "Invalid additionalTextEdits");
    for (const edit of item.additionalTextEdits) {
      requireValue(object(edit) && typeof edit.newText === "string", "Invalid additional edit");
      edits.push({ ...offsets(source, edit.range), newText: edit.newText });
    }
  }
  edits.sort((a, b) => a.start - b.start || a.end - b.end);
  let text = "", previousEnd = 0, previousStart = -1;
  for (const edit of edits) {
    requireValue(edit.start >= previousEnd && edit.start !== previousStart, "Overlapping completion edits");
    text += source.slice(previousEnd, edit.start) + edit.newText;
    previousStart = edit.start;
    previousEnd = edit.end;
  }
  return { text: text + source.slice(previousEnd), ...primary, newText };
}

// Expectations belong to the selected symbol. In particular label, filter and
// insertion need not coincide in a contract that explicitly specifies them.
export function checkCompletionItem(source, offset, item, defaults, expectation) {
  try {
    const word = wordAt(source, offset), insertion = expectation.insertText ?? expectation.label;
    const filterText = textOrLabel(item, "filterText"), sortText = textOrLabel(item, "sortText");
    if (filterText !== (expectation.filterText ?? expectation.label) ||
        (expectation.sortText !== undefined && sortText !== expectation.sortText)) return false;
    // No current Xenon semantic completion adds imports or edits a second source
    // span. An extra edit must not get hidden by a correct-looking primary edit.
    if (!onlyPrimaryEdit(item)) return false;
    for (const mode of ["insert", "replace"]) {
      const edit = applyCompletionItem(source, offset, item, defaults, mode);
      const hasSingle = own(item, "textEdit") ? own(item.textEdit, "range")
        : defaults && own(defaults, "editRange") && own(defaults.editRange, "start");
      const end = mode === "replace" || hasSingle ? word.end : offset;
      if (edit.start !== word.start || edit.end !== end || edit.newText !== insertion ||
          edit.text !== source.slice(0, word.start) + insertion + source.slice(end)) return false;
    }
    return true;
  } catch {
    return false;
  }
}

// A different display label cannot disguise a forbidden completion. Compare
// the strings the client filters and applies, including edit/default precedence.
export function excludesCompletion(source, offset, items, defaults, forbidden) {
  try {
    return items.every(item => {
      if (!onlyPrimaryEdit(item) || item.label === forbidden || textOrLabel(item, "filterText").trim() === forbidden) return false;
      const { newText } = applyCompletionItem(source, offset, item, defaults);
      return newText.trim() !== forbidden;
    });
  } catch {
    return false;
  }
}
