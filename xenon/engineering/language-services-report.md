# Language Services unification and reliability report

The Windows x64 Release run at compiler revision `263126d` passed **5,547 tests** across the compiler, LSP and native E2E projects, with zero failures or skips. The feature matrix covers **100 language families** across 15 operations. All **1,164 required cells passed** and the remaining **336** carry reasons for inapplicability. The initial compiler revision was `cc8a0aa` and the extension baseline was `73818e1`.

## Commit and review ledger

The compiler and extension have separate Git histories. Each implementation row received independent criticism, correction where required and approval before its commit. The [engineering journal](language-services.md) records the findings, retries, scope of testing and stage-specific results.

| Stage | Delivered change | Compiler | Extension |
| ---: | --- | --- | --- |
| 0 | Architecture and feature inventory, measured baseline | `2e83545` | |
| 1 | Canonical declaration identity, accessibility and editor queries | `dc50451` | |
| 2 | Error-tolerant parsing, retained siblings and missing-token positions | `6001d26` | |
| 3 | Document generations, graph invalidation and pinned library metadata | `84044bd` | |
| 4 | Typed Language Services API and protocol translation | `b08502d` | |
| 5 | Bound semantic highlighting and occurrence modifiers | `e98ffe1` | |
| 6 | Compiler vocabulary and generated TextMate grammar | `c61efc3` | `6228806` |
| 7 | Completion and signature help | `903ce05` | |
| 8 | Navigation, hover, reference identity and rename verification | `f4dad82` | |
| 9 | Editor and compiler diagnostics parity | `e3f49ca` | |
| 10 | Exhaustiveness checks | `b416b60` | |
| 11 | Fixture runner and reviewed snapshots | `f21b0c4` | `1e8393f` |
| 12 | Executable coverage registry | `cad2f05` | `031cabb` |
| 13 | Feature and interaction coverage | `00aa520` | `b5a088a` |
| 14 | Real LSP and extension-host regressions | `db8f8ad` | `367f2c6` |
| 15 | Measured classification cache and lifetime stress tests | `4049ea0` | |
| 16 | CI gate and mandatory development rules | `ece5136` | `98d568f` |
| 17 | Independent cumulative audit, cleanup and full test run | `263126d` | |
| 18 | Technical reference and final report | This report commit | Documentation repo `dee4129` |

Stage 18 uses the title `docs: document unified language services architecture and workflow` in both repositories. Use `git log -1 --diff-filter=A -- xenon/engineering/language-services-report.md` in the compiler checkout and `git log -1 --diff-filter=A -- docs/documentation/language-services.html` in the documentation checkout to resolve the creation revisions.

The documentation reviewer corrected which component masks inactive branches and approved the revised reference and report. After that review the Release solution build had zero warnings/errors, 357 compiler/Workspace tests and all 311 LSP tests passed, and the example and rendered navigation checks passed again.

## Architecture and defects fixed

- The compiler owns symbol identity, overload selection, accessibility, inferred types, intrinsic callable forms and diagnostics. Typed services use per-tree semantic models and workspace indexes. The LSP adapter handles the wire format, offsets, markup and lifecycle. The compiler remains responsible for rejecting invalid source.
- Recovery preserves usable declarations and member receivers around incomplete code. Generic base initialization, template requirements, allocator operands and invalid array or resumable expressions have direct regression cases. Lowering an erroneous expression can return diagnostics without crashing the editor.
- Edits preserve document versions and invalidate dependent results, including unchanged source trees whose semantic environment changed. Library generations retain the exact metadata consumed. Reference and rename distinguish shadowing, aliases, overloads and implicit relationships. A split namespace selects a declaration owned by the snapshot.
- Highlighting combines language tokens, AST roles and bound occurrences. The offline grammar consumes generated compiler vocabulary. Coverage includes numeric variants, Unicode, directives, ownership forms and contextual operations. The registry rejects missing runtime evidence, duplicate anchors and an absent semantic family.
- The cumulative review caught impossible intrinsic signatures for `free(1)` and `delete(1)`. Both LSP queries now show pointer/array forms alongside the compiler diagnostic. Earlier reviews exposed inaccessible base constructors, an endpoint that selected the next token when renaming, false-positive matrix entries and a Windows CI job that depended on a local LLVM binary. All confirmed blockers were corrected and re-reviewed.

## Test results and growth

| Check | Baseline | Final Windows x64 result |
| --- | ---: | --- |
| Compiler suite | 4,898 | 4,936 passed |
| Language server suite, including actual CLI processes | 223 | 311 passed |
| Native end-to-end suite | 300 | 300 passed |
| Extension unit tests | 30 | 36 passed |
| Registry validator tests | No runner | 7 passed |
| Reviewed language fixtures | No shared runner | 30 passed, plus the structural coverage check |
| VS Code host at pinned extension revision | Development host passed | All 9 scenarios passed from source and all 9 from an installed VSIX |
| Generated vocabulary, TextMate grammar, TypeScript and bundling | Extension checks | Passed |
| NativeAOT, static LLVM and CLI smoke | | Windows x64 CMake `check` passed; published CLI compiled and ran a program, passed resource verification and answered a separate stdio probe |

Compared with the initial revisions, the compiler and LSP suites gained **126 runnable cases**. A C# syntax-tree comparison of xUnit test methods found 23 added and 2 revised compiler methods, and 33 added and 9 revised LSP methods. No baseline xUnit test method was removed. Theory data and fixture discovery explain the difference between method and case counts. The standalone editor frontend run reuses 195 of the compiler's tests. Fixture, frontend and process counts overlap the main suites. The user's working extension also passed a tenth development scenario outside the pinned revision.

The final Release build reported zero warnings and errors. All three unfiltered TRX files were checked for total, passed, failed and skipped counts. The nine installed-host runs loaded a packaged VSIX in isolated extension directories. A separate NativeAOT stdio probe checked an implicit-namespace outline, semantic tokens, diagnostics, hover and signature help.

## Regression guards under intentional failure

| Temporary change in an isolated checkout | Observed failure |
| --- | --- |
| Add an unhandled `SymbolKind` | C# compilation failed with CS8509 and named the missing category |
| Remove the free-function rename evidence | The registry emitted MISSING for rename despite all fixture comparisons passing |
| Classify fields as methods | The public-api snapshot showed the token for `Size` changing from `field` to `method` |
| Modify the generated grammar | The TextMate freshness check reported a stale grammar |
| Drop changes from an accepted document edit | The subprocess test found the old `Before` symbol after the valid rename edit |

All five checks exited 1. Each temporary source was restored byte-for-byte. The final positive checks used restored sources.

## Performance and remaining limits

On a 17-file, two-project workload, warm classification fell from **2.440 ms and 761,112 allocated bytes** to **0.002 ms and 13,712 bytes** (median of seven calls). The independent repeat measured 13,616 bytes. The comparison measures the typed API and process-wide allocations. Cold binding was 467 ms before and 457 ms after on that workload. After 64 edits, all 192 weakly tracked retired objects were collectible while the workspace remained open. The [stage 15 measurements](language-services.md#stage-15--performance-and-long-lived-stability) include the other operations and the limits of the heap comparison.

- The LSP supports full-document semantic tokens. Inferred-local hints are available through the typed API. Namespace and namespace-alias rename are unsupported. A source-free library symbol may have a type and signature without a destination for source navigation.
- Structural enumeration cannot infer every new semantic feature expressed through existing compiler categories. The inventory, representative feature anchors and review of exceptions remain necessary.
- Hosted GitHub Actions, Windows Arm64 and macOS were not run in this workspace. Publication and external branch protection remain repository-owner actions. The [development rules](../../AGENTS.md) identify the checks to require after publication.
- The pinned extension lockfile's npm audit reported 5 moderate and 6 high dependency findings. The production-only audit included one high-severity package, `brace-expansion`. Dependency remediation remains open.
- The new reference page's C# example compiled and returned the expected hover and declaration. Edge rendered its sidebar and both neighboring chapters. A site-wide link scan found eight pre-existing links from standard-library pages to the hidden `#std-title` section of the overview. All links on the new page resolved.
