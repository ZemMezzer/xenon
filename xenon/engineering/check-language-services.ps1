[CmdletBinding()]
param([Parameter(Mandatory)][string]$Extension)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$extensionPath = (Resolve-Path -LiteralPath $Extension).Path
$compilerPath = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$managedPath = Join-Path $compilerPath 'xenon'
$runId = [guid]::NewGuid().ToString()
$artifactRoot = Join-Path $compilerPath 'build/language-services'
$null = New-Item -ItemType Directory -Force -Path $artifactRoot
$artifacts = (New-Item -ItemType Directory -Path (Join-Path $artifactRoot $runId)).FullName
$summaryFile = Join-Path $artifacts 'summary.json'
$npm = if ($IsWindows) { 'npm.cmd' } else { 'npm' }
. (Join-Path $PSScriptRoot 'check-language-trx.ps1')
. (Join-Path $PSScriptRoot 'check-language-tap.ps1')
. (Join-Path $PSScriptRoot 'check-language-summary.ps1')

$gates = [ordered]@{}
foreach ($name in Get-LanguageServiceGateNames) {
    $gates[$name] = [ordered]@{ state = 'NOT_RUN' }
}
$summary = [ordered]@{ runId = $runId; started = [DateTimeOffset]::UtcNow.ToString('o'); state = 'NOT_RUN'; gates = $gates }
function Save-Summary {
    $summary | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath "$summaryFile.tmp" -Encoding utf8
    [IO.File]::Move("$summaryFile.tmp", $summaryFile, $true)
}
function Invoke-Gate([string]$Name, [scriptblock]$Body) {
    $gate = $gates[$Name]
    if ($null -eq $gate -or $gate.started) { throw "Unknown or repeated language service gate: $Name" }
    $gate.started = [DateTimeOffset]::UtcNow.ToString('o')
    $gate.log = "$Name.log"
    $log = Join-Path $artifacts $gate.log
    $null = New-Item -ItemType File -Path $log
    Save-Summary
    Write-Host "Running $Name ($log)"
    try {
        & $Body
        $gate.state = 'PASS'
    } catch {
        $gate.state = 'FAIL'
        $gate.error = $_.Exception.Message
        Add-Content -LiteralPath $log -Value $gate.error
        throw
    } finally {
        $gate.finished = [DateTimeOffset]::UtcNow.ToString('o')
        Save-Summary
    }
}
function Invoke-Check([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments 2>&1 | Tee-Object -FilePath $log -Append | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Command $Arguments exited with code $LASTEXITCODE" }
}
function Invoke-ManagedSuite([string]$Name, [string]$Project, [string[]]$Methods = @(), [string[]]$Classes = @(), [string[]]$Cases = @()) {
    Invoke-Gate $Name {
        $gate.artifact = "$Name.trx"
        Invoke-Check dotnet @('test', $Project, '-c', 'Release', '-m:1', '--results-directory', $artifacts,
            '--logger', "trx;LogFileName=$($gate.artifact)")
        $assembly = (Split-Path $Project -Leaf) + '.dll'
        $gate.result = Read-LanguageTestResult (Join-Path $artifacts $gate.artifact) $assembly $gate.started $Methods $Classes $Cases
    }
}

$oldEnvironment = @{}
# A developer's single-scenario or collection settings must not weaken an unfiltered acceptance run.
$overrides = @('XENON_TEST_EXECUTABLE','XENON_TEST_ONLY_SCENARIO','XENON_TEST_INSTALLED','XENON_TEST_RUN_ID','XENON_TEST_INTEGRATION_REPORT',
    'XENON_FEATURE_RESULTS','XENON_FEATURE_COLLECT_ONLY','XENON_FEATURE_RUN_ID','XENON_FEATURE_INPUT_HASH',
    'XENON_WIRE_RESULTS','XENON_DIRECT_RESULTS','XENON_OVERLAY_OBSERVATION','NODE_OPTIONS','NODE_TEST_NAME_PATTERN','VSTestTestCaseFilter')
Write-Host "Language services artifacts: $artifacts"
Save-Summary
Push-Location -LiteralPath $managedPath
try {
    foreach ($key in $overrides) {
        $oldEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
        Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue
    }
    Invoke-Gate 'prepare' {
        foreach ($key in $overrides) {
            if (Test-Path -LiteralPath "Env:$key") { throw "Inherited test setting was not removed: $key" }
        }
        & (Join-Path $PSScriptRoot 'test-language-trx.ps1')
        & (Join-Path $PSScriptRoot 'test-language-tap.ps1')
        & (Join-Path $PSScriptRoot 'test-language-summary.ps1')
        $cli = 'src/Xenon.Cli/Xenon.Cli.csproj'
        Invoke-Check dotnet @('build', $cli, '-c', 'Release', '-m:1')
        $target = & dotnet msbuild $cli '-getProperty:TargetPath' '-p:Configuration=Release'
        if ($LASTEXITCODE -ne 0) { throw 'Could not locate the managed CLI' }
        $target = (Resolve-Path -LiteralPath ($target -join "`n").Trim()).Path
        $appHost = [IO.Path]::GetFileNameWithoutExtension($target)
        if ($IsWindows) { $appHost += '.exe' }
        $cliDirectory = Split-Path $target -Parent
        $env:XENON_TEST_EXECUTABLE = (Resolve-Path -LiteralPath (Join-Path $cliDirectory $appHost)).Path
        $properties = & dotnet msbuild tests/Xenon.Compiler.Tests/Xenon.Compiler.Tests.csproj '-p:Configuration=Release' '-getProperty:XenonLLVMRuntimeDirectory,XenonLLVMRuntimeName'
        if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the patched LLVM runtime for compiler tests' }
        $runtime = (($properties -join "`n") | ConvertFrom-Json).Properties
        if (-not $runtime.XenonLLVMRuntimeName) { throw 'No test LLVM runtime is defined for this host' }
        $source = (Resolve-Path -LiteralPath (Join-Path $runtime.XenonLLVMRuntimeDirectory $runtime.XenonLLVMRuntimeName)).Path
        $destination = Join-Path $cliDirectory $runtime.XenonLLVMRuntimeName
        $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        if (!(Test-Path -LiteralPath $destination) -or (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $hash) {
            Copy-Item -LiteralPath $source -Destination $destination
        }
        $gate.result = @{ runtime = $runtime.XenonLLVMRuntimeName; sha256 = $hash }
    }
    Invoke-Gate 'coverage' {
        $gate.artifact = 'coverage.json'
        $report = Join-Path $artifacts $gate.artifact
        Invoke-Check node @('engineering/feature-coverage.mjs', $extensionPath, $report)
        $producerId = Get-LanguageCoverageRunId $log
        $checked = & node engineering/check-language-report.mjs $report $gate.started $producerId
        if ($LASTEXITCODE -ne 0) { throw 'The combined coverage artifact did not verify' }
        $gate.result = $checked | ConvertFrom-Json -AsHashtable
    }
    $structural = @('EverySyntaxKindComesFromAReviewedNodeOrLexerDecision','EveryConcreteSymbolIncludingTypesHasBeenReviewed',
        'WireLegendPreservesEveryClassificationAndModifierBit','DiagnosticCodesBelongToReviewedCompilerFamilies') |
        ForEach-Object { "Xenon.LanguageServer.Tests.LanguageEntityCoverageTests.$_" }
    $applicationMethod = 'Xenon.LanguageServer.Tests.CompletionApplicationTests.AcceptedWireItemChangesOnlyTheExpectedTextAndBindsInContext'
    $applicationCases = 'identifier','partial','astral-prefix','astral-suffix','member','qualified','extension',
        'generic','keyword','constructor','allocator','ownership' | ForEach-Object { "$applicationMethod(scenario: `"$_`")" }
    $mandatoryLsp = @($structural) + @('Xenon.LanguageServer.Tests.LanguageFixtureTests.RegisteredScenariosExerciseEveryConcreteSyntaxNode',
        'Xenon.LanguageServer.Tests.LanguageFixtureTests.MatchesReviewedSnapshot',
        'Xenon.LanguageServer.Tests.LanguageFixtureTests.StdioSuppressesExcludedCaretsAndRestoresCandidatesAfterUnicodeEdits',
        'Xenon.LanguageServer.Tests.LanguageFixtureTests.ExcludedCompletionEvidenceRequiresTheLocalInScopeAtThisCaret',
        'Xenon.LanguageServer.Tests.CompletionApplicationTests.PlausibleWrongInsertTextBindsTheDecoyEvenWhenLabelAndDiagnosticsLookCorrect',
        'Xenon.LanguageServer.Tests.StdioFixtureTests.CompletionObservationsPreserveEffectiveEditsAndLiteralText',
        'Xenon.LanguageServer.Tests.StdioFixtureTests.RegisteredMethodsReturnReviewedWireResults')
    Invoke-ManagedSuite 'lsp' 'tests/Xenon.LanguageServer.Tests' -Methods $mandatoryLsp -Cases $applicationCases
    Invoke-ManagedSuite 'frontend' 'engineering/Xenon.EditorFrontend.Tests' -Classes @('Xenon.Compiler.Tests.Syntax.LexerTests',
        'Xenon.Compiler.Tests.Syntax.ParserTests','Xenon.Compiler.Tests.Syntax.EditorRecoveryTests')
    Invoke-Gate 'vocabulary' {
        Invoke-Check dotnet @('run', '--project', 'engineering/Xenon.EditorVocabulary', '-c', 'Release', '--', '--check',
            (Join-Path $extensionPath 'scripts/editor-vocabulary.json'))
    }
    Invoke-Gate 'node' {
        Invoke-Check node @('--test', '--test-reporter=tap', 'engineering/*.test.mjs')
        $gate.result = Read-LanguageTap (Get-Content -LiteralPath $log -Raw) @(
            'an unrelated struct completion cannot establish destructor coverage',
            "one maintainer's approval cannot override another maintainer's unresolved review",
            'A wrong insertion fails the bound struct completion on every layer',
            'B wrong filtering fails even if the struct inserts correctly',
            'C verify the insert and the replacement ranges independently against this source',
            'D a bad effective edit, command, format or extra edit fails with a correct label and insertText',
            'E approving a wrong effective completion edit leaves the independent assertion red',
            'F LSP defaults, precedence and declared filtering permit legitimate differences',
            'a differently labeled semantic candidate cannot filter or insert a forbidden return-operand keyword',
            'only a complete, unprojected, empty response proves suppression in this literal',
            'an empty response requires this compiler exclusion and an independently bound visible local',
            'after the edit a snippet cannot replace the bound local and an empty list fails',
            'the wrapper rejects stale reports, omitted cells and skipped required layers despite a PASS summary',
            'adversarial validator experiment A', 'adversarial validator experiment L')
    }
    Invoke-Gate 'validator-mutations' {
        $gate.artifact = 'validator-mutations.json'
        $json = & node engineering/validator-mutations.mjs
        if ($LASTEXITCODE -ne 0) { throw 'Validator mutations failed' }
        $json | Set-Content -LiteralPath (Join-Path $artifacts $gate.artifact) -Encoding utf8
        $experiments = (($json -join "`n") | ConvertFrom-Json).experiments
        if (($experiments.id -join ',') -ne 'A,B,C,D,F,G,H,I,K,L' -or @($experiments | Where-Object control -ne 'PASS').Count) {
            throw 'Incomplete validator mutations'
        }
        $gate.result = @{ experiments = @($experiments.id) }
    }
    Invoke-Gate 'protocol-mutations' {
        $gate.artifact = 'protocol-mutations.json'
        $path = Join-Path $artifacts $gate.artifact
        Invoke-Check node @('engineering/protocol-mutations.mjs', '--output', $path, '--temp-root', (Join-Path $compilerPath 'build'))
        $record = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
        if ($record.state -ne 'PASS' -or -not $record.cleaned -or $record.experiments.E.state -ne 'DETECTED' -or
            $record.experiments.J.state -ne 'DETECTED') {
            throw 'Incomplete protocol mutations'
        }
    }
    Push-Location -LiteralPath $extensionPath
    try {
        Invoke-Gate 'grammar' { Invoke-Check $npm @('run','check:grammar') }
        Invoke-Gate 'extension-unit' {
            $env:NODE_OPTIONS = '--test-reporter=tap'
            try { Invoke-Check $npm @('run','test:unit') }
            finally { Remove-Item Env:NODE_OPTIONS -ErrorAction SilentlyContinue }
            $gate.result = Read-LanguageTap (Get-Content -LiteralPath $log -Raw) @(
                'extension manifest wires the production bundle and required contributions',
                'lexical execution report identifies the grammar, input fixture and executed queries',
                'editor diagnostics wait through a stale notification and a delayed VS Code collection update')
        }
        Invoke-Gate 'extension-integration' {
            $gate.artifact = 'extension-integration.jsonl'
            $env:XENON_TEST_RUN_ID = $runId
            $env:XENON_TEST_INTEGRATION_REPORT = Join-Path $artifacts $gate.artifact
            if (Test-Path -LiteralPath $env:XENON_TEST_INTEGRATION_REPORT) { throw 'Host receipt already exists' }
            Invoke-Check $npm @('run','test:integration')
            $gate.result = Read-LanguageHostReceipt $env:XENON_TEST_INTEGRATION_REPORT $runId
        }
    } finally { Pop-Location }
    $mandatoryCompiler = 'ExcludedCaretsSuppressTheWholeTypedCompletionList','CodeBoundariesAndSpecializedContextsPreserveTypedCompletions' |
        ForEach-Object { "Xenon.Compiler.Tests.ProjectSystem.ContextualKeywordTests.$_" }
    Invoke-ManagedSuite 'compiler' 'tests/Xenon.Compiler.Tests' -Methods $mandatoryCompiler -Classes @('Xenon.Compiler.Tests.ProjectSystem.DocumentLanguageServicesTests')
    $summary.finished = [DateTimeOffset]::UtcNow.ToString('o')
    $summary.state = 'PASS'
    Assert-LanguageServiceSummary $summary $artifacts
} catch {
    $summary.state = 'FAIL'
    throw
} finally {
    foreach ($key in $oldEnvironment.Keys) {
        if ($null -eq $oldEnvironment[$key]) { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($key, $oldEnvironment[$key]) }
    }
    Pop-Location
    $summary.finished = [DateTimeOffset]::UtcNow.ToString('o')
    Save-Summary
    Write-Host "Language services $($summary.state): $summaryFile"
}
