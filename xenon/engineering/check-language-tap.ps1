function Read-LanguageTap([string]$Text, [string[]]$RequiredNames) {
    $count = [regex]::Match($Text, '(?m)^# tests ([1-9]\d*)\s*$')
    if (!$count.Success -or $Text -notmatch "(?m)^# pass $($count.Groups[1].Value)\s*$") {
        throw 'Missing TAP results or incomplete test run'
    }
    foreach ($counter in 'fail','cancelled','skipped','todo') {
        if ($Text -notmatch "(?m)^# $counter 0\s*$") { throw "Nonzero or missing TAP counter: $counter" }
    }
    foreach ($name in $RequiredNames) {
        $escaped = [regex]::Escape($name)
        if ($Text -cnotmatch "(?m)^ok \d+ - $escaped\r?$") { throw "Missing execution of named test: $name" }
    }
    return @{ passed = [int]$count.Groups[1].Value; requiredNames = $RequiredNames }
}
