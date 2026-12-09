function Get-LanguageServiceGateNames {
    'prepare','coverage','compiler','lsp','frontend','vocabulary','node','validator-mutations','protocol-mutations','grammar','extension-unit','extension-integration'
}

function Get-LanguageCoverageRunId([string]$LogPath) {
    $announcement = @(Select-String -LiteralPath $LogPath -CaseSensitive -Pattern '^Xenon combined coverage run ([0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$')
    if ($announcement.Count -ne 1) { throw 'Expected exactly one combined coverage producer run ID' }
    return $announcement[0].Matches[0].Groups[1].Value
}

function Assert-LanguageServiceSummary([System.Collections.IDictionary]$Summary, [string]$Directory) {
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

function Read-LanguageHostReceipt([string]$Path, [string]$RunId) {
    $required = @('using','allocators','xws','xeproj','dynamic-configuration','loose','outside-workspace','multi-root','nested-topology')
    $scenarios = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        $record = $line | ConvertFrom-Json -AsHashtable -ErrorAction Stop
        if ($record -isnot [System.Collections.IDictionary] -or $record.runId -cne $RunId -or
            $record.scenario -isnot [string] -or $record.scenario -cnotmatch '^[a-z0-9]+(?:-[a-z0-9]+)*$' -or
            -not $scenarios.Add($record.scenario)) { throw 'Duplicate or invalid VS Code host receipt' }
    }
    foreach ($scenario in $required) {
        if (-not $scenarios.Contains($scenario)) { throw "Missing VS Code host scenario: $scenario" }
    }
    return @{ scenarios = @($scenarios | Sort-Object); successfulHostExits = $scenarios.Count }
}
