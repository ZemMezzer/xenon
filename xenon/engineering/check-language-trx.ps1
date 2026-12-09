function Read-LanguageTestResult([string]$Path, [string]$Assembly, [DateTimeOffset]$Started,
                                [string[]]$RequiredMethods = @(), [string[]]$RequiredClasses = @(), [string[]]$RequiredCases = @()) {
    $document = [xml](Get-Content -LiteralPath $Path -Raw)
    $run = $document.TestRun
    if ($null -eq $run -or $run.NamespaceURI -ne 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010' -or
        ([DateTimeOffset]$run.Times.start) -lt $Started -or ([DateTimeOffset]$run.Times.finish) -lt ([DateTimeOffset]$run.Times.start)) {
        throw "Invalid or stale test run in $Path"
    }
    $counters = $run.ResultSummary.Counters
    $total = [int]$counters.total
    if ($run.ResultSummary.outcome -ne 'Completed' -or $total -le 0 -or [int]$counters.executed -ne $total -or
        [int]$counters.passed -ne $total -or @($run.Results.UnitTestResult).Count -ne $total) {
        throw "Expected a nonempty, completely passed test run in $Path"
    }
    $definitions = @{}
    foreach ($definition in $run.TestDefinitions.UnitTest) {
        $method = $definition.TestMethod
        $binary = ($method.codeBase -split '[/\\]')[-1]
        if ($binary -ne $Assembly -or $method.adapterTypeName -ne 'executor://xunit/VsTestRunner2/netcoreapp') {
            throw "Unexpected test assembly or adapter in $Path"
        }
        $key = "$($definition.id)/$($definition.Execution.id)"
        $definitions.Add($key, $method)
    }
    $classes = [System.Collections.Generic.HashSet[string]]::new()
    $methods = [System.Collections.Generic.HashSet[string]]::new()
    $cases = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($result in $run.Results.UnitTestResult) {
        $key = "$($result.testId)/$($result.executionId)"
        $method = $definitions[$key]
        if ($result.outcome -ne 'Passed' -or $null -eq $method) { throw "Missing, skipped or failed test: $($result.testName)" }
        $definitions.Remove($key)
        [void]$classes.Add($method.className)
        $identity = "$($method.className).$($method.name)"
        [void]$methods.Add($identity)
        if ($result.testName -and $result.testName.StartsWith("$identity(", [StringComparison]::Ordinal)) {
            [void]$cases.Add($result.testName)
        }
    }
    if ($definitions.Count -ne 0) { throw "Discovered tests without results in $Path" }
    foreach ($name in $RequiredClasses) {
        if (-not $classes.Contains($name)) { throw "Required test class did not execute: $name" }
    }
    foreach ($name in $RequiredMethods) {
        if (-not $methods.Contains($name)) { throw "Required test method did not execute: $name" }
    }
    foreach ($name in $RequiredCases) {
        if (-not $cases.Contains($name)) { throw "Required test case did not execute: $name" }
    }
    return @{ assembly = $Assembly; passed = $total; requiredMethods = @($RequiredMethods); requiredClasses = @($RequiredClasses); requiredCases = @($RequiredCases) }
}
