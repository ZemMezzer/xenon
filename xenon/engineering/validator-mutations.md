# Validator mutation experiments

From the `xenon` directory, run `node engineering/validator-mutations.mjs` to obtain the JSON results or `node --test engineering/*.test.mjs` for the standard suite. Both entry points execute the same ten experiments. A failed control or an undetected mutation produces a nonzero exit code.

These experiments test the validator with controlled input. Each feature case loads the checked-in fixture, the registered predicates and the independently declared required assertion IDs. Each simulated surface gets its own copy of reviewed response data. The control evaluates the complete capability across its selected scenarios and layers. The output records the result after one mutation. Experiments A and C write and verify their modified snapshots inside fresh temporary directories. Experiment G fingerprints actual file bytes in an isolated directory. The suite removes each directory on success and failure. Live compiler, stdio and editor executions have separate runners.

| Experiment | Mutated input | Result detected |
| --- | --- | --- |
| A | Remove both destructor declarations from workspace symbols, then approve the changed snapshot | Snapshot matches. Both destructor assertions fail. |
| B | Add the destructor feature ID to the successful `Cell` struct completion | Struct completion passes. Destructor completion remains MISSING despite its own passing compiler anchor. |
| C | Give the static field `Default` the semantic token class `variable`, then approve the changed snapshot | Snapshot matches. The field classification fails at the same source span. |
| D | Insert `namespace` in the complete item list at a return operand | Only the `no-namespace` requirement fails. |
| F | Skip the registered definition query for the inner shadowed name while executing the outer query | Inner assertion and cell are NOT_RUN. The evidence check used by CI's contracts command fails. |
| G | Replay the previous producer envelope after changing the implementation bytes | The producer is NOT_RUN. Both a fresh run ID and a changed fingerprint independently invalidate the envelope. |
| H | Waive destructor workspace search using an incorrect justification | Editing just the registry fails validation. The coordinated change requires human judgment, as described below. |
| I | Redirect definition of the inner `x` to the location of the identically named outer `x` | The inner definition fails. The outer definition remains valid. |
| K | Keep a nonempty symbol response and replace a mandatory predicate with `nonEmpty` | The contract schema rejects the replacement. |
| L | Execute the base destructor assertion after removing the overriding destructor predicate, retaining its mandatory ID | The base assertion passes, the override is MISSING and the capability is MISSING. |

## Human review of applicability

Experiment H submits the rationale “Workspace search has no independently named destructor declaration to index.” The registry-to-inventory check rejects this one-sided edit. Updating both documents still leaves contradictory obligations and contracts. Removing those too produces NOT_APPLICABLE under the automatic checks. The JSON exposes this outcome and explicitly marks manual review as required.

An independent reviewer rejected that proposed exemption. The `allocator-lifecycle` search returns `~Value` in `Allocation.Value` at `main.xe 16:20..16:25` and `~ChildValue` in `Allocation.ChildValue` at `main.xe 18:45..18:55`. Both declarations have their own registered assertion. The Stage 9 report, run `d4286061-3c31-486c-8e05-8e97db91bd95`, also records both assertions passing in the direct service, session, stdio and editor. The automatic consistency check cannot establish that a justification is true or enforce an independent approval of coordinated file changes.
