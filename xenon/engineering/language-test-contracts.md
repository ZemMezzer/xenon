# Language test inputs for clients

Select one Xenon commit and use a checkout of that revision for every input below. The Git object ID identifies the source for the CLI, language server, vocabulary, semantic contracts and fixtures. The client's manifest and checkout identify the client. A compatibility change updates the commit selected by the client.

| Input relative to the managed solution | Consumer |
| --- | --- |
| `engineering/Xenon.EditorVocabulary` | Generate lexical metadata from compiler syntax facts and classifications, including primitive types, reserved prefix, contextual operations, fixed tokens and suffixes |
| `engineering/language-entities.json` | Read semantic token types and modifiers, in wire order. The structural suite compares both arrays with the server and checks every modifier bit |
| `engineering/language-feature-registry.json` | Discover stable feature IDs, applicable operations, required assertions and compiler anchors |
| `engineering/language-service-contracts.json` | Resolve the predicates for a feature, capability, fixture and query |
| `tests/Xenon.LanguageServer.Tests/Fixtures` | Open the reviewed source, follow the marked edit sequence and issue requests against the corresponding document version |

From the managed solution directory, export the vocabulary to a client-selected path. Use the same command with `--check` to compare a generated copy. A mismatch returns a nonzero exit code.

```powershell
dotnet run --project engineering/Xenon.EditorVocabulary -c Release -- --write vocabulary.json
dotnet run --project engineering/Xenon.EditorVocabulary -c Release -- --check vocabulary.json
```

A new LSP client can start the built CLI with `lsp`, negotiate its capabilities through `initialize` and read the semantic token legend from the response. Its integration suite can execute the shared fixture requests, normalize native client responses and check the applicable predicates. Client rendering, grammar and process-launch expectations belong in that client's tests.
