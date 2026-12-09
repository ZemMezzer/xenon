# Final language services reliability checks

## Stage 0 — Windows x64 baseline

The starting revisions were compiler `297b73f` and extension `83ab664`. The existing SDK selection resolved to .NET 10.0.404. The compiler's contextual keyword suite passed 38/38, the complete language server suite passed 449/449 and the semantic predicate unit tests passed 25/25. The preceding [coverage report](coverage-hardening-results.md) records the last complete matrix at these product sources.

| Finding | Reproduction | Required change |
| --- | --- | --- |
| Completion item edits | The stdio server returned `Cell`, kind 22, detail `Cell · struct`, for `struct-construction-services#completion`. Changing only its insertion to `WRONG_SYMBOL` and filtering text to `NOT_CELL` still passed the registered `structs` assertion in the evaluator. Changing the label failed. The typed API carries a candidate name. The wire DTO also supplies plain insertion, filtering and sorting strings. The editor may omit redundant fields and supply ranges. | Check effective insertion, filtering and supported edits on the layer that supplies them. Exercise the resulting change to the document. |
| Excluded source | Independent typed and stdio clients queried a document with a visible parameter and local. Both returned ordinary names inside line and block comments, string and character literals and inactive conditional source. Keywords were absent there. The normal expression control returned 39 candidates. | Carry frontend suppression through ordinary symbol lookup and verify lexical boundaries, edits and each IDE layer. |
| Enforcement | Compiler CI builds platform targets, checks change impact, runs managed and native end-to-end tests and uploads results. The cross-repository job checks fresh snapshots, contracts, coverage, stdio, grammar and real editor hosts. Failure and stale-report paths exist. Both workflows pin their companion inputs. The public GitHub branch API returned `protected: false` for both `main` branches and zero hosted runs for both starting SHAs. | Check skip/failure propagation and document the exact required contexts and activation steps for maintainers. |

A separate 16-request typed/stdio comparison reproduced the leaks at all 12 excluded positions, including escapes and unterminated literals. All four positive controls returned 39 candidates on each surface. The reviewer independently reran the Cell substitution and the excluded-caret requests on both APIs. Raw results used for this baseline are under `build/reliability-baseline/` and `build/frh0-critic/`. The scope is completion behavior, its existing validators and CI enforcement. Hosted integration, macOS, Windows Arm64 and external branch settings are reserved for the maintainer.

## Stage 1 — Applying the returned completion

The shared completion predicate applies each ordinary candidate in insert and replace mode to the marked fixture source. It resolves list defaults and optional fields, checks the filter and any declared sort key, validates UTF-16 ranges, and compares the entire edited document with the expected result. The typed service exposes the candidate name. The session and stdio collectors retain protocol edits, and the editor collector retains the ranges that VS Code assigns. A snippet from a separate editor provider cannot establish a Xenon symbol assertion.

Real stdio tests apply identifier, member, qualified name, extension, generic, constructor, allocator, ownership and keyword completions. They submit the edited document, check relevant syntax and diagnostics, and resolve named references to the expected declaration. The incomplete-source case also checks the location of the unrelated diagnostic. A real editor host applies the selected local and checks its definition.

Mutations cover wrong insertion, filtering, insert and replacement ranges, edit precedence, conflicting edits and a deliberately approved incorrect snapshot. Independent review also found a forbidden keyword disguised by a different label and an incorrect test-client range for a supplementary-plane letter. Replaying the alternate-label mutations now fails for both fields. Real stdio tests cover supplementary letters on both sides of the caret.

Windows x64 results were 38/38 contextual compiler tests, 463/463 full LSP tests, 122/122 Node tests and 41/41 extension unit tests with grammar validation and a successful extension build. All 354 registered completion assertions passed (97 typed, 63 session, 97 stdio and 97 editor). The accepted editor sample used 42 fresh development hosts and an immutable CLI directory. The compiler workflow pins the reviewed extension harness at `da8ab14`.

## Stage 2 — Completion in excluded text

The syntax tree exposes explicit suppression for comment interiors, excluded conditional source and the interior of non-word tokens. It reuses lexer token bounds for strings, characters, numeric literals and operators. The lexer records the end caret of an unterminated literal, and the conditional frontend records an empty final line in an inactive block. The language service checks this decision before walking syntax or obtaining a semantic model. Namespace, member, constructor and ordinary expression completion keep their existing lookup paths.

The locals fixture records a visible declaration and the compiler's decision at the caret. It requests the full completion list inside a string, removes the quotes and requests completion again at the same UTF-16 offset. At offset 74 the real editor returned zero items inside the string and then 38 language items, including the bound local `answer`, plus 24 editor snippets. The stdio and session regression also follows incremental edits around an astral character and CRLF, checks the published document version, and exercises inactive source and malformed input at EOF.

Independent review exercised 32 paired typed and stdio cases. It also reproduced a false coverage claim when the marked declaration was moved into a closed block. The compiler evidence now identifies the visible local by its signature and declaration span at the caret. Replaying three compiled sources accepted the original declaration at 43..49, rejected a closed scope, and rejected a same-name local declared at offset 66. The restored-code assertion passed in each experiment. A second review confirmed that exclusion takes effect before both syntax walks on a document with 15,000 statements.

Windows x64 passed 75/75 contextual compiler tests, 467/467 full LSP tests and 126/126 Node tests. All eight new layer assertions passed, including the final VS Code host. The impact verifier resolved both compiler methods, the stdio method and the registered IDE assertions. Only the extended return-operand fixture required a snapshot change.

## Stage 3 — Revalidation and adversarial checks

The [18-category audit](completion-revalidation.md) added four missing witnesses in existing fixtures: the `unique`, `shared` and `weak` type names, and the namespace in a `using` directive. The reviewers checked corrupt insertion, filtering, replacement, approved snapshots and skipped mandatory assertions. Three separately rebuilt [production mutations](completion-mutations.md) leaked candidates in comments, leaked them inside strings, or suppressed legitimate names just beyond a closing quote. Each failed typed and real stdio checks. The ordinary expression control continued to return 39 candidates.

The complete Windows matrix `76c894a7-6415-4099-971c-afb348ca74db` passed 1,178 required cells, including 378 completion assertions, with 322 reviewed exceptions and zero snapshot differences. All 54 editor hosts completed. A preliminary collection correctly invalidated its results when fixtures changed during execution. The independent report verifier accepted the fresh rerun. The compiler context tests passed 75/75, the full LSP suite 467/467 and Node 126/126. `Build.bat win_x64` published the NativeAOT CLI, which returned `xenon 0.1.0-dev` and agreed with the typed service on all 32 independent stdio probes.

## Stage 4 — Required validation

Two terminal compiler checks and one terminal extension check require successful prerequisites even when another job was skipped or cancelled. The impact job verifies execution of its named Node and Python tests. Its managed result check requires debug and release native fixtures. A passing harness-only TRX previously satisfied the end-to-end assembly check.

The wrapper verifies all 12 named gates, gate timestamps and logs, the producer's coverage UUID, named completion tests and all 12 application cases. The editor fingerprint includes the language configuration, grammar and contributed snippets. The extension writes a run-scoped receipt only after a host scenario succeeds. In a real nine-window experiment, replacing the loose-file scenario with a second project scenario produced nine zero exits. The new verifier rejected the duplicate and accepted the nine distinct receipts from the control. The compiler workflow pins the reviewed extension harness at `7759d2b`.

Local checks covered 125 compiler aggregate input combinations. Only three successful prerequisites produced success. The Python job rejected empty, renamed, skipped and expected-failure tests, and the Node job rejected an empty suite. All 127 Node tests passed, including editor fingerprint mutations. The Windows PowerShell summary, TAP and TRX verifier tests passed. The previous 449-test LSP report lacked a required method and was rejected. A fresh coverage report presented under another valid producer UUID was also rejected.

### Activating required checks (historical configuration)

This section describes the paired workflows used at the time of this report. For the current independent workflows and required checks, use the [repository rules](../../AGENTS.md) and [ownership guide](repository-decoupling.md).

| Repository and target | Required check names in GitHub Actions |
| --- | --- |
| `ZemMezzer/xenon`, `main` | **Required compiler validation** (all native platforms, both managed/E2E platforms and language impact), **Required language services validation** (paired Windows run), **Review coverage exceptions** (pull requests). |
| `ZemMezzer/xenon.vscode`, `main` | **Required extension validation** (the outcome of the pinned reusable compiler/extension workflow). |

1. Publish the extension harness commit first so the compiler workflow can check it out. Publish the compiler commit containing the new reusable workflow. Then publish the extension workflow that references that compiler SHA in both `uses` and `compiler-ref`. These commits may be made reachable on integration branches before merging either PR.
2. Open a PR targeting each `main`. Verify that the current PR revision shows each named check in the table, all expected platform jobs, and the combined evidence artifact for that run. The compiler native matrix covers Windows x64, Windows Arm64 and macOS Arm64. Managed and native end-to-end tests run on Windows x64 and macOS Arm64.
3. In each repository, open **Settings → Branches** and edit the protection rule for `main` or create one with that exact branch pattern. Enable **Require a pull request before merging**, at least one approving review, and dismissal of stale approvals when new commits are pushed.
4. Enable **Require status checks to pass before merging** and **Require branches to be up to date before merging**. Select the exact check names listed for this repository and select GitHub Actions as their expected source. Keep the native and managed matrices enabled. The aggregate jobs require an explicit success result from each prerequisite.
5. Apply the rule to administrators, enable **Do not allow bypassing the above settings**, keep bypass permissions empty, and keep force pushes and deletions disabled. Save the rule. Verify on a test PR that a missing, failing or cancelled required check prevents merging and that the latest revision must pass. [GitHub branch protection settings](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-protected-branches/managing-a-branch-protection-rule)

These are maintainer actions after publication. At baseline the public API returned `protected: false` for both default branches. Hosted CI, macOS Arm64, Windows Arm64 and activation of the external rules are deferred to the maintainer.

## Stage 5 — Contributor rules and maintenance review

The [repository rules](../../AGENTS.md) and [contributor guide](semantic-contract-guide.md#add-a-completion-regression) cover reproducing a defect, anchoring a candidate, applying its actual edit, asserting exclusions and reporting unexecuted checks. New language features retain their compiler and editor fixture requirements. Shared edit checks use the existing contract evaluator, and lexical suppression uses the compiler syntax tree.

Independent review identified two repeated filters for editor snippets. Both constructor-initializer and protocol-member checks now use the common candidate list and retain their own exact membership rules. The excluded-position assertion still inspects the complete raw list. Running the documented examples passed 11/11 Node checks and 14/14 stdio tests. Every local file link in the updated guidance resolved.

The complete Node suite passed 127/127, the compiler context suite 75/75 and the complete LSP suite 467/467 after the simplification.

## Stage 6 — Final independent review

The [independent review](final-reliability-review.md) answers all 15 questions against compiler test sources at `d981062` and the extension harness at `7759d2b`. The Windows x64 run used .NET SDK 10.0.404 and VS Code 1.135.0. All 50 tracked files in the clean extension input matched the pinned tree. The checked-in workflow calls the same compiler revision that supplied the final validators.

All 12 gates passed in `build/language-services/2c346880-c9c4-4b5e-9196-1c07adb1e9e4/`. Compiler tests passed 5,023/5,023, the complete LSP suite 467/467, editor frontend 195/195, Node 127/127 and extension units 43/43. Vocabulary, grammar, snapshots, 54 feature hosts and nine named smoke hosts passed. The ten validator mutation controls and two isolated protocol mutations also passed. The final matrix producer UUID was `abd0002e-98f2-46ae-91e5-7d141da9e40b`.

The separate native E2E run passed all 300 tests: 145 debug fixtures, 121 release fixtures and 34 harness/process tests. The impact verifier matched all three methods declared for this change against the current compiler and LSP results and confirmed both native profiles. The three input TRXs and their SHA-256 hashes are recorded in `build/frh-final-impact.log`.

## Stage 7 — Technical report

The [final results](final-reliability-results.md) distinguish the original completion-contract gap from the production suppression defect and list corrected CI gaps, experiments, checked revisions and Windows x64 outcomes. A read-only GitHub check after stage 6 found zero hosted runs for the two local heads and both default branches unprotected. The maintainer retains publication, hosted platform testing and branch-rule activation.
