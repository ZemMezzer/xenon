# Definition of done for Xenon language changes

For every language change, cover each applicable item below. Record the reason for every inapplicable operation in the feature registry. A successful compile of a valid example alone is insufficient to finish a language task.

1. Update tokenization and parsing, including recovery, when the syntax changes.
2. Update binding, type information, symbol identity and access rules in the compiler semantic model.
3. Implement compiler behavior and check valid programs, failures and diagnostic locations.
4. Update the compiler editor vocabulary, generated TextMate grammar and real scope tests for lexical changes.
5. Verify semantic classifications and modifier bits at declarations and uses.
6. Check completion in context, including incomplete source.
7. Verify hover text and its selected source span.
8. Verify definition, type definition and implementation navigation where applicable.
9. Check references, prepare-rename and rename against symbol identity, including collisions.
10. Verify signature candidates and the active argument/overload.
11. Check IDE diagnostics against compiler diagnostics after editing.
12. Exercise unfinished and erroneous input, recovery and subsequent valid edits.
13. Add representative compiler and editor fixtures. Exercise the changed LSP request through the protocol.
14. Add or update reviewed snapshots. Inspect changed values, ranges and diagnostic IDs before accepting them.
15. Update `xenon/engineering/language-feature-registry.json`, compiler anchors and the applicable entity inventories.
16. Build the compiler, run its affected tests and the entire `Xenon.LanguageServer.Tests` project, then run the cross-repository editor checks. Report commands, results and any unverified platform.
17. Justify each inapplicable operation by language semantics. Include document/workspace symbols and inferred hints in the registry review.

Keep language semantics in the compiler and typed queries in Language Services. Do not suppress compiler diagnostics, disable tests, weaken CI, or replace snapshot expectations to conceal a regression.

## Run the checks

Use sibling checkouts of the compiler and VS Code extension. Install the extension's locked dependencies with `npm ci` in the extension checkout. From the compiler checkout, run `pwsh -File xenon/engineering/check-language-services.ps1 -Extension ../xenon.vscode`. On Linux, run Electron in a graphical session or under Xvfb. The command builds Release, runs frontend and complete LSP checks, validates generated vocabulary/grammar, compares fixtures with reviewed snapshots and starts VS Code. The normal managed CI jobs additionally run the entire compiler and native end-to-end suites with the patched LLVM runtime.

Require the **Compiler and editor contract** job on the default branches of both repositories and both platform **Managed and end-to-end tests** jobs on the compiler repository. Select the exact emitted check names in branch protection after the first hosted run. The compiler workflow pins its tested extension revision. The extension calls the compiler's published workflow. For paired changes, make the companion commit reachable before requiring a workflow that references it. Protect changes to workflows, fixtures, exceptions and snapshots through review.
