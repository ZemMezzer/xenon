# Final language services reliability results

## What changed

The old contract accepted a completion with the correct label after its insertion or filter was deliberately changed to a different name. The shared contract now resolves the effective edit, checks both insert and replace ranges against the marked document, and checks filtering and any declared sort key. Real stdio and VS Code tests apply the item, submit the changed source and verify the declaration it resolves to.

The compiler and real LSP originally returned ordinary symbols at all 12 sampled excluded positions. The syntax tree now identifies suppressed carets using lexer tokens, trivia and conditional-source bounds. Language Services returns immediately at those carets. At the same UTF-16 offset, removing quotes around `answer` changed the actual editor response from zero items to 38 language candidates and 24 editor snippets. A compiler scope witness checks the declaration visible at that position.

All eight adversarial experiments detected the intended regression. Five challenged insertion, filtering, ranges, snapshot approval or omitted evidence. Three rebuilt compiler mutations leaked names inside comments or strings or suppressed them after the closing quote. Independent review also caught a forbidden word hidden behind another label, a supplementary-character test-client error, an out-of-scope local mistaken for a witness and a smoke check that accepted duplicate scenario runs. Each was corrected and replayed. [Coverage by category](completion-revalidation.md) · [Production mutations](completion-mutations.md) · [Independent review of all 15 questions](final-reliability-review.md)

CI now publishes three terminal checks across the two repositories. Each requires explicit success from its prerequisites. The wrapper ties the coverage report to its producer UUID, checks named TRX results and verifies each editor host's scenario and run ID. Skipped tests and duplicate smoke scenarios fail validation. The compiler pins extension harness `7759d2b`, and the extension pins compiler and reusable workflow `d981062`.

## Windows x64 acceptance

| Check | Result |
| --- | --- |
| Compiler, full LSP, editor frontend | 5,023/5,023, 467/467 and 195/195 respectively |
| Native end-to-end | 300/300 across both build profiles and the test harness |
| Node validator and extension unit tests | 127/127 and 43/43 |
| Registry and snapshots | All 1,178 required cells passed across 100 features and 15 operations. The other 322 have reviewed N/A decisions. Snapshot comparison found zero differences. |
| Completion and editor integration | All 378 assertions in 359 groups, 54 feature hosts and nine named smoke hosts passed. |
| CI, build and impact evidence | All 12 wrapper gates passed, including vocabulary, TextMate and mutation checks. All three declared methods matched fresh TRX results. `Build.bat win_x64` published a working NativeAOT CLI. |

The final run used SDK 10.0.404 and VS Code 1.135.0. The optional in-process session layer has 516 cells without a registered session assertion. The typed, stdio and editor requirements for those capabilities are independently evaluated. The run UUIDs and local artifact locations are recorded in the [execution log](final-reliability.md#stage-6--final-independent-review).

## Local commits

| Stage | Compiler | Extension |
| --- | --- | --- |
| 0. Reproduce findings | `d9e7a62` | |
| 1. Validate effective edits | `fce4e1d` | `da8ab14` |
| 2. Suppress excluded contexts | `df7bd83` | |
| 3. Revalidate coverage and adversarial cases | `a16f2f5` | |
| 4. Enforce required CI outcomes | `99fe1e9` | `7759d2b`, `b1e2549` |
| 5. Update contributor rules | `d981062` | |
| 6. Complete independent review | `12e87ff` | `5247c20` |
| 7. Record the technical report | This commit, `docs: report final language services reliability improvements` | |

## Maintainer actions after integration

Publish the paired revisions, run hosted CI including macOS Arm64 and Windows Arm64, then activate and verify the required checks on both `main` branches. On 9 December 2026 the public GitHub API reported both branches unprotected and zero hosted runs for compiler `12e87ff` and extension `5247c20`. All commits were created locally. [Exact check names, publication order and branch settings](final-reliability.md#activating-required-checks)
