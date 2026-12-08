[CmdletBinding()]
param([Parameter(Mandatory)][string]$Extension)

$ErrorActionPreference = 'Stop'
$extensionPath = (Resolve-Path -LiteralPath $Extension).Path
$compilerPath = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$report = Join-Path $compilerPath 'build/language-feature-coverage.json'
$npm = if ($IsWindows -or $env:OS -eq 'Windows_NT') { 'npm.cmd' } else { 'npm' }

function Invoke-Check([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command $Arguments exited with code $LASTEXITCODE" }
}

Push-Location (Join-Path $compilerPath 'xenon')
try {
    # Collect both diagnostics before a failing snapshot in the full suite can stop the job.
    & node engineering/feature-coverage.mjs $extensionPath $report
    $coverageExit = $LASTEXITCODE
    Invoke-Check dotnet @('test', 'engineering/Xenon.EditorFrontend.Tests', '-c', 'Release', '-m:1')
    Invoke-Check dotnet @('test', 'tests/Xenon.LanguageServer.Tests', '-c', 'Release', '-m:1')
    Invoke-Check dotnet @('run', '--project', 'engineering/Xenon.EditorVocabulary', '-c', 'Release', '--',
        '--check', (Join-Path $extensionPath 'scripts/editor-vocabulary.json'))
    Invoke-Check node @('--test', 'engineering/*.test.mjs')
    Invoke-Check node @('engineering/protocol-mutations.mjs', '--output',
        (Join-Path $compilerPath 'build/protocol-mutations.json'), '--temp-root', (Join-Path $compilerPath 'build'))
    $cliProject = 'src/Xenon.Cli/Xenon.Cli.csproj'
    $target = & dotnet msbuild $cliProject '-getProperty:TargetPath' '-p:Configuration=Release'
    if ($LASTEXITCODE -ne 0) { throw 'Could not locate the built CLI' }
    $appHost = [IO.Path]::GetFileNameWithoutExtension($target.Trim())
    if ($npm -eq 'npm.cmd') { $appHost += '.exe' }
    $executable = Join-Path ([IO.Path]::GetDirectoryName($target.Trim())) $appHost
} finally {
    Pop-Location
}

Push-Location $extensionPath
$previousExecutable = $env:XENON_TEST_EXECUTABLE
try {
    $env:XENON_TEST_EXECUTABLE = (Resolve-Path -LiteralPath $executable).Path
    Invoke-Check $npm @('test')
    Invoke-Check $npm @('run', 'test:integration')
} finally {
    $env:XENON_TEST_EXECUTABLE = $previousExecutable
    Pop-Location
}
if ($coverageExit -ne 0) { throw "Language feature coverage exited with code $coverageExit" }
