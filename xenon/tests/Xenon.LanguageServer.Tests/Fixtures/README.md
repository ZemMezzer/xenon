# Language service fixtures

Add a named `*.fixture.json` beside its reviewed `*.snapshot.json`. The runner opens `entry` as a standalone source, project or workspace. The `files` object holds the relative paths and contents of the project manifests and source files. A step opens its file on first use. Subsequent steps send an unsaved change. Supply `text` to replace the contents and set new markers.

Each query has a unique result ID and a protocol method. Use `diagnostics` to snapshot the publication for the edited version. Use a named marker such as `/*@call*/` and `"at": "call"` for a cursor. For a hover or prepare-rename range, put `/*@word.start*/` and `/*@word.end*/` around the spelling and supply `"selection": "word"`. Markers are removed before the compiler sees the text. Positions count UTF-16 code units. The public-api example covers cross-project definitions, references, rename edits, signature help and a change that introduces and clears a diagnostic.

Run `dotnet test xenon/tests/Xenon.LanguageServer.Tests --filter FullyQualifiedName~LanguageFixtureTests` from the compiler repository. A mismatch writes a sibling `*.actual.json` in the **test binary's Fixtures directory**. Review each difference against the source and expected semantics before editing a checked-in snapshot. The runner only reads the checked-in expectations. Array order is preserved for ranked results, signatures and edits. Locations use fixture-relative paths. Semantic tokens show source spelling, UTF-16 line and columns, classification and modifiers.

TextMate snapshots run in the extension repository through `npm test`. Pair a source in `test/fixtures/snapshots` with a `.xe.scopes.json` file. The test carries the TextMate rule stack across lines and displays changed scopes with their source text and ranges.

## Feature coverage

Register a feature ID and display name in `engineering/language-feature-registry.json`. Each operation in the coverage report is required by default. Record a specific language-level reason for every exception in `notApplicable`. Link an individual query to the feature with `"features": ["free-functions"]`. A compiler query records bound symbol display and compilation diagnostics. A completion query may specify an exact `label` for a focused assertion. Use `inlayHints` for the direct Workspace service. The full completion snapshot keeps ranking visible when the order matters.

For lexical evidence, add an entry to the step's `lexical` array with an ID, cursor marker, expected token text, expected TextMate scope, and feature IDs. The extension tokenizer uses the same buffer and markers as the LSP fixture. Empty results can assert error recovery in a snapshot. Positive registry evidence requires an observable result of the relevant kind.

Every feature needs a compiler anchor in each fixture credited to it. Specify the fixture and compiler query, the expected enclosing syntax node and the expected editor symbol category or lexer token kind. A spelling can distinguish constructs on the same node. The report compares these assertions with the reviewed snapshot and the current compiler observation. A copied anchor cannot establish a second feature.

From the compiler checkout, run `node xenon/engineering/feature-coverage.mjs ../xenon.vscode coverage-report.json` after installing extension dependencies. Each run obtains managed and TextMate observations in a new temporary directory. The tabular report and optional JSON identify missing and failing checks. The command exits unsuccessfully on either. Run the validator's own negative tests with `node --test xenon/engineering/feature-coverage.test.mjs`. Feature variants that share compiler entity kinds require explicit registration during review.
