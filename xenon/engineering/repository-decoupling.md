# Repository dependency audit

The baseline is compiler commit `08691a0` and extension commit `5247c20`. The accepted Windows x64 validation run `2c346880-c9c4-4b5e-9196-1c07adb1e9e4` paired the compiler with extension `7759d2b`. These numbers describe the input to the migration.

| Validation before migration | Owner | What moves or stays |
| --- | --- | --- |
| 5,023 compiler tests, 467 language server tests, 195 frontend tests | Xenon | Retain the lexer, parser, recovery, binding, stdio, snapshot and structural suites, including the headless EditorFrontend project |
| 59 fixtures and 59 reviewed snapshots | Xenon | Retain source, edit sequences, query IDs, compiler anchors and semantic predicates. Extract TextMate queries by fixture and step |
| 100 features and 15 operations in the combined matrix | Both | Core retains the compiler, typed service, in-process session and stdio evidence. The extension owns TextMate and Extension Host evidence |
| 127 Node validator tests, plus protocol and validator mutations | Both | Retain core predicates and impact/history checks. Transfer editor-only collectors, mutations and assertions with their inputs |
| Compiler vocabulary | Xenon | Export from SyntaxFacts and classifications. Check extension JSON and generated grammar downstream |
| 43 extension unit tests, 9 smoke hosts in the pinned baseline, packaging | Extension | Run from the extension checkout and validate fresh host receipts, scope mappings, generated grammar and the installable VSIX |
| LLVM/native, managed and E2E matrix, applicability review | Xenon | Preserve the platform matrix and required job names |

The combined runner took a mandatory extension path. Coverage included the extension grammar, Node dependencies, editor collector and host in its fingerprints and status. The registry, grouped assertions, lexical fixture entries and some historical impact records named editor evidence. The compiler workflow checked out the extension at a pinned revision, installed npm dependencies and required a host receipt. Conversely the extension invoked the compiler workflow and used sibling paths in npm vocabulary scripts. Both repositories' contributor instructions must follow the new commands.

The baseline has 100 passing compiler feature checks, 98 passing lexical cells and 980 passing cells each on the typed, stdio and editor layers. The in-process session has 464 passing and 516 optional missing cells. Preserve the feature/operation identities, semantic assertions, per-layer outcomes and reviewed exclusions when comparing the two resulting reports.

Migrate editor obligations with their collectors and negative controls, verify their downstream execution, and then retire their upstream gates. Keep common semantics and queried sources in the compiler checkout selected by the extension. A reviewed commit identifies the compiler, LSP, metadata and shared test inputs together.

## Ownership

Xenon defines syntax, binding, project state, diagnostics, classifications and symbol identity. The compiler and Language Services own their typed results. The language server owns translation to the LSP wire protocol and the capabilities it advertises. Core fixtures describe source and edits, the requests a client can make, and their semantic meaning. Core validation can run in a compiler checkout with its normal build prerequisites.

Each client owns its process launcher, negotiated client capabilities, rendering and application of edits. A VS Code grammar scope or a command executed inside an Extension Host belongs to the extension's registry and CI. New clients can reuse the CLI, stdio protocol, vocabulary exporter, feature IDs and reviewed semantic fixtures at a chosen compiler commit. They can add client assertions locally without registering another core layer.

An extension compatibility update selects one immutable compiler commit for its CLI, server, fixtures, contracts and metadata. Generated files in the extension are compared to that source. The extension commit and its existing manifest identify the client under test. Neither repository needs to publish a package or create a release to validate a change.

## Independent architecture review

The reviewer compared the original and split catalogs by feature, capability, fixture, query, assertion ID and predicate payload. All 604 compiler anchors and the 2,234 semantic fixture queries are preserved. The 59 fixtures keep their original source/edit/request sequence after extraction of the lexical overlays. The following numbers count expanded contract bindings, which can attach several assertions to a single report cell.

| Layer | Before | After | Owner |
| --- | ---: | ---: | --- |
| Direct Language Services | 1,041 | 1,041 | Xenon |
| In-process session | 507 | 507 | Xenon |
| LSP over stdio | 1,041 | 1,041 | Xenon |
| VS Code provider | 1,041 | 1,041 | Extension |
| TextMate | 106 | 106 | Extension |

The extension resolves all 1,078 provider predicates from the same source as the selected compiler. Ten rename-rejection predicates need an adapter for the VS Code response. The 139 concrete TextMate probes span 35 fixtures. The other editor exercises and grammar snapshots remain local to the extension.

Independent review found four concrete risks during the migration. The fixes and their checks are recorded here.

- Moving historical impact declarations changed their attribution. Preserve the original source revisions in the records and validate the entire migration range. The three historical examples and the cross-migration test-reference lookup pass.
- The first downstream receipt comparison rejected matching PowerShell arrays. Check normalized scenario lists and require the specific test names in TAP. Controls include missing, duplicate and foreign receipts.
- A changed TextMate expectation with an unchanged assertion ID could fall between reading the catalog and recording its fingerprint. Bind the report to the original catalog contents throughout collection and verify them again when reading the report.
- Moving lexical exclusions also moves responsibility for reviewing them. The extension checks its local applicability inventory and has a PR review check for changes. A test removes a required obligation and changes its status to inapplicable. The validator rejects the change.

The reviewer inspected both active workflow graphs, the public metadata, managed fixture readers, editor collectors, optional layer reporting and the two packages' build/release boundaries. Core CI has no checkout or callback to the extension. The client uses a single compiler revision and can exercise a shared contract without copying its predicate. Release jobs and the existing native and managed platform matrix retain their previous triggers. Each integration owns its own required checks and evidence.
