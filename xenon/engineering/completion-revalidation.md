# Completion coverage revalidation

The catalog has 100 completion contracts with 108 authored assertions. Across the registered layers these require 378 executions, comprising 103 direct Language Services, 69 in-process session, 103 stdio LSP and 103 VS Code assertions. Each positive symbol witness checks the selected candidate's effective insertion, filtering and applicable edit ranges against the source of that fixture step. Some session fixtures select an item by label. Only a complete, unprojected list can prove absence. [Contract catalog](language-service-contracts.json) · [Feature registry](language-feature-registry.json)

| Category | Fixture and query | What the assertion observes |
| --- | --- | --- |
| Variables | `completion-return-operand#restored-ordinary` | The visible local `int answer` after editing the string literal back into an expression. |
| Parameters | `bindings-and-scope#parameters-co` | Parameter `Data seed` in scope. |
| Fields | `expressions-and-accessors#co-usefieldValue` | The instance field `int Value`. |
| Properties | `property-slot-services#completion` | `Result Current` has property kind and detail. |
| Functions | `public-api#function-completion` | Free function `int Twice(int n)`. |
| Methods | `transitive-base-services#completion` | The receiver offers its inherited method `Result Inherited(int n)`. |
| Extension functions | `extension-view-services#completion` | `Choose` binds the `this View&` receiver and displays the remaining parameter `int n`. |
| Structures | `struct-construction-services#completion` | `Cell` is offered as a struct and replaces the intended identifier. |
| Interfaces | `interface-view-services#completion` | `View` is offered as an interface. |
| Enumerations | `declarations-and-control-flow#co-stateTypeState`, `#co-readyReady` | Enum type `State` and its member `Ready` have their respective kinds. |
| Generic types | `closed-interface-services#completion`, `callable-projections#co-fieldUse` | The first offers generic type name `Reader` with detail `Reader<T>`. The second offers the substituted field `Item Value`. A stdio application test also inserts `Box` in `Box<int>`. |
| Constructors | `allocation-protocol-services#initializer-keyword`, `expressions-and-accessors#co-constructMeasure` | The legal constructor initializer targets are `this` and `base`. At positional construction the offered type is `Measure`. |
| Namespaces | `imports-and-profiles#co-qualifiedPalette` | Qualified namespace candidate `Palette`. |
| Imports | `project-import-services#import-namespace`, `#complete` | `Tools` appears as a namespace inside the using directive. The imported function `Blend` appears at the call site. |
| Allocators | `allocator-lifecycle#co-newheapHeap`, `allocation-protocol-services#provider-completion` | Declared allocator type `Heap` and the `Pool* pool` allocation provider. |
| Ownership types | `type-unique-handles#type-head`, `type-shared-handles#type-head`, `type-weak-handles#type-head` | The actual type-forming keywords `unique`, `shared` and `weak`. The existing `#co` requests exercise methods reached through each handle. |
| Built-in types | `primitive-types#clong-completion` | `clong` has primitive-type detail and inserts the type name. |
| Keywords | `completion-return-operand#complete-return-operand` | `new` is available in a return operand. Neither a label nor a disguised insertion/filter for `namespace` or `public` is allowed. |

The ownership type-head and import-target requests close two gaps found in the review. Receiver methods and post-import calls already had witnesses. Four new requests verify the name at the declaration or directive itself, with independent compiler bindings, actual typed/stdio/editor lists, and label-selected session responses. The existing stdio application scenarios additionally apply the resulting change and recheck syntax or binding. [Completion application tests](../tests/Xenon.LanguageServer.Tests/CompletionApplicationTests.cs)

The Windows combined run `76c894a7-6415-4099-971c-afb348ca74db` passed all 378 completion assertions. Across all capabilities it recorded 1,178 passing required cells and 322 reviewed exceptions, with no failed, missing or unexecuted required cells.

## Controlled validator failures

The control is the registered `structs/completion/lsp` assertion `bound-candidate` for `struct-construction-services#completion`. In the observed stdio item, `Cell` has kind 22, detail `Cell · struct`, and insertion and filter text `Cell`. These experiments corrupt a response or validator input after collection. The original service binary is used throughout.

| Experiment | Mutation | Detection |
| --- | --- | --- |
| 1. Effective insertion | Keep the correct label, kind and detail. Set `insertText` to `WRONG_SYMBOL`. | Assertion `FAIL`. |
| 2. Filtering | Set the same item's `filterText` to `NOT_CELL`. | Assertion `FAIL`. |
| 3. Replacement range | Replace UTF-16 range `2:16..2:21` with `Cell`. Its true word starts at `2:17`. | Assertion `FAIL` for replacing the adjacent character. |
| 7. Approving a broken snapshot | Approve a temporary snapshot whose explicit text edit writes `WRONG_SYMBOL` at the correct range. | Snapshot comparison passes. Evaluating the approved result still yields `FAIL`. |
| 8. Counting an unexecuted assertion | Keep the binding and ID, then withhold the stdio observation. Separately remove the definition while retaining the obligation and observation. | The evaluator reports `NOT_RUN` and `MISSING`, respectively. The final report gate rejects both despite the surrounding `PASS` summary and valid assertion ID. |

For each variant the affected assertion was substituted into a copy of the passing combined report with its original summary and IDs intact. The final verifier accepted the control and rejected every corrupted copy.

Run the permanent controls from the compiler repository's `xenon/` directory.

```sh
node --test engineering/completion-edits.test.mjs engineering/completion-contracts.test.mjs engineering/check-language-report.test.mjs
```

The final report gate checks the complete evidence inventory and its states. Current-run collection separately binds the observations to the producer, source fingerprint, fixture and executed requests. See the [collector](coverage-run.mjs) and [final report verifier](check-language-report.mjs).
