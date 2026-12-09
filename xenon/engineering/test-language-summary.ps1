$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'check-language-summary.ps1')
$temp = [IO.Directory]::CreateTempSubdirectory('xenon-language-summary-')
try {
    $id = [guid]::NewGuid().ToString()
    $directory = $temp.CreateSubdirectory($id).FullName
    $gates = [ordered]@{}
    foreach ($name in Get-LanguageServiceGateNames) {
        $gates[$name] = @{ state = 'PASS'; log = "$name.log"; started = '2001-01-01T00:00:01Z'; finished = '2001-01-01T00:00:02Z' }
        $null = New-Item -ItemType File -Path (Join-Path $directory "$name.log")
    }
    $control = @{ state = 'PASS'; runId = $id; started = '2001-01-01T00:00:00Z'; finished = '2001-01-01T00:00:03Z'; gates = $gates }
    $producerId = [guid]::NewGuid().ToString()
    $control.gates.coverage.result = @{ id = $producerId }
    $coverageLog = Join-Path $directory 'coverage.log'
    Set-Content -LiteralPath $coverageLog -Value "Xenon combined coverage run $producerId"
    Assert-LanguageServiceSummary $control $directory
    function Expect-Rejection([scriptblock]$Check) {
        try { & $Check } catch { return }
        throw 'The evidence validator accepted an invalid run'
    }
    foreach ($change in @(
        { $copy.gates.Remove('coverage') },
        { $copy.gates.lsp.state = 'NOT_RUN' },
        { $copy.gates.grammar.state = 'FAIL' },
        { $copy.gates.extra = $copy.gates.node },
        { $copy.gates.compiler.started = '1999-01-01T00:00:00Z' },
        { $copy.gates.prepare.log = 'grammar.log' },
        { $copy.runId = [guid]::NewGuid().ToString() },
        { $copy.gates.coverage.result.id = [guid]::NewGuid().ToString() }
    )) {
        $copy = $control | ConvertTo-Json -Depth 6 | ConvertFrom-Json -AsHashtable
        & $change
        Expect-Rejection { Assert-LanguageServiceSummary $copy $directory }
    }
    Add-Content -LiteralPath $coverageLog -Value "Xenon combined coverage run $producerId"
    Expect-Rejection { Assert-LanguageServiceSummary $control $directory }
    $path = Join-Path $directory 'extension-integration.jsonl'
    $lines = @('using','allocators','xws','xeproj','dynamic-configuration','loose','outside-workspace','multi-root','nested-topology') |
        ForEach-Object { @{ runId = $id; scenario = $_ } | ConvertTo-Json -Compress }
    Set-Content -LiteralPath $path -Value $lines
    if ((Read-LanguageHostReceipt $path $id).successfulHostExits -ne 9) { throw 'Invalid VS Code receipt control' }
    foreach ($bad in @(
        ,@($lines[0..7])
        ,@($lines[0..7] + $lines[0])
        ,@($lines + $lines[0])
        ,@($lines[0..7] + $lines[8].Replace($id, [guid]::NewGuid().ToString()))
        ,@($lines[0..7] + 'Exit code: 0')
    )) {
        Set-Content -LiteralPath $path -Value $bad
        Expect-Rejection { $null = Read-LanguageHostReceipt $path $id }
    }
} finally {
    $temp.Delete($true)
}
