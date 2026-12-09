function Get-LanguageServiceGateNames {
    'prepare','coverage','compiler','lsp','frontend','vocabulary','node','validator-mutations','protocol-mutations','impact'
}

function Get-LanguageCoverageRunId([string]$LogPath) {
    $announcement = @(Select-String -LiteralPath $LogPath -CaseSensitive -Pattern '^Xenon combined coverage run ([0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$')
    if ($announcement.Count -ne 1) { throw 'Expected exactly one combined coverage producer run ID' }
    return $announcement[0].Matches[0].Groups[1].Value
}

function Assert-LanguageServiceSummary([System.Collections.IDictionary]$Summary, [string]$Directory) {
    if ($Summary.scope -cne 'core') { throw 'Expected a core validation summary' }
    $id = Split-Path $Directory -Leaf
    if ($id -cne ([guid]$id).ToString() -or $Summary.runId -cne $id -or $Summary.state -cne 'PASS') {
        throw 'Evidence directory, run identity or outcome differs'
    }
    $names = @(Get-LanguageServiceGateNames)
    if ($Summary.gates.Count -ne $names.Count) { throw 'Incomplete or unexpected language service gates' }
    if (-not $Summary.started -or -not $Summary.finished) { throw 'Missing run timestamps' }
    foreach ($name in $names) {
        $gate = $Summary.gates[$name]
        if ($name -cnotin $Summary.gates.Keys -or $gate.state -cne 'PASS' -or
            -not $gate.started -or -not $gate.finished -or $gate.log -cne "$name.log" -or
            -not (Test-Path -LiteralPath (Join-Path $Directory "$name.log") -PathType Leaf)) {
            throw "Missing or incomplete gate: $name"
        }
        if ([DateTimeOffset]$gate.started -lt [DateTimeOffset]$Summary.started -or
            [DateTimeOffset]$gate.finished -lt [DateTimeOffset]$gate.started -or
            [DateTimeOffset]$gate.finished -gt [DateTimeOffset]$Summary.finished) {
            throw "Gate timestamps outside this run: $name"
        }
    }
    if ($Summary.gates.coverage.result.id -cne (Get-LanguageCoverageRunId (Join-Path $Directory 'coverage.log'))) {
        throw 'Coverage evidence belongs to another producer run'
    }
}
