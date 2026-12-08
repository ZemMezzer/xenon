# Feature coverage revalidation

The registry has 100 feature rows and 15 capabilities. The applicability review examined all 1,500 combinations, including the 336 historical exceptions. It made 20 formerly excluded combinations mandatory, added six exceptions and clarified the wording of 100 other decisions. The resulting catalog requires 1,178 combinations and records 322 exceptions. Execution outcomes are reported in the epic ledger.

| Capability made mandatory | Features | Behavior under test |
| --- | --- | --- |
| Inlay hints | Shadowing | The hint belongs to the inferred declaration in its own scope. |
| Implementation | Templates, async functions, imports, aliases, conditional source, binary libraries | The result identifies source declarations satisfying the selected contract in the active compilation, including implementations provided by a binary library's consumer. |
| Document symbols | Function pointers, atomic types, function values | A named declaration that stores the type appears in its owning outline with its signature. |
| Workspace symbols | Function pointers, atomic types, function values, aliases | Search returns the appropriate source declarations and respects the file scope of an alias. |
| Signature help | Context constructors, explicit conversions, layout intrinsics, positional construction | The cursor selects the provider, converted operand, layout operand or positional field at the appropriate site. |
| Type definition | Binary libraries, null literals | An imported signature can resolve to a source type argument. Contextual conversion supplies the nominal pointee of a null pointer. |

Borrow checking and lifetime analysis each acquired three exceptions. TextMate can classify the spelling of a reference or pointer but has no representation of its return origin. The document and workspace symbol protocols describe named declarations. Their fields cannot encode loans or pointer provenance. The remaining contracts for these features use actual reference-return origins, MIR pointer summaries and rejection of invalid lifetimes.

## Evidence and negative controls

| Failure the review reproduced | Required evidence |
| --- | --- |
| An ordinary struct named `Result` passed task classification. A single `Pick` passed an overload check. Ordinary allocation passed checks for an explicit allocator or array allocation. | The compiler supplies the selected protocol operators with valid signatures, distinct overloads, or the allocator and array properties of the actual allocation syntax. |
| An error on an unrelated receiver had the same diagnostic code and text. | The compiler token bounds contain the symptom, the response carries its exact span, code, message and severity, and receiver-dependent contracts also require the receiver type. |
| A source declaration copied the signature and documentation of a metadata function. | The bound library symbol carries a stable XELIB symbol key and an actual library content identity. The source shadow resolves to its own document location. |
| An argument of a nested invocation appeared to belong to an outer call of the same function. | The compiler supplies the selected callee's argument bounds and the intervals of nested argument lists. Signature help checks the active overload, parameter and ordered labels. |
| Two marker names identified one diagnostic or one full-document token request. | Physical source locations identify predicates. File-wide operations use their actual request scope. A single witness cannot fulfill two obligations. |
| A different symbol with the same name supplied a navigation or rename target. | Contracts name targets by file and range. Exact-set checks reject unrelated references, extra edits and duplicate destinations. |
| A previous diagnostics publication survived an edit in the extension host. | The host waits for the matching URI and version and checks the diagnostics that VS Code exposes for that version. |

Compiler syntax, token spelling, bound symbols and optional semantic facts come from the current compilation. Direct service queries run on a separate workspace. Stdio queries use the executable, and editor queries use the freshly built Xenon client inside a VS Code extension development host. The managed in-process dispatch remains an additional check where it actually executes. Snapshots record the returned values independently of the required assertions.
