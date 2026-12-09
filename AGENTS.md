# Definition of done for Xenon language changes

Xenon owns the editor-independent compiler, Language Services, LSP and core validation. Each client owns its integration, grammar and rendering tests. New clients consume the published interfaces and revision-matched contracts without changing Core CI.

Deliver each language change and its applicable IDE coverage in the same task. Record the reason for every inapplicable operation in the feature registry.

1. Update tokenization and parsing, including recovery, when the syntax changes.
2. Update binding, type information, symbol identity and access rules in the compiler semantic model.
3. Implement compiler behavior and check valid programs, failures and diagnostic locations.
4. Export vocabulary from the authoritative compiler definitions and test tokenizer changes against those definitions.
5. Verify semantic classifications and modifier bits at declarations and uses.
6. Check completion in context, including incomplete source. Verify the displayed candidate, its effective filtering and the edit applied at the caret. Resolve the inserted reference when its declaration matters.
7. Verify hover text and its selected source span.
8. Verify definition, type definition and implementation navigation where applicable.
9. Check references, prepare-rename and rename against symbol identity, including collisions.
10. Verify signature candidates and the active argument/overload.
11. Check IDE diagnostics against compiler diagnostics after editing.
12. Exercise unfinished and erroneous input, recovery and subsequent valid edits.
13. Add or extend representative compiler and LSP fixtures for a language change. Give each confirmed IDE defect a regression test that exercises the affected LSP request against the source or edit that reproduced it.
14. Add or update reviewed snapshots. Inspect changed values, ranges and diagnostic IDs before accepting them.
15. Update `xenon/engineering/language-feature-registry.json`, compiler anchors and the applicable entity inventories.
16. Build the compiler, run its affected tests and the entire `Xenon.LanguageServer.Tests` project, then run core validation. Report commands, results and any unverified platform.
17. Justify each inapplicable operation by language semantics. Include document/workspace symbols and inferred hints in the registry review.

Keep language semantics in the compiler and typed queries in Language Services. Do not suppress compiler diagnostics, disable tests, weaken CI, or replace snapshot expectations to conceal a regression.

## Evidence required for a language change

- Treat fixture feature IDs as metadata. Bind each required cell to a compiler anchor and reviewed assertion IDs for the relevant operation, source location and layer.
- Keep snapshot comparisons and semantic predicates independent. Approve an intentional snapshot change only after checking its contract and reviewing the resulting file diff.
- Reuse an existing fixture, collector and predicate when they express the behavior. Put shared invariants in a common predicate and keep feature-specific facts in the registered assertion. Extend the existing mechanism when a supported result needs an additional observation.
- Use the syntax tree's lexical exclusion decision on all completion paths. Test the entire excluded list and a nearby legal position where the expected candidate is visible.
- Specify the observable behavior of the feature. For example, destructor search must identify the actual destructor, owner and declaration range. A list containing a struct name supplies no evidence for destructor search.
- For a query shared by several features, provide a distinct relevant witness for every claim. Keep useful smoke tests even when they establish no feature-specific result.
- Exercise each applicable surface independently. Use the compiler model, direct typed service and stdio server where required. Report an in-process session check separately. For editor changes, add a regression that sends the affected LSP request on the changed syntax or editing scenario.
- Write negative assertions for plausible wrong answers, including invalid completion keywords and inaccessible extension members. Distinguish same-name symbols, exact reference sets and rename edits, and field versus local token classification.
- Declare the impact of semantic changes even when the syntax, AST and symbol enums are unchanged. Bind the declaration to the changed source blobs, compiler and protocol tests and affected IDE assertions. [Change impact rules](xenon/engineering/change-impact.md)
- Report PASS only for executed assertions from the current run. Preserve FAIL, MISSING and NOT_RUN and investigate the specific layer. Give each NOT_APPLICABLE exception a semantic rationale in both catalogs and obtain independent review. Keep diagnostics, contracts and CI gates enabled.

The contributor guide shows how to extend a feature, inspect a report, change a handler or snapshot, and test a coverage failure. [Semantic contract guide](xenon/engineering/semantic-contract-guide.md)

## Run the checks

Build the patched LLVM runtime for the active platform, for example `cmake --build build/win_x64/cmake --config Release --target xenon-llvm-runtime` after configuring Windows x64. From this checkout run `pwsh -File xenon/engineering/check-language-services.ps1`. Open `build/language-services/<run-id>/summary.json` and `coverage.json`. Report E2E and platform results separately.

Core coverage describes compiler and protocol behavior. Preserve the semantic contracts when splitting a feature across clients. Clients consume the shared fixtures and metadata from one Xenon revision and keep editor-specific assertions in their own repository. [Language test inputs](xenon/engineering/language-test-contracts.md)

On compiler `main`, require **Required compiler validation**, **Required language services validation** and **Review coverage exceptions**. Require independent review for changes to fixtures, snapshots, exceptions and workflows.
