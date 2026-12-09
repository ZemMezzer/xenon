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
