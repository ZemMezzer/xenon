# Working with language-service contracts

Run the commands below from `xenon.lang/xenon`, with the extension checkout at `../../xenon.vscode`. The full local gate uses PowerShell 7, the .NET SDK selected by `global.json` (`latestFeature` roll-forward), the repository's patched LLVM runtime and the extension's locked npm dependencies. [Cross-repository gate](check-language-services.ps1)

## Add a semantic contract

Start with an observable requirement. In `return answer;`, completion must offer the bound local `int answer` and the expression keyword `new`. It must exclude `namespace` and `public`. The fixture marks the operand and its compiler query identifies the local by spelling, symbol, editor kind and enclosing return statement. [Return-operand fixture](../tests/Xenon.LanguageServer.Tests/Fixtures/completion-return-operand.fixture.json)

Register the mandatory IDs in the feature's `requiredAssertions`. Implement each in the contract catalog with its feature, capability, layer, fixture, query, source marker and predicate. In this example, `visible-local`, `allocation-keyword`, `no-namespace` and `no-public` are independently required. The direct service uses `direct-return-operand`. The session, stdio and editor use `complete-return-operand`. Negative completion predicates require the complete, unprojected list and a positive witness at that position. A feature tag or a check that the list contains something would still pass if the bound local disappeared. [Registry](language-feature-registry.json) · [Contract catalog](language-service-contracts.json)

```sh
node engineering/feature-coverage.mjs --contracts ../../xenon.vscode
```

## Add a language feature

Add the stable feature ID to `featureFamilies` and the registry. Anchor it to a compiler observation of the construct. Review compiler, lexical and each semantic operation. Supply the applicable assertions and execute them on each required surface. For new syntax, symbols, classifications or diagnostics, update the corresponding structural inventory and tests. A multi-feature fixture can share source files. Give each claimed feature an assertion that would fail when its own behavior breaks. [Entity inventory](language-entities.json) · [Structural tests](../tests/Xenon.LanguageServer.Tests/LanguageEntityCoverageTests.cs) · [Applicability examples](coverage-revalidation.md)

For an inapplicable operation, document a concrete language or protocol reason in the registry and the matching applicability catalog entry. Give the reviewer an example that distinguishes a genuine exception from a missing implementation. The PR workflow checks for independent approval by a human with write access on the current head. It cannot judge the truth of the rationale. [Applicability catalog](language-applicability.json) · [Exception review workflow](../../.github/workflows/applicability-review.yml)

## Change existing semantics

A binder or lookup change can affect an editor result while reusing the same syntax and symbol kinds. Record the exact base commit and before/after source blobs in a change-impact declaration. Use the checker on the actual proposed revisions. For example, the completion declaration names `KeywordsFollowTheParserAndSurfaceThroughTypedCompletion`, the registered `locals` assertions and the stdio test `ReturnOperandAndEditedStatementOfferContextualCompletionsOnStdio`. A behavior-neutral change needs a reviewable rationale tied to those blobs. [Example declaration](change-impact/contextual-keyword-completion.json) · [Base selection, test identities and squash handling](change-impact.md)

```sh
node engineering/change-impact.mjs --changes <base-commit> <head-commit>
node engineering/change-impact.mjs <base-commit> <head-commit>
```

## Add a completion regression

Start with the shortest marked Xenon source that reproduces the editor defect. Choose a legal control and query the same compiler snapshot and UTF-16 caret on each applicable surface. For a scope-sensitive claim, bind the declaration the compiler sees at that caret by its source span. For an exclusion, get the decision from the compiler frontend, record the full completion list and query again after crossing the boundary or editing the document. The return-operand fixture keeps the caret at offset 74 while removing quotes. [Fixture](../tests/Xenon.LanguageServer.Tests/Fixtures/completion-return-operand.fixture.json)

Add the expected symbol or keyword to the existing registry and catalog bindings. The shared predicate checks the effective filter, insert/replace ranges and resulting text for declared ordinary candidates. It resolves item and list defaults and permits an explicit different spelling when the feature requires it. Declare sorting only when order is part of the feature. To reproduce an incorrect insertion, apply the actual item to the input, send `didChange` and inspect syntax, diagnostics or the target declaration in the resulting document. [Shared edit checks](completion-edits.mjs) · [Stdio application tests](../tests/Xenon.LanguageServer.Tests/CompletionApplicationTests.cs) · [LSP completion specification](https://github.com/microsoft/language-server-protocol/blob/gh-pages/_specifications/lsp/3.17/language/completion.md)

From `xenon.lang/xenon`, exercise the focused assertions below. Complete the compiler and full LSP checks described in the repository rules and inspect the editor result before approving a changed snapshot. Record the command, result and any unexecuted surface. [Development rules](../../AGENTS.md)

```sh
node --test engineering/completion-edits.test.mjs engineering/exclusion-contracts.test.mjs
dotnet test tests/Xenon.LanguageServer.Tests -c Release --filter "FullyQualifiedName~CompletionApplicationTests|FullyQualifiedName~StdioSuppressesExcludedCarets"
```

## Add an LSP handler

Implement the typed operation, protocol dispatch and capability negotiation. Exercise a request through a child server over stdio and the corresponding API in an extension development host. Register the collector method, result normalization and query ID on each required surface. For inlay hints, `bindings-and-scope#check-n-hint-result-type-inference` ties `inferred-data-after-result` to the compiler type `Data` and the endpoint of `result`. The wire contract checks label, UTF-16 position and hint kind. Test edits and clients omitting the capability where relevant. [Typed collector](direct-coverage.mjs) · [Stdio collector](wire-coverage.mjs) · [Editor collector](editor-coverage.mjs) · [Inlay fixture](../tests/Xenon.LanguageServer.Tests/Fixtures/bindings-and-scope.fixture.json)

## Add or update one snapshot

Write the fixture and independent expectation first. After reviewing the actual behavior, run the targeted updater locally and inspect the diff. For a new, untracked snapshot, open the file directly or inspect its staged diff. The updater runs the registered checks and writes just the named snapshot. CI compares reviewed files and disables updates.

```sh
node engineering/feature-coverage.mjs --update-snapshot completion-return-operand ../../xenon.vscode
git diff -- tests/Xenon.LanguageServer.Tests/Fixtures/completion-return-operand.snapshot.json
node engineering/feature-coverage.mjs --snapshots ../../xenon.vscode
```

## Read a coverage report

```sh
pwsh -File engineering/check-language-services.ps1 -Extension ../../xenon.vscode
```

Open the printed run directory under `../build/language-services/`. Start with `summary.json`, then find the feature and operation in `coverage.json`. Inspect the layer, fixture, query and individual assertion IDs. The compiler anchors the source meaning, TextMate checks lexical scopes, `languageServices` calls the typed API, `session` exercises optional in-process dispatch, `lsp` uses stdio, and `editor` invokes VS Code. A compiler prerequisite refers back to the feature's compiler evidence. Each producer binds its observations to the current run and input fingerprint, including applicable source, configuration and fixture bytes. Rerun after edits that invalidate those inputs.

| State | What to inspect |
| --- | --- |
| PASS | Each required assertion and layer passed. |
| FAIL | An observed result violated its predicate, or a gate reported an error. |
| MISSING | A required definition or assertion is absent. An optional session with no registered assertion may also show MISSING. |
| NOT_RUN | A registered check lacks accepted evidence from this run. Inspect its producer log. |
| NOT_APPLICABLE | Read the reviewed exception or the layer's stated reason. |

## Add a negative test

Start from a passing control and change one observable fact. In `nested-shadow-services`, substitute the outer `x` location in the `def-inner` response. The `definition-of-inner` predicate must fail while the outer definition remains valid. Experiment A removes both destructors and approves the modified snapshot in a temporary directory. The semantic assertions still fail. Put validator mutations in a standard Node test. Use an isolated production mutation and a real stdio request when testing the server itself. [Validator experiments](validator-mutations.md) · [Fixture with shadowed names](../tests/Xenon.LanguageServer.Tests/Fixtures/nested-shadow-services.fixture.json)

```sh
node --test engineering/validator-mutations.test.mjs
```

## Close a coverage gap

For MISSING, compare the registry obligation with the actual contract and query. For NOT_RUN, check method dispatch, producer exit, fixture version and request identity. For FAIL, reproduce the failing request against its compiler anchor and fix the implementation or correct a demonstrably wrong expectation. For example, `allocator-lifecycle#ws-documentValue` requires both `value-destructor-declaration` and `child-destructor-override`. A passing base declaration leaves a missing override visible. Rerun the negative control, compiler tests, full LSP suite and cross-repository gate. Record the new run and any outstanding gaps. [Destructor fixture](../tests/Xenon.LanguageServer.Tests/Fixtures/allocator-lifecycle.fixture.json)
