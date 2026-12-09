import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { mutateDispatch } from "./protocol-mutations.mjs";

const path = new URL("../src/Xenon.LanguageServer/Server/LanguageServerSession.cs", import.meta.url);
const original = readFileSync(path, "utf8");
for (const id of ["E", "J"]) {
  test(`mutation ${id} requires exactly one matching production dispatch site`, () => {
    assert.throws(() => mutateDispatch("", id), /exactly one/);
    assert.throws(() => mutateDispatch(original + original, id), /exactly one/);
    const lf = original.replaceAll("\r\n", "\n");
    const mutant = mutateDispatch(lf, id);
    assert.throws(() => mutateDispatch(mutant, id), /exactly one/);
    assert.equal(mutateDispatch(lf.replaceAll("\n", "\r\n"), id), mutant.replaceAll("\n", "\r\n"));
    if (id === "E") assert.ok(mutant.includes("DidChange(RequireParams(parameters), cancellationToken);"));
    if (id === "J") assert.ok(mutant.includes('"textDocument/inlayHint" when _inlayHints'));
  });
}
