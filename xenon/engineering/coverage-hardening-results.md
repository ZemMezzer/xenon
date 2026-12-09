# Xenon language services coverage hardening

On Windows x64 the strict matrix recorded **1,178 required feature–capability cells passing**, zero failed, missing or unexecuted required cells, and 322 reviewed exceptions. The 100 features span 15 capabilities. The Windows acceptance run covered both repositories. Hosted runs and the two Arm64 platforms have separate verification status below.

## Coverage and units

| Revision or milestone | Features | Required cells | PASS | FAIL | MISSING | NOT_RUN | NOT_APPLICABLE |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Before unification, compiler `cc8a0aa`, extension `73818e1` | Unmeasured | Unmeasured | — | — | — | — | — |
| Unification baseline `54aed2c`, legacy evaluator | 100 | 1,164 | 1,164 reported | 0 reported | — | — | 336 |
| Hardened registration and freshness, Stage 3 | 100 | 1,164 | 101 | 0 | 1,063 | 0 | 336 |
| After the multi-feature audit, Stage 4 | 100 | 1,164 | 140 | 0 | 1,024 | 0 | 336 |
| Full layered revalidation and acceptance | 100 | 1,178 | 1,178 | 0 | 0 | 0 | 322 |

Before unification there were compiler tests and IDE features. A comparable feature-by-capability matrix is unavailable for that revision. The post-unification evaluator accepted metadata, approved snapshots and broad result-shape checks. It did not report today's execution identities or directly comparable negative-assertion totals. Stage 3's 1,063 MISSING cells quantify absent proof under the new rules. An absent proof leaves the corresponding product behavior undetermined. Reviewing applicability later made 20 old exceptions mandatory and introduced six supported exceptions.

**False attribution.** The historical multi-feature audit covered 129 assignments on 47 requests across 11 fixtures. Exactly 27 retained feature-specific evidence on 11 original requests, represented by 31 assertions. The other **102 assignments** had no independent support at those requests. A feature could still be verified at another request. Two concrete earlier false positives were destructor credit from an unrelated struct completion and renewed destructor credit after approving a snapshot with both destructors removed. The latter mutation changed the old reported PASS count from 1,164 to 1,161 and approval restored it to 1,164. These examples overlap the historical case population and should not be added to 102.

**Current catalog.** The catalog contains 1,170 authored contract records with 1,211 predicate entries before expanding shared layers. Expansion yields 3,712 independent contracts and 3,859 semantic or lexical assertion executions. An additional 600 compiler-anchor checks bring the report to 4,312 evidence groups and 4,459 individual assertion results. Each feature, capability, layer, fixture, query and assertion ID contributes its own execution result. A compiler prerequisite repeated in the matrix refers to one of the feature's compiler checks.

| Predicate grouping | Authored | After layer expansion | Accounting rule |
| --- | ---: | ---: | --- |
| Strict negative | 45 | 66 | The operation must refuse a rename (47), exclude a named completion candidate (15), or return an empty lookup for a specific unresolved name (4). |
| Mixed explicit inclusion and exclusion | 10 | 31 | Protocol member discovery (24), constructor-initializer keywords (3), and conditional workspace symbols (4) each require a positive item and restrict the allowed result or exclude a named alternative. |
| Expected diagnostics | 99 | 337 | A diagnostic must be positively present for the specified source construct. These count separately from refusal or absence predicates. |

Exact target sets, token classifications, scoped names, source ranges and overload cardinalities reject additional wrong results. Those rejection properties have no separate count in the strict-negative total. The rows above describe a subset of the 3,859 executions.

| Matrix layer | PASS | MISSING | NOT_APPLICABLE | Compiler prerequisite |
| --- | ---: | ---: | ---: | ---: |
| Compiler | 100 | 0 | 420 | 980 |
| Lexical / TextMate | 98 | 0 | 1,402 | 0 |
| Direct language services | 980 | 0 | 520 | 0 |
| In-process session | 464 | 516 optional | 520 | 0 |
| LSP over stdio | 980 | 0 | 520 | 0 |
| VS Code editor | 980 | 0 | 520 | 0 |

The editor ran 941 actual requests across 54 isolated VS Code windows. They supplied 1,035 editor contracts. All layer-level FAIL and NOT_RUN counters were zero. The 516 optional session gaps have no declared session obligation. Direct service, wire and editor invocation each require their own evidence.

## Implementation history

| Stage | Compiler commit | Extension commit | Reviewed result |
| --- | --- | --- | --- |
| 0 | `37537c6` | — | Reproduce weak destructor credit, snapshot-based credit, unavailable hints, irrelevant keywords and the impact gap. |
| 1 | `c0dad7c` | — | Introduce predicates attached to a compiler anchor and a specific request. |
| 2 | `db94279` | — | Separate snapshot comparison, contract validation, strict coverage and local one-fixture snapshot review. |
| 3 | `4c3055a` | `a0c0322` | Bind evidence to run IDs, input fingerprints, fixture bytes and executed query ledgers. Require every reviewed ID. |
| 4 | `cdfd8a9` | — | Audit original multi-feature assignments and distinguish overloads, parents and source declarations. |
| 5 | `a013a59` | `93d73c9` | Add separate typed-service, session, stdio and VS Code evidence. Test actual document symbol hierarchy negotiation. |
| 6 | `825b9fc` | `4411d01` | Ship negotiated inlay hints across typed API, LSP and editor, including document edits and half-open ranges. |
| 7 | `4671eb3` | `4270fa7` | Query the compiler parser at the caret and use the shared semantic model for eligible completion candidates. |
| 8 | `f2e852d` | — | Require a reviewable, blob-bound compiler change-impact declaration with exact compiler, IDE and stdio test links. |
| 9 | `4c83dd0` | `469e25b` | Revalidate all 1,500 cells, typed and editor adapters, grammar, source identities, scoped completions and nominal and structural navigation. |
| 10 | `cf1b96f` | — | Make controlled validator mutations and two production stdio mutations reproducible. |
| 11 | `c0fcb01` | `5f85298` | Enforce current reports, test identities, full TRX outcomes, named Node tests, cross-repository verification and durable artifacts. |
| 12 | `a38ccb9` | — | Establish contributor rules and eight tested authoring and review workflows. |
| 13 | `f5bd286` | `83ab664` | Independent audit, constructor completion, token-range validation, XELIB origin checks and the extension workflow pin. |
| 14 | `docs: report language services coverage hardening results` | — | This report. Resolve its commit with `git log -1 --format=%H -- xenon/engineering/coverage-hardening-results.md` from the compiler repository root. |

The ordinary compiler parser replays the same token stream through `ParseCompilationUnit` with a synthetic caret token. Parser productions offer valid keywords at that position, including loop, callable and member context. The immutable syntax snapshot caches the most recent caret's choices. The language service obtains visible symbols from the compiler semantic model. Parser productions include explicit keyword rules. Changes to those productions need corresponding edit and negative completion tests. Lexical highlighting uses the generated grammar. Semantic binding is checked through the compiler.

## Test evidence

All 12 gates passed. The final Windows wrapper used the clean source of extension `469e25b` in run `19bfee54-3ce4-47f8-a78c-1d6732316e37`. Its combined feature run is `584de1d5-ffe3-4ed2-9fe0-a4bffcf2b5bf`. The verifier compared its complete evidence inventory with the catalog and registry, then recomputed the layer and prerequisite totals.

| Check | Measured result |
| --- | --- |
| Compiler, full language server and editor frontend | 4,986, 449 and 195 passed respectively. The TRX counters recorded zero failures and skips. The LSP suite includes four named entity/exhaustiveness tests and the fixture syntax-node coverage test. |
| Native end-to-end suite, separate run | 300/300 passed without skips in 28 minutes 46 seconds. |
| Validator and extension unit suites | 114/114 Node validators and 41/41 extension unit tests passed. Vocabulary and generated grammar checks passed. |
| VS Code | Ten successful development-host exits in the working extension checkout. A separate clean checkout of pinned extension `469e25b` passed all nine committed scenarios. The tenth scenario, `extension-completion`, is a pre-existing local edit. Both the clean archive and working copy used the final compiler. |
| Snapshots and semantic contracts | Fresh compiler, lexical, typed, wire and editor observations accepted. No snapshot differences. |
| Change-impact execution | The verifier matched all 34 declared methods across seven declarations to passing test executions. It checked all three required suite assemblies. Historical pointer-copy and comment-only changes exercised the behavior and no-impact paths. |

**Deliberate failures.** All twelve Stage 10 experiments achieved their expected outcomes. Validator doubles caught removed destructors after snapshot approval (A), an unrelated feature tag (B), field-to-variable recoloring after approval (C), a forbidden keyword (D), skipped evidence (F), stale source or run identity (G), wrong scoped definitions (I), a nonempty-only predicate (K), and partial execution (L). H rejected a one-sided applicability edit. Schema validation accepted a coordinated removal of obligations and catalog entries. Independent review rejected its claim because both named destructors appear in workspace search. For E, disabling the production LSP hint handler left the typed API working and the wire request returned method-not-found. For J, the edited boolean kept the old integer hint and a second stdio completion scenario also detected stale state. Both experiments built isolated production copies, recorded live process results and cleaned up.

**Independent live samples.** A separate stdio client exercised nine assertions against the Release CLI and one document through five versions. In a CRLF source containing an astral character before the caret, return-operand completion offered `new` and the typed parameter while excluding declaration and statement keywords. Editing the same document into and out of a loop added and then removed `break` and `continue`. A `Read<int>` member initially navigated only to its integer implementation. Changing the receiver to `Read<bool>` switched the sole result to the boolean implementation. The open declaration retained both. Three queries with repeated generic arguments and a nominal constraint returned exactly the eligible source types and ranges.

**Review and correction.** Reviewers found falsifiable gaps including a projected completion list accepted for exclusions, the wrong overload or destructor parent, expired or mislabelled adapter results, a duplicated range-end hint, generic navigation crossing receiver specializations, zero-test Node file placeholders masquerading as passing suites, and a green summary with all evidence removed. Targeted regressions now require the complete list, source identity, explicit layer and fresh bytes, correct ranges and overloads, actual named tests, and catalog-to-report identity correspondence. An intermediate compiler test failed on stale private/protected wording. Its replacement checks XE2004 on exactly the five characters of the disallowed base-typed member while accepting a derived receiver. A wrapper retry corrected inherited empty collector settings after 119 LSP failures. Both were followed by successful full runs. During the final audit, the superseded wrapper compared an earlier compiler binary with new constructor expectations and failed two LSP tests. The first clean retry omitted Windows PowerShell from its shortened PATH and failed to generate the CLI icon. The final stable run included the installed tools and completed successfully.

The [independent final audit](coverage-hardening-audit.md) records all 15 review questions. It found two mutually inconsistent tokens that passed together, an initializer predicate that accepted extra keywords, six actual out-of-context completion candidates and four cases of false XELIB attribution. The compiler now exposes only `base` and `this` in the initializer target and restores ordinary names inside its arguments. The validator rejects overlapping tokens and requires declaration-specific library origins. After integration the independent reviewer rejected all seven completion/classification mutations and all four library substitutions. Its fresh stdio checks passed against both the managed and published NativeAOT executables.

## External verification and limits

On December 9, 2026 the public GitHub API returned zero workflow runs for the audited compiler `f5bd286` and its companion extension `83ab664`. Its reusable workflow and compiler checkout both name the full compiler SHA. Relative to the tested clean extension `469e25b`, the companion changes only the workflow file. Both default branches reported `protected: false`. The public responses are recorded in `build/stage13-hosted-final.json`. Windows x64 passed locally. Windows Arm64 and macOS Arm64 have workflow targets and were **NOT_RUN** locally. Linux has no official compiler platform target. Older successful GitHub Actions records belong to earlier revisions. The compiler/extension checkout and cross-repository workflow inputs were verified locally. Publication, hosted execution and branch protection remain outside these local results. A ready-to-run workflow definition gives no evidence that a remote job executed or that a repository owner made its check mandatory.

A passing cell covers its registered scenarios and assertions. The coverage claim is limited to the identified feature, operation, layer and scenario. Coordinated edits to implementation, tests and independent declarations still require human review. The acceptance records identify actual run IDs and source fingerprints. A previously saved report cannot establish execution for a later change.

## Reproduction and artifacts

For a Windows x64 rerun use PowerShell 7, the project's .NET 10 SDK, Node/npm, CMake and the Visual Studio 2022 x64 C++ tools. This run used SDK 10.0.404. The compiler checkout needs its recursive LLVM submodule. From its repository root build the patched runtime, which supplies `build/win_x64/llvm-runtime/libLLVM.dll`. The same two commands run on a CI cache miss. [Cross-repository workflow](../../.github/workflows/language-services.yml)

```powershell
cmake -S . -B build/win_x64/cmake -G "Visual Studio 17 2022" -A x64 -DXENON_PLATFORM=win_x64
cmake --build build/win_x64/cmake --config Release --target xenon-llvm-runtime
```

Install the locked npm dependencies with `npm ci` in the sibling extension checkout at `469e25b`. From the compiler's managed `xenon/` directory, run `pwsh -File engineering/check-language-services.ps1 -Extension ../../xenon.vscode`. The wrapper writes its own UUID directory under `build/language-services/`. The contributor guide describes the checks and the stage ledger records earlier commands and outcomes. [Contributor guide](semantic-contract-guide.md) · [Stage ledger](coverage-hardening.md)

| Local artifact in the compiler checkout | Contents |
| --- | --- |
| `build/language-services/19bfee54-3ce4-47f8-a78c-1d6732316e37/` | Final `summary.json`, `coverage.json`, TRX, per-gate logs and the two mutation reports. |
| `build/stage13-final-e2e-results/end-to-end.trx` | 300 final end-to-end test executions. |
| `build/stage13-final-counts.json` | Independently recomputed counts with explicit negative assertion definitions. |
| `build/stage13-origin-after.json` and `build/stage13-independent-origin.json` | Fresh metadata/source substitutions and the reviewer's individual-origin controls. |
| `build/s13smoke-346beefe/result.json` | All ten working-copy VS Code host scenarios and their results. |
| `build/stage13-final-native.log` | Successful Windows x64 NativeAOT build with the selected SDK 10.0.404 and ILCompiler 10.0.15. The native build printed a Windows command-length diagnostic before continuing to a successful publish. The executable reported `xenon 0.1.0-dev`. |
| `build/stage13-npm-production.json` and `build/stage13-npm-all.json` | Zero production and full dependency vulnerabilities after the extension dependency fix in `6944325`. |

The working SDK selection is recorded in the user's existing local `xenon/global.json` edit. The stage commits preserve that edit in the working copy. The local execution artifacts live under the ignored build directory. Hosted jobs upload their own artifacts when run.
