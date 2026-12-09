# Reproducing completion suppression mutations

The Stage 3 experiment used compiler revision `df7bd836674df26aa2f5b0ca69252109dba3164e`, Windows x64 and .NET SDK 10.0.404. All three variants built successfully. The existing typed and stdio tests rejected each variant.

| Isolated change | Typed tests failed (of 37) | Stdio test failed (of 1) |
| --- | ---: | ---: |
| Unmodified compiler | 0 | 0 |
| Omit the exclusion for a single-line comment | 4 | 1 |
| Allow a caret inside a string token | 4 | 1 |
| Suppress completion immediately after a closed string | 1 | 1 |

## Rebuild one change at a time

Start in the compiler repository root with its patched LLVM runtime already built. The following PowerShell commands create a copy under `build` using only files from the specified revision and the runtime required by the compiler test project.

```powershell
$revision = 'df7bd836674df26aa2f5b0ca69252109dba3164e'
$copy = (New-Item -ItemType Directory -Path ("build/completion-" + [guid]::NewGuid())).FullName
git archive --format=zip --output="$copy/source.zip" $revision xenon icon.png LICENSE cmake/GenerateWindowsIcon.ps1 cmake/tests/indvars-catchswitch.ll
Expand-Archive -LiteralPath "$copy/source.zip" -DestinationPath $copy
New-Item -ItemType Directory -Path "$copy/build/win_x64/llvm-runtime" | Out-Null
Copy-Item -LiteralPath build/win_x64/llvm-runtime/libLLVM.dll -Destination "$copy/build/win_x64/llvm-runtime"
Push-Location "$copy/xenon"
```

Run both commands on the clean copy, then run them after each change. Restore the changed file from the archive before applying the next change. Each command rebuilds its test project and writes an individual result in the copy.

```powershell
$typed = 'FullyQualifiedName~ExcludedCaretsSuppressTheWholeTypedCompletionList|FullyQualifiedName~CodeBoundariesAndSpecializedContextsPreserveTypedCompletions'
$wire = 'FullyQualifiedName~StdioSuppressesExcludedCaretsAndRestoresCandidatesAfterUnicodeEdits'
dotnet test tests/Xenon.Compiler.Tests/Xenon.Compiler.Tests.csproj -c Release -m:1 --filter $typed --logger trx
dotnet test tests/Xenon.LanguageServer.Tests/Xenon.LanguageServer.Tests.csproj -c Release -m:1 --filter $wire --logger trx
```

1. In `src/Xenon.Compiler/Syntax/Lexer.cs`, remove `ExcludedCarets.Add(TextSpan.FromBounds(start + 1, _position));` immediately before `if (isDocumentation)` in the single-line comment branch.
2. In `src/Xenon.Compiler/Syntax/SyntaxTree.cs`, add `token.Kind != SyntaxKind.StringLiteralToken &&` to the interior-token condition in `IsCompletionSuppressed`.
3. In `Lexer.LexString`, move `ExcludedCarets.Add(new TextSpan(_position, 0));` immediately above `if (!terminated)`. This extends the exclusion one caret past a closing quote.

Check each TRX for the intended assertion failure. For the first two changes, the live test reports returned candidates in `no-line` and `no-string`, respectively. For the third, the required local `counter` is missing after the closed string. Return to the original directory with `Pop-Location` and remove the temporary copy after saving the reports.

## Observed candidates

Independent typed and stdio collectors both requested completion at four carets in one CRLF document. The markers below show their positions.

```xenon
namespace Tools;
struct Cell { public int Value; }
int Read(int counter) {
// 🌒 cou|nter
var s = "🌒co|unter"|;
return |counter;
}
```

| Variant | In comment | In string | After closing quote | Return operand |
| --- | ---: | ---: | ---: | ---: |
| Control | 0 | 0 | 5 | 39 |
| Comment exclusion removed | 56 | 0 | 5 | 39 |
| String interior allowed | 0 | 39 | 5 | 39 |
| Closing boundary extended | 0 | 0 | 0 | 39 |

Every nonempty list contained the parameter `counter`. The collectors and the failing regression tests loaded the same compiler assembly for each variant. The local experiment retained the fixture, both observation envelopes, TRX results and SHA-256 hashes of the rebuilt assemblies before deleting its temporary source and build directories.
