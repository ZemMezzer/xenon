# Language services migration journal

## Current language services and verification

| Operation | Protocol behavior and fixture evidence |
| --- | --- |
| Inlay hints | A client declaring `capabilities.textDocument.inlayHint` receives `inlayHintProvider` with `resolveProvider: false`. The server calls `DocumentLanguageServices.GetInlayHintsAsync` on the current document. In `bindings-and-scope`, the inferred binding `result` has type `Data`. A `textDocument/inlayHint` request whose half-open UTF-16 range includes the end of that name returns `: Data` there with kind `Type`. Without client support the server omits the provider and rejects the request with `-32601`. |
| Completion | The parser supplies keywords legal at the cursor. The semantic model supplies visible symbols and restricts member lookup by receiver and access. In `completion-return-operand`, the full response at the operand contains the local `answer` and the expression keyword `new`. The contract also checks the absence of `namespace` and `public`. |

Run the acceptance checks from the compiler repository root with the extension in a sibling checkout. For Windows x64, initialize the LLVM submodule and configure `build/win_x64/cmake` using the repository build instructions, then run the following commands. [Build instructions](../../README.md#building-xenon-from-source)

```powershell
cmake --build build/win_x64/cmake --config Release --target xenon-llvm-runtime
npm --prefix ../xenon.vscode ci
pwsh -File xenon/engineering/check-language-services.ps1 -Extension ../xenon.vscode
```

Each invocation creates `build/language-services/<run-id>/`. Open `summary.json` for gate outcomes, `coverage.json` for individual assertions and layer totals, and the named TRX files and logs for failing tests. The two mutation reports record which checks detected deliberately introduced defects. The standalone `feature-coverage.mjs` CLI supports `--snapshots`, `--contracts` and `--coverage` for focused checks. [Semantic contract guide](semantic-contract-guide.md)

The **Compiler, LSP and VS Code contracts** job runs on Windows x64 for pull requests and pushes to `main`. The compiler workflow selects an exact extension commit. The extension workflow selects an exact compiler commit and tests its own event revision. The separate native matrix covers Windows x64, Windows Arm64 and macOS Arm64, with managed solution tests on Windows x64 and macOS Arm64. The hardening journal records the outcome of each local and hosted check. [Compiler workflow](../../.github/workflows/language-services.yml) · [Native and managed CI](../../.github/workflows/ci.yml) · [Verification results](coverage-hardening.md)

The stages below record the original migration from `cc8a0aa` through `54aed2c`. Measurements and review findings refer to their respective stage revisions.

## Stage 0 · Baseline

The compiler baseline is `cc8a0aa` on `feature/language-services-infrastructure`. The VS Code extension lives in a separate repository at `73818e1`. Its working tree already contained edits to `test/runTest.ts` and `test/suite/index.ts`. Editor measurements refer to that working tree. See [the feature inventory](language-features.md) for the language surface at these revisions.

### Architecture

| Component | Data flow and ownership |
| --- | --- |
| Compiler syntax | `ConditionalSource` masks inactive regions without moving offsets. `Lexer` uses `SyntaxFacts`, and `Parser` produces immutable records, missing tokens and diagnostics. `SyntaxTree` retains source and tokens. `SyntaxNavigator` traverses record properties. |
| Compiler semantics | `Compilation` and `SemanticAnalyzer` build namespaces, import scopes, generic specializations, overload sets and bound bodies. Per-tree `SemanticModel` views expose declarations, position lookup, member completion, types, candidate symbols, resolved references, documentation through symbols, and diagnostics. Error types and symbols exist. |
| Diagnostics and build | Model construction itself runs MIR-based move, borrow, storage, readonly and pointer analyses. Resumable functions can also trigger MIR exception-effect inference. A cold hover therefore can pay MIR costs. Emission and native linking are separate paths in CodeGen and Driver. Changes to query latency must preserve the compiler's ownership checks. |
| Workspace | `DocumentSnapshot` carries backing and effective source. `Workspace.RebuildAndPublish` constructs new immutable project/dependency generations, distinguishes body and declaration changes, and uses declaration and library fingerprints for reuse. `ProjectSnapshot.GetCompilationAsync` serializes cold binding and opens XELIB metadata for the editor. Workspace snapshots own symbol, reference, type and member relationship indexes. Shared physical paths can have multiple semantic owners. |
| Server | `LspFraming` and `LspServerHost` handle JSON-RPC and lifecycle. `LanguageServerSession` coordinates context, edits and cancellation. `DiagnosticScheduler` schedules publication. `LspTextCoordinates` converts UTF-16 to source offsets. `LspCoreIntelligence` constructs results from compiler and workspace data, and also implements some query policy. |
| Extension | `src/languageClient.ts` launches the configured CLI with `lsp`, routes folder and standalone files, and manages client lifetime. VS Code consumes the server's results. The manifest maps semantic token names to theme scopes independently of the server legend. The separate TextMate grammar provides lexical highlighting before binding, in incomplete files, and in signature snippets. No second binder was found in the extension. |

### Protocol surface at baseline

| Advertised support | Implementation and baseline checks |
| --- | --- |
| UTF-16, incremental sync, open/close and save without text | `LspTextCoordinates`, session change handling and document versions. `TextAndRoutingTests` and `SynchronizationTests` cover positions, shared paths, transactional changes and stale versions. |
| Hover, definition, type definition | `HoverAsync` and `DefinitionAsync` use position lookup, declaration locations and associated types. Core intelligence tests include concrete generic aliases and same-offset cross-file lookup. |
| References, implementation, document/workspace symbols | Workspace identity and relationship indexes supply matches. Document outline and workspace ranking live in the adapter. Core intelligence and index tests exercise these routes. |
| Completion with dot and greater-than triggers, no resolve | The adapter distinguishes pointer access and walks the AST for a receiver. SemanticModel handles member visibility and extension lookup. |
| Signature help on opening parenthesis, comma and opening bracket | The adapter locates calls, constructors and indexers, looks up candidates and counts commas. Base/this initializer candidates are also collected locally. |
| Full semantic tokens | Declarations, resolved references, lexical tokens and two AST-specific overrides are merged, prioritized and delta-encoded. Range and delta requests are not advertised. |
| Prepare rename and rename | The adapter validates spelling, expands relationship families, checks conflicts/shared declarations and groups physical edits. Constructors, allocation operations and destructors redirect to the owner type. Aliases bind through their targets, and namespaces can span multiple declarations, so the server rejects rename for both. Compiler-generated, synthetic, extern and other non-editable symbols have guards. Stage 8 must preserve or explicitly revisit these restrictions. |
| Push diagnostics | The scheduler uses model diagnostics filtered by source file ID and publishes compiler IDs, severity, ranges and related locations. Publication is independent of the document request switch. |

### Findings and migration order

| Priority | Evidence and effect | Owning stage |
| --- | --- | --- |
| P1 | `LspCoreIntelligence.SourceNavigationTarget` and `WorkspaceIndexes.SourceIdentity` each match six generic symbol forms. Only the workspace helper follows chains recursively. A third list in `SemanticModel.IsReferenceableSymbol` includes constructed interfaces, interface properties and interface indexers missing from both other lists. These paths can disagree on the identity associated with a reference. | 1, 8 |
| P1 | `EditorSymbolClassifier.GetKind` defaults to Type even for an unrecognized symbol. The protocol mappings default to class or skip a token. Adding a symbol can silently publish an incorrect kind or disappear from highlighting. | 1, 5, 10 |
| P1 | The grammar contains only a double-quoted string rule and a limited suffix pattern. A Xenon character literal or an integer such as `42ul` has no corresponding lexical literal match. Exception keywords are control keywords in TextMate and generic keywords in LSP. | 5, 6 |
| P1 | `SignatureHelpAsync` adds constructors from the containing/base type locally. With a public `Parent(int a)`, a private `Parent(bool secret)` and a derived constructor calling `base(1)`, real stdio signature help returned both overloads. It also limits the active parameter by the maximum arity of *all* signatures, a separate risk for overloads. | 1, 7 |
| P1 | `GenericConstraintMemberLookup` supplies structural template methods, constructors and indexers as requirement symbols. The signature-help candidate filter and parameter extractor omit all three types. Constrained calls need a regression that checks the parameters and selected overload. | 7 |
| P1 | `FindSymbol` retries one character to the left but `SymbolRangeAtPosition` separately picks the shortest token containing the original cursor, including the right endpoint. On `return Calc(1);` the reviewer reproduced `prepareRename` returning placeholder `Calc` with the range of `(` when queried immediately after the identifier. Hover uses the same range helper. | 2, 8 |
| P2 | `LanguageTokenType` repeats primitive keyword membership from `SyntaxFacts`. `AddLanguageTokens` repeats six contextual builtin spellings. Symbol and lexical classification, overlap handling and wire encoding live together. A symbol-free syntax node can still matter to context or highlighting. | 4–6, 10 |
| P2 | `IdentifierFacts` accepts Unicode scalar letters. The TextMate qualified-namespace pattern starts with ASCII letters or underscore, so a name such as `namespace Мир;` loses the namespace scope before binding. | 6 |
| P2 | `ConditionalSource` masks directives and inactive text before lexing. The grammar has no directive rule. Directive markers and names such as `#elif` lack directive scopes and the lexical grammar treats excluded branch contents as normal code. Only the compiler knows which branch is active for the project/target. | 5, 6 |
| P2 | Many language distinctions share AST kinds (allocator/struct, extension/free function, using/local declaration). Enumeration coverage alone cannot detect lost editor support for them. Existing feature tests and real-process checks cover selected scenarios. CI in the compiler repo calls the solution tests, without checking the other repo's grammar against the compiler. | 11–14, 16 |
| P3 | `SyntaxNavigator.GetSpan` materializes descendant tokens and some queries walk the entire document. Keyword completion sorts and allocates the same vocabulary on each call. Measure cold model cost and warm request costs independently before changing caches. | 15 |

The audit did not establish a P0 state-corruption defect. Protocol routing was inspected for every advertised provider. A routed method alone does not establish feature-by-feature correctness. Stage 2 targets incomplete constructs, Stage 3 targets source versions and cross-project invalidation, and Stage 9 compares diagnostics before the coverage gates. Stages 17 and 18 verify those gates by mutation and record the final architecture and measurements.

### Baseline commands

Run from the compiler repository with the locally restored SDK assets, then run the extension command from its repository.

```powershell
dotnet build xenon/Xenon.sln --no-restore -m:1
dotnet test xenon/tests/Xenon.Compiler.Tests --no-build -m:1
dotnet test xenon/tests/Xenon.LanguageServer.Tests --no-build -m:1
dotnet test xenon/tests/Xenon.EndToEnd.Tests --no-build -m:1
npm.cmd test
```

The first default-parallel build ended with exit 1 and reported zero compiler errors. The serialized Debug build with .NET SDK 10.0.302 succeeded with zero warnings and errors. The extension passed 30 unit tests, TypeScript checking and bundling. Its grammar tests exercise the real Oniguruma/TextMate engine. The development and installed-extension suites use VS Code Electron, separately from `npm test`.

All three initial test runs inside the sandbox timed out during VSTest's connection to testhost (90 seconds, zero tests executed). Rerunning the complete LSP test project outside the sandbox passed 223/223 with no skips. The development-extension integration runner also exited successfully using the locally built Debug CLI and VS Code 1.135.0. The installed-VSIX suite was not run in this baseline.

The compiler syntax, semantics and project-system suites passed 1,978/1,978 with no skips (`--filter "FullyQualifiedName~.Syntax.|FullyQualifiedName~.Semantics.|FullyQualifiedName~.ProjectSystem."`). A separate, unfiltered Debug solution run was started on the same baseline binaries. Its TRX files are written under `build/ide-audit/verified`. Later changes use Release binaries so they cannot replace the Debug assemblies under test.

The unfiltered Debug compiler project completed with 4,898 passes, zero failures and zero skips in 20 min 39 s.

The same baseline run finished with all 300 end-to-end tests (37 min 53 s) and all 223 LSP tests passing. The solution test command exited successfully.

An independent probe with the same Oniguruma and TextMate libraries used by the extension returned only the root `source.xenon` scope on the character literal in `char c = 'a';`, the numeric literal in `ulong n = 42ul;`, and the namespace name in `namespace Мир;`.

Against the freshly built `xenon lsp` process, open the following document and request `textDocument/signatureHelp` just inside the opening parenthesis of each call in a function body. Both replies at baseline have `result: null`. This reproduces the structural-template and indirect-call gaps in otherwise complete source.

```xenon
namespace Sample;
template Contract { void Run(int n); }
void Invoke<T>(T value) where T : Contract { value.Run(1); }
int Apply(function int(int) callback) { return callback(1); }
```

The independent reviewer reproduced both missing signatures with empty published diagnostics. A direct call to `int D(int v)` returned its signature and active parameter 0 in the same probe.

The reviewer also checked the inventory against compiler source, found additional gaps in signature help, token ranges, conditional highlighting and rename support, and approved the revised Stage 0 audit. No language behavior changed during this stage.

Post-review Release verification passed with zero build warnings/errors, 1,978 compiler syntax/semantics/workspace tests and all 223 language server tests.

## Stage 1 · Shared frontend queries

The compiler now returns a resolved symbol together with its occurrence span. Hover and prepare-rename use that span even when the cursor touches the next token. Definition and reference indexes follow the same original definition through a generic specialization; type definition obtains the substituted type first. Constructor initializer candidates use compiler accessibility rules, including on incomplete calls. The lexer, parser, conditional names and rename share identifier and primitive-type facts.

Independent review approved the changes, including a real stdio request on a derived generic type with an inaccessible base constructor. Regression tests check the selected identifier range at the declaration and use, generic interface property definition, references and substituted type, plus inaccessible constructor overloads. Post-review Release build had zero warnings/errors. All 1,978 compiler syntax/semantics/workspace tests and all 225 LSP tests passed.

## Stage 2 · Error recovery

The parser synthesizes missing expressions, member names and delimiters without consuming a following declaration. Blocks and switch sections share recovery boundaries. A non-consuming scan distinguishes function headers from calls, including a product such as `a * F();`. The independent reviewer found generic, pointer and qualified return types missing on the first pass and approved the corrected parser after repeating the stdio queries. A remaining diagnostic wording issue can report an expected identifier on the following identifier when a missing member is inserted there.

Compiler cases cover incomplete allocation and allocator selection, ownership types, member access, using initializers, imports and namespace names. They assert compiler rejection, the recovered declaration and its bound parameter, or the explicit error type. Editor tests verify sibling hover and semantic tokens while completion still finds members of the incomplete receiver. Post-review Release build had zero warnings/errors. All 2,015 selected compiler tests and 226 LSP tests passed.

## Stage 3 · Workspace generations and source mapping

Declaration edits now invalidate bound index entries in untouched files and transitive consumers. Removing the last document clears warmed indexes. The public Workspace captures the validated XELIB containers used by each generation and imports metadata from those exact images on demand. The language server retries a reload once if another build replaces a library during the request. UTF-16 offsets inside a CRLF map to the end of the preceding line.

Independent review found that replacing a library could change an old snapshot on first bind and leave stale indexes in a new snapshot after opening an unchanged overlay. Both regression cases failed before the fix. The reviewer approved the revised snapshot, invalidation and reload behavior. Post-review Release build had zero warnings/errors. All 2,125 selected compiler, library and project-system tests and all 228 LSP tests passed, including references across three projects after an unsaved signature edit.

## Stage 4 · Protocol-independent Language Services

`DocumentLanguageServices` takes a Workspace snapshot and a document ID. It returns compiler symbols, diagnostics, source locations, outline nodes, completion and signature candidates, rename locations, classified spans and inferred-local type hints. The LSP adapter handles JSON, coordinate conversion, markup, protocol errors and semantic-token encoding. The internal hint API does not change the server capability set.

Review found that direct clients needed an occurrence lookup and a type result on an inferred variable's declaration. After the fix the direct test checks identical symbols, distinct source spans and the inferred type at both declaration and use. A real stdio hover and definition both selected columns 13–17 on a CRLF line containing a supplementary Unicode character. Post-review Release build succeeded with zero warnings/errors. All 2,000 selected compiler tests and 229 LSP tests passed.

## Stage 5 · Semantic highlighting

Bound targets classify import components, type names, aliases and captures. The compiler retains preprocessor directive spans. The editor reports literals, operators, directives, assignment occurrences and static, readonly, abstract, async and built-in modifiers. It uses parser delimiter spans to distinguish generic and cast brackets from shifts and comparisons, including when the parser splits a compound token. Inactive source and unresolved names contribute no inferred symbol token. Comments retain lexical highlighting. Xenon currently has no general attribute or deprecation metadata. The protocol advertises full token responses.

Review reproduced lost readonly flags on structures and properties and incorrect operator tokens on nested generic closers. The reviewer approved both fixes after retesting the real server. A regression fixture also exposed a compiler crash during analysis of an invalid mixed-type compound assignment. The binder retains the invalid-operator diagnostic and recovers the operands for both variable and accessor assignments. Post-review Release build had zero warnings/errors. All 2,716 selected compiler, MIR and Workspace tests and all 231 LSP tests passed.

## Stage 6 · Offline lexical highlighting

The lexer and vocabulary exporter use the same fixed-token and numeric-suffix tables. The exporter reads keyword categories from Language Services. The extension generates its shipped grammar from the exported vocabulary and a handwritten TextMate template. Separate checks compare the compiler with the exported JSON and the template with the generated grammar. Coverage runs in Oniguruma without a server, including supplementary letters, fixed operators, literals, declaration names, contextual calls and reserved identifiers.

Independent review found contextual identifiers colored as operations and reserved names swallowed by surrounding declaration rules. Tests now include parameter declarations and uses, qualified methods, contextual function definitions with user-defined return types and reserved names in type, namespace and generic contexts. Post-review Release build had zero warnings/errors. All 2,176 selected compiler tests, 232 LSP tests and 33 extension tests passed, along with compiler-vocabulary and generated-grammar checks, TypeScript checking and bundling. The development extension also ran successfully in VS Code 1.135.0 with the Release CLI.

## Stage 7 · Completion and signature help

Import completion follows directive order and namespace resolution. Allocation completion resolves qualified names and handles explicit allocators. Member completion respects readonly receivers. Signature help uses the bound callable type for indirect invocation, specializes template self types for the receiver, and counts only explicit parameters on member-style extension calls.

Independent review reproduced three further issues on valid source. A factory returning a callable supplied the wrong signature for the outer invocation, closed constructors appeared outside their declaring type, and qualified allocation completion included unrelated locals. After fixes the reviewer repeated all three checks over Release stdio and approved. Post-review Release build had zero warnings or errors, all 1,766 selected compiler and Workspace tests and all 247 Language Server tests passed.

## Stage 8 · Navigation, hover and refactoring

Type aliases have file-local spelling identities for references and edits. Hover and definition follow the resolved target, and generic type annotations show the concrete specialization. Literal hover uses the compiler type. Constructor delegation keywords remain navigable. Rename edits source identifiers and validates a temporary compilation of each affected project and its dependents against the original bindings and diagnostics. The preview uses the active overlays, conditional profile and pinned library inputs. Namespace and namespace-alias rename remain unsupported.

Independent review found two directions of accidental capture, including an unchanged call to a global function that would silently start invoking a method. The final reviewer ran eight real rename requests and two definitions. Five unsafe changes were rejected and three safe changes succeeded. A non-callable integer parameter and a callable parameter with the same name as a function produce different compiler bindings, both covered by regression tests. Post-review Release build passed without warnings or errors. All 1,767 selected compiler and Workspace tests and all 259 LSP tests passed.

## Stage 9 · Compiler diagnostics in the editor

Publication uses the compilation for the pinned Workspace snapshot, including syntax, binding, flow, ownership, allocator and borrow diagnostics. On well-typed input the compiler also runs MIR safety analysis, including interprocedural pointer lifetime. Editor requests do not generate native code or run the linker. Recovery at an insertion point reports a zero-width range. Identical lexer/parser issues are coalesced. Distinct generic constraint failures retain both locations. A library target mismatch retains syntax and supports queries on the unbound model.

Eleven protocol cases compare IDs, severity, messages, UTF-16 ranges and related locations against compiler output and check clearing on edit. Independent review found a stale error in an open caller after closing an unsaved dependency. The reviewer repeated this scenario over stdio after the fix and approved. The regression exercises two projects and different document versions. Final Release build had zero warnings or errors. All 2,720 selected compiler, MIR and Workspace tests and all 270 Language Server tests passed.

## Stage 10 · Exhaustiveness

Named compiler symbol kinds, callable roles, synthetic member kinds, editor categories and diagnostic severities use exhaustive C# switch expressions with warnings treated as errors. Suppression of CS8524 is scoped to compiler-owned named values. Missing named cases still produce CS8509. Error symbols remain safe during typing.

Standard LSP tests compare compiled concrete AST and symbol types with the reviewed structural inventory, and account for every SyntaxKind using actual lexer tables, dynamic tokens and node kinds. Independent review required two additional guards. The token legend is compared with a checked-in ordering for its 28 categories and eight modifier bits. The compiler assembly's emitted XE-code literals are checked against DiagnosticIds, including conditional-source and target-mismatch codes. This gate covers structural additions; semantic changes on an existing node require feature-level tests. The reviewer independently checked the stdio legend and the incomplete member completion case, then approved. Post-review Release build passed with zero warnings or errors, as did all 2,006 selected compiler and Workspace tests and all 274 LSP tests.

## Stage 11 · Reviewed fixtures and snapshots

The standard LSP test runner discovers JSON scenarios for standalone files, source projects and their references. Named cursor and selection markers use UTF-16 coordinates and are removed before analysis. Steps open or edit overlays, wait for versioned diagnostics, and send typed requests. The snapshots preserve completion ranking and signature order, decode semantic tokens, record ranges and use relative file paths. A failed comparison writes actual output only under the test binary. The extension companion commit 1e8393f adds multiline TextMate scope snapshots in the real Oniguruma engine.

The reviewer verified both scenarios and the extension suite. Release stdio independently returned One and Two in the same order as the recovery snapshot. Final Release build had zero warnings or errors. All 2,006 selected compiler and Workspace tests, all 276 LSP tests and all 34 extension unit tests passed. The grammar check, TypeScript check and extension bundle passed.

## Stage 12 · Executable coverage registry

The registry requires fifteen operation categories by default. Each report runs the managed and lexical checks into a fresh temporary directory and compares observed results to reviewed assertions. Missing or empty observations, failed assertions, unknown feature links, stale snapshots and conflicting exceptions block validation. The initial free-function row has fourteen passing categories; implementation lookup is inapplicable for a concrete namespace function. The extension companion is 031cabb.

Independent review demonstrated that a second feature could initially claim an unrelated test. Each feature now supplies an observed compiler token, AST node and classification for each credited fixture. The token's actual UTF-16 start identifies duplicate claims even via a different cursor inside the same spelling. The reviewer also found allocation type names incorrectly scoped as functions. The regression checks ordinary function definitions and qualified and unqualified allocation. The reviewer confirmed both fixes and approved. This mechanism still depends on human review to relate a new semantic feature to a distinct and representative source scenario.

The system SDK 10.0.302 restored an ILCompiler affected by GHSA-p3jp-9v83-76w9. A workspace-local Microsoft SDK 10.0.404 archive was verified by SHA-512 and used for restore and subsequent checks with NuGet auditing enabled. Post-review Release build had zero warnings/errors; 2,006 compiler/Workspace tests, all 276 LSP tests, four validator tests and 35 extension tests passed. The final coverage runner confirmed the 14 passing requirements and one justified exception.

## Stage 13 · Feature coverage and interaction regressions

These matrix results were recorded at compiler revision `00aa520`. The subsequent hardening review re-evaluated every registered feature.

One hundred feature families have compiler, TextMate and Language Services evidence in 29 reviewed fixture scenarios. Across 15 operations, 1,164 requirements passed and 336 exceptions have recorded reasons. Direct cases include nominal and source-free generic declarations, partial generic completion, allocator context access, ownership across suspension, implicit accessor parameters and function-value calls. The matrix evaluates inferred hints at individual bindings and matches selected symbol names or signatures in the document outline. The compiler lowerer recovers from malformed array, throw and resumable expressions. Virtual layout for closed generic bases is prepared before overrides are checked. Compiler-owned symbol identities cover qualified namespaces, generic requirements, source-free library references and virtual accessors.

Independent review rejected the first matrix for false credits on unrelated variables, fixture-specific exceptions, missing lexical variants and an incorrect active malloc overload. The reviewer repeated 29 fixtures and the six validator tests, verified both arguments of aligned malloc, type definitions and generic virtual dispatch over stdio, then approved. The post-review Release build had zero errors and warnings. All 2,841 selected compiler, syntax, MIR and Workspace tests and all 303 Language Server tests passed. The matrix, six validator tests, 36 extension unit tests, TypeScript, grammar generation, bundle and actual VS Code integration passed. Extension companion commit b5a088a.

## Stage 14 · Process and editor protocol tests

Four new tests run the Release CLI over framed stdio. They compare all semantic token positions, kinds and modifier bits against the typed service on CRLF text containing an astral character. They check hover, definition, prepare-rename, the document outline, negotiation, duplicate initialization, recovery after cancellation of a cold 3,000-function index, and two independent server lifetimes using the same files. Repeated empty, malformed and corrected overlays produce versioned diagnostics and restore disk symbols when closed. The VS Code extension-host allocator test reads the live legend and token payload and checks the source span, classification and default-library modifier of malloc. Extension companion commit 367f2c6 contains only that additional assertion block.

Independent review reproduced an internal error for unsupported document URIs and partial acceptance of a malformed ranged change. Request shapes now use shared typed readers. A two-edit regression checks rejected batches leave text and version intact and accepts a corrected retry with the same version and UTF-16 coordinates. The reviewer independently ran the four new process tests and confirmed both fixes over stdio. Post-review Release build had zero warnings and errors. All 354 selected compiler and Workspace tests, all 307 LSP tests and the actual VS Code allocator scenario passed.

## Stage 15 · Performance and long-lived stability

Run `dotnet test xenon/tests/Xenon.Compiler.Tests -c Release --filter FullyQualifiedName~LanguageServicesPerformanceTests --logger "console;verbosity=detailed"` from the compiler checkout. On Windows x64 / .NET 10.0.15, the 17-file, two-project workload produced the following typed API timings in milliseconds. Warm operations use the median of seven calls. Single observations also include process warm-up and scheduling.

| Operation | Before | After |
| --- | ---: | ---: |
| Lex / parse, warm | 0.507 / 0.831 | 0.643 / 0.866 |
| Load / first bind | 99.774 / 466.988 | 92.938 / 456.721 |
| Classification, first / warm | 32.837 / 2.440 | 33.169 / 0.002 |
| Completion / hover / diagnostics, warm | 0.616 / 0.355 / 0.001 | 0.576 / 0.252 / 0.001 |
| Edit active document / rebind | 15.975 / 92.549 | 17.112 / 86.319 |
| Edit library / dependent diagnostics | 0.835 / 41.149 | 0.788 / 34.982 |

Repeated highlighting previously traversed the AST, symbols and references on every call. A weak cache keyed by the per-tree compilation model now returns a defensive copy of the completed result. Warm classification allocations fell from 761,112 to 13,712 process-wide bytes per call. Dependency edits change the model even when the source tree is reused. Cold binding remains the largest cost and includes compiler safety analysis. Timings describe this workload, with no timing threshold in CI.

Across two batches of 32 edits with concurrent classification requests, stale requests were canceled and all 192 weakly tracked snapshots, syntax trees and models became collectible. The measured managed heap after collection was 17,468,072 and 17,458,296 bytes. The first version of the stress test collected while an async request could still be returning; this was a test timing issue, not evidence of a production leak. Independent review repeated both tests, measured 13,616 bytes per warm request and approved. Post-review Release build had zero warnings and errors; all 356 selected compiler/Workspace tests and all 307 LSP tests passed, including the stdio semantic-token and cancellation regressions.

## Stage 16 · Required compiler and editor checks

This section describes the original CI configuration at `ece5136`.

Pull requests and pushes to main run the cross-repository compiler and editor contract. The compiler workflow checks out the editor by commit. Extension CI calls the compiler workflow on its published main and supplies its own event revision (extension companion 98d568f). AGENTS.md defines the 17 requirements and the branch-protection check names. The separate native CI continues to build patched LLVM and execute the complete solution on Windows and macOS. Local verification did not publish workflows or configure remote branch protection.

Deleting an entire registry row and its fixture evidence now conflicts with the independent inventory of language families. The compiler also parses the registered fixtures and requires all 76 concrete AST classes to occur. The first run identified four missing forms: stack array creation with a primitive element, template constructor declarations, a type constant and a standalone this expression. Their fixture checks the compiler result and exact token independently. VS Code also rejected the empty name of an implicit namespace. Document and workspace symbol queries now omit unnamed symbols while preserving named members as roots, verified with a real process.

The critic rejected the initial gate because a clean runner lacked patched LLVM for the full solution build. The corrected editor job builds a native-independent project linking the compiler's lexer, parser and recovery tests. Independent review confirmed 195 passes on clean sources and approved. Post-review the main workspace built without warnings or errors, with 356 compiler/Workspace and all 310 LSP tests passing. A separate clean compiler and the exact pinned extension (367f2c6) passed 195 frontend tests, 310 LSP tests, all 30 fixtures, seven validator tests, 36 extension tests, vocabulary and grammar freshness, and all nine VS Code scenarios. The developer's working extension additionally passed its tenth scenario. All 1,164 required cells passed; 336 were justified exceptions. The pinned install needed a shorter process PATH on this Windows machine for nested npm commands. Its existing lockfile audit reported 11 advisories (five moderate and six high), one high in the production dependency graph (`brace-expansion`).

## Stage 17 · Independent final audit and cleanup

The audit covered the cumulative compiler and extension diffs from cc8a0aa and 73818e1, the entity and feature inventories, histories of the earlier reviews, perf results and actual protocol flows. Workspace identity resolution and declaration navigation now share the immutable source map already constructed for each generation and the same ordered selection of an owned declaration. A split namespace with an external declaration that sorts first previously allowed an invalid dictionary lookup. The regression also verifies that a symbol whose declarations are all external has no local declaration. The public capability factory, ordinary syntax-only classification and the TextMate layer retain distinct consumers or public contracts.

The critic found that the editor could invent `void free(int pointer)` and `void delete(int pointer)` for inputs rejected by the compiler. Intrinsic forms now live in the compiler. Raw allocation binding and tooling share the allocation overloads and size type. Free, delete and destruct specialize using the bound result. Invalid pointer operations offer pointer and array forms. A real subprocess test exercises eight call sites for hover and signature help. The reviewer confirmed invalid integer calls still publish compiler errors, correct pointer/array types survive, and aligned malloc selects its second signature. The critic approved the cumulative implementation.

Five independent mutations in isolated source copies all exited 1 for the intended reason. Each file was restored and checked byte-for-byte before the next mutation. An added SymbolKind failed compilation with CS8509. Removing the free-function rename evidence yielded MISSING despite passing fixture assertions. Classifying fields as methods changed the public-api snapshot at Size. Altering the generated grammar failed its freshness check. Discarding a content edit left Before in the workspace symbol index, failing the real stdio test after the valid retry.

After approval the Release solution built with zero warnings/errors. All 4,936 compiler tests, 311 LSP tests and 300 native end-to-end tests passed, with no skips. The clean editor gate passed 195 frontend tests, 30 reviewed scenarios plus their structural coverage test, seven validator tests and 36 extension tests. All nine scenarios passed in both a development host and an installed VSIX. Windows x64 CMake check passed including NativeAOT publishing, static LLVM smoke and compiling and executing a program. The published executable passed icon verification and a separate stdio probe for hover, signatures, tokens, outline and diagnostics. Windows Arm64, macOS and hosted branch protection were not exercised locally.

## Stage 18 · Technical documentation and report

The documentation repository gained a dedicated Language Services reference, a chapter entry and sidebar/pagination links in `dee4129`. The [final report](language-services-report.md) records the commit ledger, before/after measurements, test growth, independent review findings, negative checks and remaining limitations. Independent documentation review corrected the conditional-source description: active branches are selected before lexing. The revised reference and report were approved.

Post-review the Release solution built with zero warnings/errors, 357 compiler/Workspace tests and all 311 LSP tests passed. The extracted C# example returned the expected hover and declaration. Edge rendered the current chapter and both neighboring links. A site-wide scan found eight pre-existing references to a hidden standard-library overview anchor; all local links from the new page resolved.
