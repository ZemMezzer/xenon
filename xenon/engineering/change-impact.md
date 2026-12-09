# Reviewing language impact

Run the checker against the commits the pull request will compare. The first command lists the source blobs covered by the review. The second validates the declarations committed in the proposed revision.

```sh
node xenon/engineering/change-impact.mjs --changes <base> <head>
node xenon/engineering/change-impact.mjs <base> <head>
```

Add a JSON file under `xenon/engineering/change-impact/`. Record the full base commit and the exact paths and before/after blob IDs from the inventory. A new file has a null before ID. A deletion has a null after ID. Adding the declaration itself leaves the source blob IDs intact.

When recording an earlier change after a later commit has already edited the same file, set `revision` to the full commit ID of the earlier implementation. The checker verifies ancestry and the transition from `base` to `revision`. A series of declarations can then describe successive changes to the same path.

For a squash, validate a temporary commit containing the final tree directly on the current target with `node xenon/engineering/change-impact.mjs <target> <squash-revision>`. If the intermediate commits disappear, replace their records with a declaration for the combined change. Use the target commit as its base, take the final inventory from `--changes`, omit `revision`, and preserve the evidence for every affected feature. After a rebase, verify the records against the new ancestry and review any changed source blobs.

For a behavior change, identify the affected feature in the language feature registry. Link a compiler test, an applicable IDE assertion with its capability, layer, fixture and query, and a real protocol test. Use the assertion that would fail if the behavior regressed. Optional `exceptions` entries record individual excluded operations using the capability and reason from the reviewed applicability inventory. Every feature still needs all three kinds of evidence. Reviewers inspect those links and the results of the referenced tests. Passing the declaration check establishes traceability. Actual query outcomes come from the separate coverage runs.

Both managed CI jobs take the test references from the impact job and run the solution into a fresh TRX directory. For every referenced method, the job matches assembly, fully qualified class and method, then checks each reported xUnit case by its test and execution IDs. An absent method, a skipped case or a failed case fails the job. Core language services validation executes the registered assertions against the compiler checkout. Each client checks its integration in its own CI.

For a change without a language behavior impact, record `noLanguageBehaviorImpact` with the concrete reason for those source blobs. For example, the integration test appends a line comment after the binder class's closing brace. Its original source bytes remain intact. The same check requires a declaration before accepting that edit. A reviewer must decide whether the rationale accounts for the full diff.

## Examples from Xenon history

| Change | Evidence |
| --- | --- |
| Raw pointer value copies, `ec8ed77` | The binder began recognizing an existing `BoundUnaryExpression` with `StarToken` as a value-copy source. The commit also updated MIR and code generation. It changed no files under compiler `Syntax/`. Tests including `CopyThroughRawPointerRetainsNestedSharedFields` and `CopyThroughRawPointerStillRejectsUniqueFields` exercised the ownership consequences. The historical revision lacks an impact declaration and the checker rejects its source diff. |
| Document symbol negotiation, `a013a59` | The compiler resolves the declared field, and the session and stdio outline assertions preserve its identity. A real stdio client checks the field as a child when it supports hierarchy, and checks the URI, field range and containing type with support disabled or omitted. [Reviewed declaration](change-impact/document-symbol-negotiation.json) |
| Inferred local type hints, `825b9fc` | The compiler test distinguishes inferred types for shadowed locals and cross-document symbols. Direct-service, stdio and VS Code assertions check the hint at its declaration. Real stdio tests also check negotiation, UTF-16 ranges, edits and overlay closure. [Reviewed declaration](change-impact/inferred-local-inlay-hints.json) |
| Context-aware completion, `4671eb3` | The checked-in declaration links the local-variable return operand to a compiler and typed completion theory, the named positive and negative assertions at the direct-service, stdio and VS Code layers, and a real process test. At the operand, `new` is allowed and `namespace` is forbidden. After editing to a statement position, the same stdio test expects `return`. [Reviewed declaration](change-impact/contextual-keyword-completion.json) |

Run `node --test xenon/engineering/change-impact-integration.test.mjs` for the reproducible pointer and comment-only examples. Each creates its own temporary Git history, so both work in a shallow checkout or source archive with Git installed.

To repeat the historical audit, run `node xenon/engineering/check-change-impact-history.mjs` in a checkout containing `ec8ed77` and its parent and the history from `54aed2c` through `4671eb3`. The audit reads those objects from a temporary repository. It checks the original ranges, then attaches the reviewed declarations to the same Stage 7 source tree and repeats the check.

All three historical checks passed during the Stage 8 review. The full `ec8ed77` diff and the isolated one-line binder change each required a declaration. The seven Stage 7 source blobs passed with the completion declaration. The complete hardening range passed for 12 source paths with all three declarations. Leaving out the outline declaration rejected the unexplained earlier version of a session file later changed for inlay hints. The two history-independent integration tests also passed, including rejection of a subsequent behavior edit that retained the comment-only rationale.
