# Audit of multi-feature fixture assignments

The Stage 3 baseline contained 47 queries with multiple feature tags across 11 fixtures. Those queries accounted for 129 feature assignments. The table records every removed tag and the observable behavior at the corresponding request. All 47 requests remain executable. Executable contracts and required assertion IDs determine current coverage. Candidate checks in the table describe what the response can support and the additional evidence needed for broader claims.

The `allocator-lifecycle` outline and workspace symbol search distinguish constructors and destructors by declaration. The `user-operators` outline distinguishes three operator declarations. These are shared scenarios with individual assertions. A feature present elsewhere in the fixture supplies no evidence for the query.

### Contracts registered in Stage 4

Of the 129 historical assignments, 27 now have independent contracts on 11 of the original queries, covering 31 required assertion IDs. The other 102 assignments have no contract on those requests. A feature may still have evidence from a more relevant request. The catalogue contains 40 contracts including the other requests listed below.

| Fixture | Registered behavior |
| --- | --- |
| allocator-lifecycle | Outline and workspace symbol identities for the allocator type, allocation/deallocation methods, context constructor, allocator field, both ordinary constructors and both destructors. Definition from a delegating initializer selects the integer overload. Implementation from the base destructor reaches the override. |
| async-exceptions | The task type and its resolve, reject and await operator declarations in the outline. |
| bindings-and-scope | The constant declaration in the outline. |
| constrained-interfaces | The generic interface declaration in the outline. |
| declarations-and-control-flow | The enum type and its member declaration in the outline. |
| expressions-and-accessors | The instance field declaration in the outline. |
| generic-callables | The generic type declaration in the outline. |
| hierarchy-members | Separate outline identities for the struct, interface, property and indexer. |
| imports-and-profiles | The namespace declaration in the outline. |
| storage-operations | Both outline assignments were removed. Borrow checking and lifetime analysis lack behavioral evidence in that result. |
| user-operators | Exact declarations in document and workspace symbols and resolved definition targets for addition, implicit conversion and explicit conversion. |

### Other fixtures with multiple features

Six further fixtures anchor more than one feature but never assigned multiple IDs to the same query. Their single-feature queries remain eligible for review individually. The structural tests and ordinary snapshots continue exercising these fixtures. At this stage their observed compiler anchors count toward compiler coverage. Other capabilities require their own contracts.

| Fixture | Review |
| --- | --- |
| ast-contract | Distinct AST/lexical sites for constants, structs, templates and stack arrays. Each classification query addresses one site. |
| generic-base-dispatch | Separate requests exercise inherited implementations, generic fields, overload signatures and protected/static members. The returned target or type must distinguish the member being checked. |
| lifetime-intrinsics | Eleven feature anchors cover operations including allocation, weak locking, dereference and compound mutation. Operand or signature evidence at one intrinsic cannot establish evidence for a sibling intrinsic. |
| literal-expressions | Numeric, character, string and boolean literals have separate token and hover sites. Exact spelling, range and intrinsic type distinguish them. |
| literal-spellings | Different literal spellings and conditional source have individual queries. Source branch activity and preserved line positions require focused assertions. |
| nominal-results | Nineteen feature anchors share a fixture with many nominal type-definition results. Several expressions can resolve to the same struct, so overload, conversion, borrow or dispatch behavior requires a discriminating result. |

## allocator-lifecycle

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `allocator-types`, `allocator-allocation`, `allocator-deallocation`, `context-constructors`, `allocator-fields`, `constructors`, `constructor-delegation`, `destructors` | Separate declaration assertions can identify `Heap`, `+Heap`, `-Heap`, `@Value`, `context`, both `Value` overloads and both destructors by parent, kind, signature and selection. The outline omits the `this` initializer that establishes delegation. |
| `sg-arg` | `allocator-types`, `constructors`, `custom-allocation` | `Value(int n)` and `Value()` are constructor signatures at the argument of `new(heap) Value(2)`. An allocator-sensitive signature contract would need a result that changes with the allocator. |
| `co-providerheap` | `allocator-allocation`, `allocator-deallocation`, `context-constructors` | The only selected item is the local `heap` of type `Heap*`. A provider eligibility check needs a forbidden candidate as well as the accepted one. This response observes no allocation, deallocation or context constructor declaration. |
| `st-newvalue` | `constructors`, `custom-allocation` | `Value` has the `type` token classification. The same classification occurs for an ordinary constructed type. |
| `ho-newvalue` | `constructors`, `custom-allocation` | Hover identifies the selected constructor as `public Value(int n)`. It exposes no allocator binding. |
| `df-newvalue` | `constructors`, `custom-allocation` | The destination selects the `Value(int n)` declaration. Add a separate query for an allocator-dependent target. |
| `td-newvalue` | `constructors`, `custom-allocation` | The destination selects `struct Value`. This identifies the constructed type and does not distinguish the chosen constructor or provider. |
| `rf-newvalue` | `constructors`, `custom-allocation` | The result contains the `Value(int n)` declaration, its delegating `this(1)` reference and this allocation call. Explicit assertions at each range could verify the constructor identity. |
| `rn-newvalueResource` | `constructors`, `custom-allocation` | Edits cover the nominal type and its family of constructor and destructor names. A type-wide rename cannot establish independent rename support for an allocator or a selected constructor overload. |
| `co-newvalueValue` | `constructors`, `constructor-delegation`, `destructors`, `custom-allocation` | The selected item is the `Value` struct. An eligible-type contract would have to test exclusions. Delegation and destructor lookup need their own scenarios. |
| `ws-documentValue` | `constructors`, `constructor-delegation`, `destructors` | Assert separate locations for ordinary constructors and destructors, including the second overload and derived destructor. The workspace response contains names and declarations but omits the `this` initializer. |

## async-exceptions

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `co-makeuseMake` | `async-functions`, `task-types` | The selected item has detail `async Result Make()`. The signature exposes the async modifier and return type. To establish task semantics, verify the operators on that return type. |
| `ds-document` | `async-functions`, `task-types`, `resolve-operators`, `reject-operators`, `await-operators` | The outline contains `Make` with an async signature and `Result` with distinct resolve, reject and await operator children. Each role needs its own parent, signature and declaration range. |
| `sg-makearg` | `async-functions`, `task-types` | The active signature displays `async Result Make()`. The return type spelling alone cannot establish its task protocol. |
| `co-awaitedjob` | `resolve-operators`, `reject-operators`, `await-operators`, `await-expressions` | Selecting `job` reveals an ordinary local of type `Result`. Verify await operand eligibility and resolved result type separately. Operator dispatch needs the actual operator declaration. |

## bindings-and-scope

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `declared-constants` | `constants`, `parameters` | The outline exposes `Limit` as a constant and `Data seed` inside the signature of `Read`. These are separate fields and declarations to assert. |

## constrained-interfaces

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `generic-interfaces`, `interface-inheritance`, `generic-constraints`, `interface-extensions` | `Reader<T>` has a type parameter and `Score` shows a `this Reader<Item>&` receiver. The outlines for `Sequence<T>` and `Take<T>` omit the base interface and where clause. |
| `sg-memberArg` | `generic-interfaces`, `interface-inheritance`, `generic-constraints` | The call on `T` constrained to `Reader<Item>` yields `Item First()`. A substitution contract could also test loss of that candidate after removing the constraint. The call uses no derived interface. |
| `ws-documentReader` | `interface-inheritance`, `generic-constraints` | The search returns `Reader` and `First`. It exposes neither the inheritance edge nor the constraint on `Take`. |

## declarations-and-control-flow

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `enums`, `enum-members`, `thread-local-storage`, `access-modifiers`, `extern-declarations`, `export-declarations` | `State` and its `Ready` child are distinct enum declarations. Names and types for `Cached`, `Stored`, `ReadNative` and `Bridge` omit the thread-local, accessibility, extern and export modifiers. |
| `st-ready` | `enum-members`, `switch-statements` | The case-label `Ready` token has enum-member and readonly classifications. This classification also applies outside a switch. |
| `ho-ready` | `enum-members`, `switch-statements` | The hover text identifies `const State Ready = 2`. It reveals the member value but no switch-specific decision. |
| `df-ready` | `enum-members`, `switch-statements` | The destination is the declaration of enum member `Ready`. A separate test must discriminate binding rules specific to a case label. |
| `rf-ready` | `enum-members`, `switch-statements` | One range is the use in the `case` label. An explicit assertion can require that particular use and the declaration among the references. |
| `rn-readyrenamedReady` | `enum-members`, `switch-statements` | The edits include the `case` label, other member uses and the declaration. Verify the whole expected edit set for the enum rename. |
| `co-readyReady` | `enum-members`, `switch-statements` | The selected completion item is enum member `Ready` after `State.`. Establish any case-specific filtering by testing an inapplicable candidate as well. |
| `td-ready` | `enum-members`, `switch-statements` | The returned type declaration is `enum State`. This type is independent of the enclosing switch. |

## expressions-and-accessors

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `instance-fields`, `property-accessors` | The outline distinguishes field `Value` and property `Current` by kind, range and type. `Current` has no entries for its individual accessors. |

## generic-callables

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `td-choice` | `overloads`, `function-pointers` | Both `Pick` overloads return `Item`, so a wrong overload gives the same type definition. The function-pointer use is a different call site. |
| `ds-document` | `overloads`, `extensions`, `generic-types`, `templates`, `generic-functions` | Assert both `Pick` signatures, the `this` receiver of `First`, `Box<T>` and its parameter, the `CanRead` requirement and `Invoke<T>` separately. A single `Pick` name cannot demonstrate an overload set. |
| `sg-extarg` | `extensions`, `generic-types` | On `Box<Item>`, the signature `Item First<Callables.Item>()` shows the substituted type and omission of the bound extension receiver. These are distinct predicates on a shared result. |

## hierarchy-members

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `structs`, `interfaces`, `inheritance`, `virtual-dispatch`, `properties`, `static-members`, `indexers` | `Item`, `IRead`, `Current` and the indexer `this[int key]` have observable kinds and signatures. Plain `Default` and `Get` entries omit static/virtual modifiers. The outline also omits the inheritance edge. |
| `im-parent` | `structs`, `inheritance` | Requesting implementations at `Base` returns the `Leaf` declaration in its derived-type context. Verify the precise declaration range and exclude an unrelated struct. |
| `sg-callArg` | `inheritance`, `virtual-dispatch` | Both base and override expose `Item Get(int key)`. This call cannot distinguish their identities. An inherited member exclusive to the base or a navigation query can do so. |

## imports-and-profiles

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `namespaces`, `imports`, `aliases`, `conditional-source` | The outline has namespace `Canvas` and aliases `P` and `Q`. The `Build` declaration appears in the active branch. A positive/negative check across named branches can prove conditional visibility. A namespace alias alone does not prove plain import resolution. |
| `st-mixed` | `imports`, `documentation` | `Q.Mix` has function classification. `Q` is a namespace alias. A plain import would require an unqualified use. Token classification carries no documentation. |
| `ho-mixed` | `imports`, `documentation` | The hover contains the public function signature but omits its source documentation sentence. Require that sentence explicitly for a documentation contract. |
| `df-mixed` | `imports`, `documentation` | The qualified name reaches `tools.xe` through `Q`. Verify that exact alias target. Documentation is absent from a location response. |
| `rf-mixed` | `imports`, `documentation` | Returned ranges include alias-qualified `Q.Mix`, the fully qualified use and the declaration. References contain no documentation. |
| `rn-mixedRenamedMix` | `imports`, `documentation` | The edit set includes the alias-qualified use, fully qualified use and source declaration. Cross-file rename takes no input from the documentation comment. |
| `co-mixedMix` | `imports`, `documentation` | The selected `Mix` completion displays its signature but omits the documentation comment. Verify the expected documentation field for documented completion. |
| `td-mixed` | `imports`, `documentation` | The result selects the `Paint` type in `tools.xe`. The type location has no field for a documentation contract. |
| `ws-documentMix` | `imports`, `documentation` | The global search finds the declared `Mix` without relying on imports or the doc comment. Verify its identity as a workspace symbol separately. |
| `sg-mixarg` | `imports`, `documentation` | The selected signature is `Paint Mix(Paint color)` with no documentation text. A documented signature contract requires the expected doc sentence. |

## storage-operations

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `ds-document` | `borrow-checking`, `lifetime-analysis` | The signatures `Item& Borrow(Item& input)` and `Item* Pass(Item* input)` expose references and pointers. To verify borrow checking or lifetime analysis, request diagnostics at an invalid borrow or escape. |

## user-operators

| Query ID | Removed feature assignments | Observable behavior and remaining gaps |
| --- | --- | --- |
| `co-castargnext` | `operator-overloads`, `implicit-conversions`, `explicit-conversions` | The selected completion is the ordinary local `next` of type `Number`. For conversion support, assert the chosen conversion on its use or candidate eligibility in a discriminating context. |
| `ds-document` | `operator-overloads`, `implicit-conversions`, `explicit-conversions` | The outline exposes three distinct members with their typed signatures and declaration ranges, `operator +`, `operator implicit` and `operator explicit`. Each role needs its own assertion. |
