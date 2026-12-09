# Language services coverage hardening

## Stage 0 — External review baseline

On 2026-12-08 the Windows x64 checkout used compiler `54aed2c` and extension `6944325`. An audited SDK 10.0.404 was selected by the working tree. The pre-existing local SDK configuration and two extension-host test edits are outside this stage's commit.

| Finding | Reproduction and consequence | Required change |
| --- | --- | --- |
| Completion evidence | `allocator-lifecycle#co-newvalueValue` returned only `Value`, kind 22, detail `Value · struct`. The validator credited destructors because it found a labelled item and a destructor compiler anchor elsewhere in the fixture. | Bind each cell to an independently reviewed assertion about its operation and source site. |
| Snapshot acceptance | Starting with fresh fixture observations, removing `~Value` and `~ChildValue` from `ws-documentValue` dropped the passing count from 1164 to 1161. Approving that truncated array restored all 1164. This in-memory validator experiment kept the server binary intact. The permanent Node reproduction uses simulated observations. | Require destructor identity and declaration location in the live workspace-symbol result, independently of snapshot approval. |
| Inlay hints | For `var answer = 42` the typed API returned `int` immediately after `answer`. A real stdio client advertising hint support received no provider during initialization and error `-32601` on `textDocument/inlayHint`. | Wire the existing operation through capability negotiation, request dispatch and the editor client. |
| Keyword completion | At the start of the operand in `return answer;`, both typed completion and stdio completion offered the local `answer` and the declaration keyword `namespace`. The default completion branch appended the editor keyword inventory. | Apply frontend context to keyword selection and retain both positive and negative protocol assertions. |
| Semantic evolution | Commit `ec8ed77` changed binder behavior for dereferencing pointers using existing `BoundUnaryExpression` and `StarToken`. Reflection over concrete AST and symbol types, token legends and diagnostic families observes the same categories for that rule. `checkInventory` compares two declared feature lists. Neither takes changes to binder rules as input. This is a structural limitation demonstrated by a historical source change, with no evidence that this particular fix introduced an editor defect. | Check reviewable compiler change impact alongside structural exhaustiveness. |
| Hosted verification | GitHub reported zero workflow runs for both local HEADs. The published compiler `cc8a0aa` passed native Windows x64, Windows Arm64 and macOS Arm64 builds, plus Windows x64 and macOS managed/E2E jobs. The extension's published `73818e1` passed a tag release. Both `main` branch responses had `protected: false`. The protection details endpoint returned HTTP 401. | Report results by exact revision and platform. Verify editor and compiler together. |

The full baseline validator exercised 31 managed fixture cases and the extension's TextMate adapter across 30 fixtures. It reported 100 features, 1164 passing cells and 336 exceptions. The original seven Node unit tests passed. With the new reproductions, nine validator tests, ten compiler conversion tests and all 313 LSP tests passed. A green characterization test records reproducibility of the defect.

Hosted records are available for the [compiler workflow](https://github.com/ZemMezzer/xenon/actions/runs/48040138695) and the [extension release](https://github.com/ZemMezzer/xenon.vscode/actions/runs/46130302892).

## Stage 1 — Feature-specific assertions

The validator now credits compiler anchors and separately authored operation contracts. Each assertion names its feature, operation, layer, fixture, query and ID through its owning contract. The first workspace-symbol contract requires the destructor at the marked declaration, including its name, container, protocol kind and location. Changing the approved symbol snapshot no longer satisfies that contract. Fixture feature tags supply no passing result.

A fresh Windows run with the first contract yielded 101 passing cells (100 compiler cells and one workspace-symbol cell), 1063 missing and 336 existing exceptions. The coverage command returned 1 for those gaps. The Release compiler build succeeded and the full LSP suite passed 313 tests. Review exposed two ways to use the wrong observation. Negative completion assertions now require the complete unfiltered answer. Compiler anchors now require the same effective sources across the whole fixture, including dependencies. Both reproductions are in the 23 passing Node tests.

## Stage 2 — Independent snapshots and semantic contracts

From the managed solution directory `xenon/`, each command starts a fresh fixture run. The normal .NET suite also checks the reviewed snapshots. Semantic evaluation reads the current results, marked sources and reviewed contracts. Changing an approved snapshot can change presentation expectations, including ordering and ranges, without rewriting the semantic assertions.

| Command | Scope |
| --- | --- |
| `node engineering/feature-coverage.mjs --snapshots ../../xenon.vscode` | Compare fixture results against reviewed snapshots. |
| `node engineering/feature-coverage.mjs --contracts ../../xenon.vscode` | Execute the registered semantic assertions. |
| `node engineering/feature-coverage.mjs --coverage ../../xenon.vscode ../build/language-feature-coverage.json` | Report the matrix and require all applicable cells. |
| `node engineering/feature-coverage.mjs --update-snapshot allocator-lifecycle ../../xenon.vscode` | Refresh one named fixture snapshot locally after checking its behavior. Review the resulting Git diff. |

All 30 fixture snapshots matched. The independent contract command passed. Strict coverage returned exit 1 for the outstanding cells and wrote its report. The full LSP run passed 318 tests, the compiler conversion suite passed ten, and the Node suite passed 28. Following review, CI collects snapshot and contract diagnostics together before the ordinary LSP suite. The updater rejects orphaned snapshots, unexpected output files and missing snapshots belonging to another fixture.

## Stage 3 — Coverage registry validation

Each report records its run UUID, adapter inputs, per-adapter status and assertion outcomes. The collectors return fixture and query identities, observations and fingerprints of the actual fixture bytes. The lexical collector also identifies its grammar. The validator checks both before and after collection. A run during concurrent edits discarded the managed observations. A stable repeat recorded 101 PASS, zero FAIL, 1063 MISSING, zero NOT_RUN and 336 NOT_APPLICABLE and exited 1.

Required assertion IDs live in the feature registry. Removing their implementation yields MISSING. Missing current observations yield NOT_RUN. A present observation violating the predicate yields FAIL. The applicability inventory fixes the exact feature, capability and rationale that must be reviewed together. These records preserve the previous applicability decisions pending semantic revalidation.

Repeated observations on identical source generations and alternate marker names for a single source span cannot create additional proofs. The extension's lexical adapter and the compiler-side consumer must be used together. The LSP suite passed 319 tests on Windows x64 and the extension passed 37 unit tests, grammar validation and compilation.

Independent re-review closed duplicate witnesses within and across queries, including ignored request parameters. All 39 Node tests passed. The paired extension revision is a0c0322.

## Stage 4 — Multi-feature scenarios

The [query-by-query audit](coverage-multifeature.md) traces 129 historical assignments from 47 queries in 11 fixtures and reviews six other fixtures shared by multiple compiler features. The updated suite retains every query. Of the original assignments, 27 have independent evidence on the original request, through 31 assertions. The catalog now contains 40 contracts with 44 assertions, including assertions on separate queries. Five new compiler observations distinguish declaration sites.

Strict validation recorded 140 PASS, 1024 MISSING, zero FAIL, zero NOT_RUN and 336 NOT_APPLICABLE. Its exit code was 1. The increase from 101 to 140 passing cells follows from the 39 additional contract bindings. On Windows x64, the full LSP suite passed 319 tests, the compiler conversion selection passed 85 and the validator passed 48 Node tests.

The independent reviewer demonstrated that a correct overload accompanied by a wrong overload and a derived destructor under the wrong parent both survived the initial contracts. After requiring unique destinations and declaring parents, each mutation failed and the unmodified responses passed. The reviewer approved the revised audit and predicates.

## Stage 5 — Layered IDE coverage

The report records direct compiler observations, lexical scopes, typed Language Services calls, in-process dispatch, stdio and the VS Code extension host. For the destructor outline, direct, dispatch, stdio and editor assertions all locate both destructors under their declaring types. For the inferred local `result`, the direct API returns `Data` immediately after its name. Its protocol and editor layers are MISSING at this revision.

The stricter aggregate counts are 101 PASS, 1063 MISSING, zero FAIL, zero NOT_RUN and 336 NOT_APPLICABLE. All 83 registered contracts and 30 snapshots passed. Across the individual layers, 100 compiler, two direct, 40 session, 40 stdio and one editor cell passed. The remaining layer requirements kept the aggregate check at exit 1. These totals use a different definition of PASS from Stage 4.

On Windows x64 the full LSP suite passed 350 tests, the compiler inference selection passed 66, the Node validator passed 57 and the extension passed 37 unit tests, grammar validation and compilation. The wire adapter made 203 requests across 27 fixtures. The editor collector used the built CLI and VS Code 1.135.0. Its paired commit is `93d73c9`.

Independent review found that clients declining hierarchical symbols still received a tree. Separate Release processes now verify hierarchy for a supporting client and flat symbols with UTF-16 locations when support is false or omitted. The reviewer also checked the direct typed API path, rejected substituted session evidence and verified that all 105 existing allocator snapshot entries retained their values.

## Stage 6 — End-to-end inlay hints

The negotiated server capability exposes type hints from the existing immutable workspace service through `textDocument/inlayHint`. The wire and native VS Code provider returned `: Data`, kind Type, at UTF-16 position 5:14 after the inferred local. The editor test also changed an initializer in an open file and observed its hint change from int to bool. VS Code controls hint rendering with its native settings. The paired extension commit is `4411d01`.

The protocol tests exercise cancellation, malformed ranges, missing and closed documents, edits, CRLF, non-BMP characters and clients omitting inlay support. Typed and stdio cases cover allocator and pointer results, using declarations, generic extension calls, indirect function-pointer calls, ownership and await. A compiler test checks a cross-file result, shadowing, an inferred function pointer and an incomplete binding. The reviewer reproduced a right-edge hint duplicated across adjacent ranges. The corrected server excludes that endpoint and returns an empty array for an empty range. Point queries against the typed service retain their existing behavior.

All 359 LSP tests, 60 validator tests, the targeted compiler regression and the ten existing extension development-host scenarios passed. The 30 snapshots and 85 contracts passed. The layered matrix reported 102 PASS, 1062 MISSING, zero FAIL, zero NOT_RUN and 336 NOT_APPLICABLE. The inferred-local hint cell now passes all required layers. Independent review approved the boundary fix and the checks for unexpected extra hints.

## Stage 7 — Contextual keyword completion

The frontend reuses its token stream and parser production choices to collect keywords at the cursor. The typed service still obtains symbols, extension applicability and receiver visibility from the semantic model. At the marked local in a return operand, the old full list had 90 items, including namespace and public. The revised list has 37 and retains the bound local, new and primitive keywords that can start stack-array expressions. Direct services, session, stdio and the VS Code development host execute independent positive and negative assertions. The paired extension commit is `4270fa7`.

The first round of tests and independent review found missing where, operator await and remaining accessors, repeated modifiers and invalid implicit this in free extensions and lambdas. After correction, independent stdio requests also checked incomplete generic and for clauses, async lambdas, try handlers and comments. The frozen version passed 37 compiler and performance checks, 363 LSP tests, 62 validator tests, 31 snapshots and 89 registered contracts. The repeat-completion median was 1.51 ms for the measured 64-function document. A separate full compiler run on the Stage 5 build completed with 4898 passing tests.

The layered matrix reports 103 PASS, 1061 MISSING, zero FAIL, zero NOT_RUN and 336 NOT_APPLICABLE. Its nonzero exit records the outstanding coverage obligations.

## Stage 8 — Language evolution

The impact check rejected both the historical raw pointer fix and its isolated one-line binder change despite unchanged syntax vocabulary. Three reviewed declarations explain the 12 changed production paths from the start of this hardening effort through Stage 7. Removing the outline declaration leaves an unexplained transition on a file later changed for hints. A separate comment-only edit passed with a scoped explanation, and retaining that explanation after a subsequent behavior change failed. Reviewers assess the rationale and whether the chosen feature and tests account for the diff.

Independent review found that an unrelated applicability exception could replace all evidence, and that the gate accepted methods under conditional compilation or in excluded build directories. A feature now requires a registered positive IDE assertion and compiler and protocol tests. The managed jobs verify these methods against fresh TRX results. The reviewer repeated the negative experiments, verified all seven test identities in the actual reports and confirmed the documented single-declaration squash workflow.

On Windows x64, 70 Node tests, four TRX checker tests, three historical experiments and all 363 LSP tests passed. The seven declared methods accounted for 36 compiler and six real protocol cases. A separate 35-case compiler completion selection passed. An initial test filter matched zero cases and produced empty TRX files. The corrected fully qualified method filter produced the verified results. The local workflow check verified the PR and push inputs and the dependency between the impact check and both managed jobs. Hosted execution is outstanding.

## Stage 9 — Revalidation of all registry entries

The applicability review covered all 100 features across all 15 categories. Twenty previously excluded cells gained mandatory tests. Six cells involving borrow checking or lifetime analysis have a documented protocol limitation. The resulting inventory contains 1,178 required cells and 322 exceptions. [Applicability decisions and counterexamples](coverage-revalidation.md)

Real requests uncovered incorrect navigation to a function-valued field’s return type, incorrect access wording for a protected member, and implementation results that mixed incompatible closed generic receivers. The new cases also exercise overload selection, references and edits involving equivalent spellings, source versus binary symbols, document changes, and the visibility of positional fields and coroutine keywords. The independent reviewer replayed hostile queries over stdio and compared compacted contracts against the original physical obligations.

The Windows x64 Release run passed all 448 language server tests. All 92 Node validator tests passed. The extension passed all 41 unit tests and ten standalone development-host scenarios. Both the production-only and full npm dependency audits returned zero vulnerabilities.

`Build.bat win_x64` completed with exit code 0 using the local .NET SDK 10.0.404 and `Microsoft.DotNet.ILCompiler` 10.0.15. The published NativeAOT executable returned `xenon 0.1.0-dev` for `--version`. Native compilation printed a command-length diagnostic before native code generation and continued to a successful publish. The working copy’s local SDK selection is outside the stage commit.

Combined run `d4286061-3c31-486c-8e05-8e97db91bd95` returned exit code 0. All 59 snapshots matched. All 3,712 registered contracts and their compiler anchors passed. The registry reported 1,178 PASS, zero FAIL, zero MISSING, zero NOT_RUN and 322 NOT_APPLICABLE. Compiler coverage passed for 100 features, lexical checks for 98 cells, and independent typed services, stdio and editor checks for 980 cells each. The optional in-process session covered 464 cells and lacked additional checks for 516. The editor executed 941 requests over 54 isolated VS Code windows. Those requests supplied 1,035 feature-specific contracts.

The reviewer independently recomputed the matrix and approved the paired extension commit `469e25b`. The first unfiltered compiler run exposed an old test that accepted “private” for a protected field. The revised regression passed on its own. It requires one XE2004 on exactly `Value` in `other.Value` and permits the corresponding access on a derived receiver. The reviewer approved the revised assertion. An unfiltered repeat was in progress at the time of the matrix review.

## Stage 10 — Adversarial experiments

The Git impact check accepted 13 production paths across three declarations for Stage 9 and 22 paths across six declarations since the original baseline. The unmodified language server passed all 448 tests again during the experiments.

Ten validator experiments use controlled observations. A and C approve the changed snapshot before checking the missing destructor or wrongly classified field. B assigns an unrelated feature, D adds a forbidden keyword, F skips execution, G replays an old result, I exchanges two same-name symbols, K substitutes a nonempty check and L omits one required sibling assertion. Each experiment starts with a passing control. Running `node xenon/engineering/validator-mutations.mjs` prints the observed decisions for each mutation.

In H, editing only the registry failed the applicability check. Editing both catalogs and removing the registered obligation and contract produced a false exception. An independent reviewer rejected it using real workspace results for `~Value` and `~ChildValue`. The PR workflow checks for a current-head approval from a different human with write access and outstanding requests for changes. An independent counterexample showed that an approval initially overrode another maintainer’s objection. Regression tests now cover both review orders and the withdrawal or resolution of an objection. The check cannot determine whether a written rationale is true. Hosted execution and protection against direct pushes depend on repository settings.

E and J compiled separate temporary changes to the production server. Five baseline tests passed. For E the typed service still returned the inferred `Data` hint. The mutated stdio server returned JSON-RPC error `-32601`; the registered wire assertion and the existing inlay parity test failed. The reviewed wire comparison named the fixture, range and expected hint when it received that error. For J the same UTF-16 position (line 0, character 23) returned `: int` both before and after an edit to a boolean. The baseline returned `: bool` after the edit. The independent completion regression also failed on the missing static member `Count`. The server assemblies differed in all three builds and the typed ProjectSystem assembly was identical. Each temporary copy was cleaned up. An earlier restore failed on NuGet access and produced a failed report before any experimental evidence was accepted.

The Windows run of `node xenon/engineering/protocol-mutations.mjs --output build/protocol-mutations.json --temp-root build` returned exit code 0. The permanent validator suite passed 107/107. [Validator decisions and reproduction](validator-mutations.md)

## Stage 11 — CI and cross-repository verification

The compiler workflow checks out the extension at `469e25b5264989d7153a2ca46525bac56beaa1cf`. An extension PR checks out its own merge SHA and requests an exact compiler SHA from the reusable workflow. The Windows editor job obtains the patched LLVM runtime for the checked-out submodule and implementation, installs the locked npm packages, and saves logs, TRX and coverage artifacts. The managed Windows x64 and macOS Arm64 jobs also require results for all three solution test assemblies. The native build matrix retains Windows x64, Windows Arm64 and macOS Arm64.

The complete compiler repeat on Windows x64 passed 4,983/4,983 tests without skips. Matching its TRX and the full LSP TRX against the declarations from the original baseline verified 32 named methods. Five checker tests covered partial execution, missing assemblies and wrong identities. The earlier unfiltered compiler run had one stale expectation among 4,982 tests.

The separate end-to-end suite built and ran its debug and release fixtures against the patched LLVM runtime. All 300 tests passed in 28 minutes 31 seconds. The managed CI verifier accepted the three real suite reports together, including the 32 declared impact methods.

Local failure injections rejected a missing or empty LSP TRX, surplus evidence directories, a summary from another run and an unsuccessful summary. A zero-exit Node filter reproduced a run containing only file placeholders. The validator and extension unit gates now require named passing tests and clear inherited Node filters. The extension unit checker accepted the real 41 tests and rejected the filtered run. The repository's known extension smoke scenarios run in separate VS Code hosts.

The reviewer also removed all 4,312 evidence entries from an otherwise green report and retained its counts. The initial artifact checker accepted it. The revised checker requires each of the 600 compiler anchor groups and all 3,712 catalog contract groups, their assertion identities, outcomes, and consistent per-layer totals. It rejected a duplicate group, another query's evidence, an unjustified session PASS, an incorrect prerequisite count and a failed assertion message paired with a PASS. It verified the fresh combined run `7a78508d-d216-4de2-82fa-ba9f4c30dd58` with 1,178 PASS and 322 exceptions. The final Node suite passed 108/108.

The first complete wrapper attempt exposed a PowerShell environment bug after the compiler and coverage gates passed. The child process received empty collector variables, causing 119 LSP tests to enter collection mode without a run identity. The corrected wrapper removes those environment entries and restores the caller’s original values on exit. The reviewer observed an inherited invalid ID, an empty entry, an absent entry and a Node filter in a real child process before and after an intentionally failed run. Each setting was absent during testing and restored correctly afterward.

After the environment fix the complete LSP suite passed 448/448. A separate clean archive of extension `469e25b` passed `npm ci` with zero advisories, all 41 unit tests and all **nine** committed VS Code development-host scenarios. The working copy adds a tenth scenario. The initial archive check inherited a 7,020-character Windows PATH and its nested npm build could not launch `tsc`. Restricting PATH to the test process’s tools allowed the unchanged archive to build and pass.

The new wrapper run `cb77e0f1-9e6e-48fd-b5a9-c0906f9056db` started with deliberately invalid collection settings and a Node filter. Its strict aggregate `b2a12dba-c50f-4b7c-9719-95c3cd7a83c9` confirmed all 1,178 required cells. All 448 LSP tests and 195 frontend tests passed. The independent reviewer approved the compiler-side configuration and verified the clean extension pairing. The final gate outcomes are recorded in the final audit.

On December 9, 2026 the GitHub API reported zero workflow runs for the then-local compiler and extension heads. Both default branches reported `protected: false`. Hosted results for this epic, Windows Arm64 and macOS Arm64 remain NOT_RUN. Linux has no compiler platform target. The old hosted results in Stage 0 apply to different commits.

The reviewer signed off the two Stage 11 commits, compiler `c0fcb01` and extension `5f85298`. All 12 gates in the Windows run completed successfully. The compiler gate passed 4,983/4,983 in 18 minutes 13 seconds. Both exact commits had zero hosted runs when queried. CMake's platform mapping and XML checks passed, and the same `xenon-llvm-runtime` target used by the editor workflow built successfully on Windows x64.

## Stage 12 — Contributor rules

The compiler repository's AGENTS.md now requires evidence for each feature and layer, negative controls and impact declarations for changes in existing semantics. The [contributor guide](semantic-contract-guide.md) walks through eight development tasks using actual completion, shadowing, inlay and destructor cases. The language services and inventory documents identify historical coverage figures by revision and point contributors to the current contracts. The guide's 18 links, five query bindings and their assertion IDs were checked against tracked files. All 15 selected compiler and typed-service tests passed.

All 448 language server tests passed. Independent review checked eight rules and eight workflows against the implementation, ran both impact commands and reproduced all ten validator experiments. The rules retain explicit required-check names for both repositories, and the guide describes the SDK's actual roll-forward policy.

## Stage 13 — Independent final audit

The [independent audit](coverage-hardening-audit.md) answers all 15 review questions. It includes fresh source substitutions against a real compiler, stdio requests on edited documents, mutations of recorded responses and evidence checks. The reviewer found excess completion candidates at a constructor initializer, conflicting token spans that both received credit and four cases where a local declaration could stand in for an imported XELIB symbol. The compiler and the validator now reject these cases. The independent reviewer approved the integrated changes after repeating the counterexamples. The published NativeAOT CLI also passed its constructor completion probe.

The isolated constructor fix passed three typed compiler tests and a real stdio edit test. Of 46 observations in its fixture only the initializer completion changed, from eight candidates to the two permitted by the grammar. The metadata fix passed a baseline and four separately compiled source substitutions. The reviewer independently held the IDE answers constant and confirmed that each missing origin prevented coverage. The 29 targeted predicate and origin tests passed.

On the first regression attempt the matrix ran before the changes, and two LSP tests compared the older binary with newly updated expectations. That wrapper failed. A fresh clean-extension run initially stopped in preparation because a shortened PATH omitted Windows PowerShell, which generates the CLI icon. Restoring the installed tools to the test process's PATH allowed the unmodified icon target to run.

The clean-extension wrapper used run `19bfee54-3ce4-47f8-a78c-1d6732316e37`. Matrix run `584de1d5-ffe3-4ed2-9fe0-a4bffcf2b5bf` passed all 1,178 requirements with 322 reviewed exceptions. All 59 snapshots matched. The complete LSP suite passed 449 tests, the frontend passed 195 and the Node validator passed 114. The clean extension passed 41 unit tests and all nine committed smoke scenarios. The working extension separately passed the same 41 unit tests and all ten of its local smoke scenarios. Both dependency audits found zero vulnerabilities. The rebuilt NativeAOT command returned `xenon 0.1.0-dev`. A separate final end-to-end run passed 300/300 in 28 minutes 46 seconds.

All 12 wrapper gates passed. The complete compiler suite passed 4,986/4,986 in 18 minutes 55 seconds. The impact verifier confirmed all 34 declared methods in the final compiler, LSP and end-to-end TRX files. The historical Git tests passed 3/3 and the TRX verifier tests passed 5/5.

## Stage 14 — Final report

The [final report](coverage-hardening-results.md) compares the three historical methodologies, defines negative assertions, lists the per-stage commits and records the results by layer and platform. The final independent review confirmed all 34 declared methods against the three real TRX files. The Stage 13 compiler commit is `f5bd286`. The companion extension commit `83ab664` pins its reusable workflow and compiler checkout to the same audited SHA. Its tracked application and test code matches clean extension `469e25b`. The public GitHub API returned zero hosted runs for both audited commits and reported both default branches unprotected on December 9, 2026.

The independent reviewer verified 14 compiler and seven extension commits from Stages 0–13, the report counters and both exact GitHub heads. Re-review confirmed the documented prerequisites, the CMake runtime commands and all local links. The Stage 14 repeat passed all 449 LSP tests and all 38 contextual keyword compiler tests.
