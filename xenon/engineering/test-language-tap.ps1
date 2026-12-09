$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'check-language-tap.ps1')
$directory = [IO.Directory]::CreateTempSubdirectory('xenon-tap-')
try {
    $file = Join-Path $directory.FullName 'sample.test.cjs'
    $name = 'required semantic behavior'
    [IO.File]::WriteAllText($file, "require('node:test')('$name', () => {});")
    $complete = & node --test --test-reporter=tap $file
    if ($LASTEXITCODE -ne 0) { throw 'Positive TAP control failed' }
    $null = Read-LanguageTap ($complete -join "`n") @($name)
    $filtered = & node --test --test-reporter=tap --test-name-pattern=unrelated $file
    if ($LASTEXITCODE -ne 0) { throw 'Could not exercise a filtered Node invocation' }
    try {
        $null = Read-LanguageTap ($filtered -join "`n") @($name)
    } catch {
        if ($_.Exception.Message -match 'Missing execution|Missing TAP results|Nonzero or missing TAP counter') { return }
        throw
    }
    throw 'The required test was filtered out and incorrectly counted as passing'
} finally {
    $directory.Delete($true)
}
