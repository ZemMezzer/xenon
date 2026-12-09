# Editor-independent validation results

Xenon validates the language and protocol from its own checkout. The extension uses compiler revision `88d8b012e1f0f1739038dbfa8d5cbfa2a994c8e2` for its CLI, shared fixtures, assertions and vocabulary. This is a source commit. The extension manifest and compiler version files retain their existing versions.

## Implementation ledger

| Stage | Compiler | Extension |
| --- | --- | --- |
| 0 · Dependency audit | `1996f9f` | Inventory in the compiler audit |
| 1 · Ownership | `5844066` | Downstream responsibilities documented alongside the compiler boundary |
| 2 · Independent core runner | `893e75c` | |
| 3 · Coverage and contracts | `91fb56f` | `ca720dd` |
| 4 · Shared metadata and compatible revision | `88d8b01` | `59bc55c` |
| 5 · Receipt validation, collectors and integration tests | `ea29e24`, `8bb06b9` | `98c7749` |
| 6 · Required CI workflows | `dd02847` | `66eae35` |
| 7 · Retire cross-repository instructions | `415d800` | Standalone commands in stages 4–6 |
| 8 · Isolation and negative controls | `82f5caf` | `4d38443` |
| 9 · Contributor rules and commands | `29f1a04` | `2499155` |
| 10 · Independent architecture audit | `1a13ebc` | `a48a0b0`, `ca88bc7` · Unit evidence and editor negative cases |
| 11 · Acceptance report | This document | Final verification uses `ca88bc7` |

The reviewer traced all 127 original Node tests. Core retains 117 by name plus four renamed to reflect their core scope. Six whole tests moved to the extension. The editor portions of mixed tests also run downstream, including range application, indexer rename rejection, scope identity and multi-feature attribution.

The native matrix and release workflows retain their original triggers. The migration touches neither the compiler's language implementation nor the LSP handlers. The detailed catalog comparison records which predicates, queries and layers moved. [Dependency inventory and review](repository-decoupling.md)

## Reproduce

Install the SDK selected by the compiler checkout, PowerShell 7, Node.js and the patched LLVM runtime for the active platform. On a configured Windows x64 checkout, build the runtime with `cmake --build build/win_x64/cmake --config Release --target xenon-llvm-runtime`. Core validation uses Git history for language impact. Supply `-ImpactBase` and `-ImpactHead` to review a specific range, as CI does.

From the compiler root:

```powershell
pwsh -File xenon/engineering/check-language-services.ps1
```

From the extension root, point to a checkout of the SHA in `engineering/compiler-revision.txt` with its matching patched LLVM runtime:

```powershell
npm ci
pwsh -File engineering/check-editor.ps1 -Compiler <compiler-checkout>
```

## Independence experiments on Windows x64

| Experiment | What ran and what it established |
| --- | --- |
| A/B · Standalone core with VS Code unavailable | Local Git clone with its own build directory and the patched LLVM DLL. The developer profile, roaming and local application data were redirected to fresh directories. A preflight confirmed the absence of a sibling extension checkout and of `code` and `code-insiders` on PATH. Core collected real managed, direct-service and stdio evidence. |
| C · Core semantic regression | Core validator mutations compare independent semantic assertions and snapshots. The protocol probes exercise production dispatch in isolated copies, including removed inlay hints and ignored document edits. |
| D · Grammar regression | A real TextMate run tokenized 139 probes. Changing the decimal integer scope in a temporary grammar turned numeric suffix coverage from PASS to FAIL. The other 97 applicable lexical cells still passed. |
| E · Broken editor startup | A real development host passed the control scenario. A temporary defect in LSP startup produced exit 1 and zero successful host receipts. The temporary mutation was restored. |
| F · Incompatible metadata | The compiler export and exact comparison passed. The comparator rejected incompatible JSON. The downstream suite also rejected modified generated vocabulary. |
| G · Missing editor evidence | Removing a required host binding yielded MISSING. A wire response without an editor observation yielded NOT_RUN. Duplicate, absent or foreign host receipts were rejected. |
| H · Shared contract regression | An independent reviewer changed the expected token for `Default` from field to method in a temporary copy of a shared contract. The core and editor predicates both switched from PASS to FAIL on the recorded field/static observation. This experiment replayed the observation. |
| I · Another client | A standalone Node stdio client negotiated capabilities, opened the shared source and requested symbols and semantic tokens. All 28 token types and eight modifiers matched the compiler inventory. The response identified `Default` as a static field and the server exited successfully. |

## Local Windows x64 verification

Core ran from a clean clone of `82f5caf`. Subsequent compiler commits update documentation. Editor acceptance used clean checkouts of extension `ca88bc7` and the pinned compiler `88d8b01`. The editor commit packages the existing version `0.1.0`.

| Check | Result |
| --- | --- |
| Full compiler suite | 5,023/5,023 passed |
| Full language server and headless frontend suites | 467/467 and 195/195 passed |
| Core Coverage | 100 features, 1,080 required cells passed, 320 reviewed exceptions. All required producers executed. The optional in-process session retains its baseline of 464 covered and 516 unregistered semantic cells |
| Core Node validators and mutations | 121/121 passed, ten validator mutations and two isolated production protocol mutations detected |
| Core vocabulary and language impact | Export and exact comparison passed. All three historical impact tests and six TRX verifier tests passed. The impact verifier found all 35 declared methods in the compiler and LSP results and confirmed both native E2E profiles |
| Native compiler | CMake `check` passed, including static LLVM smoke, compiling and executing the sample with NativeAOT, and source cleanliness. The Windows executable icon verification also passed |
| Native E2E | 300/300 passed without skips |
| Extension installation, build and package | Locked npm install, type checking, bundling, vocabulary, grammar, VSIX packaging and independent artifact verification passed |
| Extension tests | 43/43 unit and 20/20 engineering tests passed. All 54 real feature-coverage hosts, nine development-host scenarios and nine installed-extension scenarios completed |
| Editor Coverage | 980 required provider cells and 98 required lexical cells passed, with 322 reviewed exceptions and zero required FAIL, MISSING or NOT_RUN cells |

The final core summary is `7ee71e7a-7c9d-4ad6-b5e1-5dbdb2e5be3a`, with coverage producer `0a57aa2a-54af-4e36-9901-98a5e7dc29f3`. All ten gates passed. Comparing the two current reports with the previous combined matrix preserved 3,193 core evidence groups and 1,147 editor evidence groups, including 3,303 core and 1,184 editor assertion results.

The final editor run ID is `175e1c9e-7104-4cae-8bcd-8e2677858e69`. Its installed VSIX SHA-256 is `7b937460b39dbb3e1b7e9a9527c1c36c75dd65bbcfdad0b368c1ea5c33b8cfa0`. The two pre-existing local extension test edits also passed in separate development and installed runs (ten scenarios each). They remain outside the migration commits.

## GitHub Actions

Both repositories run `.github/workflows/language-services.yml` on pull requests and on pushes to `main`. The compiler job checks out its own repository and LLVM submodule, builds the CLI, and invokes Core Validation. The extension job checks out its event revision and the selected compiler SHA, installs locked npm dependencies, then invokes its own runner. Both workflows validate artifacts from the current invocation, publish reports and expose an always-evaluated required status. A failed or skipped validation job fails its required status.

The compiler's existing `.github/workflows/ci.yml` also builds native code, runs the managed and end-to-end platform jobs and matches declared impact evidence to TRX results. The two applicability workflows validate independent reviews for pull requests that change coverage exceptions. All changed workflow files passed actionlint 1.7.12. For the separate pre-existing matrix, that linter needed the documented `windows-11-vs2026-arm` label supplied in a temporary config. [GitHub-hosted runners reference](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)

## Hosted checks and branch settings

After the compatible compiler commit is reachable on GitHub, the extension workflow can check it out by SHA. On the compiler's protected branch require **Required compiler validation**, **Required language services validation** and **Review coverage exceptions**. On the extension's protected branch require **Required extension validation** and **Review editor coverage exceptions**. The exception checks require independent review for changes to the respective catalogs.

Hosted Actions execution, Windows Arm64, macOS Arm64 and external branch protection verification are maintainer checks. Local Windows x64 tests and workflow lint do not establish their hosted results.
