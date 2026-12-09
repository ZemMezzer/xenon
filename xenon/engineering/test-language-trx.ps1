$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'check-language-trx.ps1')
$directory = [IO.Directory]::CreateTempSubdirectory("xenon-trx-")
try {
    $target = Join-Path $directory.FullName 'test.trx'
    $start = [DateTimeOffset]'2001-01-01T00:00:00Z'
    $control = @'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Times start="2001-01-01T00:00:01Z" finish="2001-01-01T00:00:02Z"/>
  <ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1"/></ResultSummary>
  <TestDefinitions><UnitTest id="t"><Execution id="r"/>
    <TestMethod codeBase="/bin/Example.dll" adapterTypeName="executor://xunit/VsTestRunner2/netcoreapp" className="Example.Cases" name="Required"/>
  </UnitTest></TestDefinitions>
  <Results><UnitTestResult testId="t" executionId="r" testName="Example.Cases.Required(scenario: member)" outcome="Passed"/></Results>
</TestRun>
'@
    function Verify([string]$xml) {
        Set-Content -LiteralPath $target -Value $xml
        Read-LanguageTestResult $target 'Example.dll' $start @('Example.Cases.Required') @() @('Example.Cases.Required(scenario: member)')
    }
    if ((Verify $control).passed -ne 1) { throw 'Invalid TRX regression control' }
    foreach ($mutation in @(
        $control.Replace('passed="1"', 'passed="0"'),
        $control.Replace('executed="1"', 'executed="0"'),
        $control.Replace('outcome="Passed"', 'outcome="NotExecuted"'),
        $control.Replace('name="Required"', 'name="Another"'),
        $control.Replace('scenario: member', 'scenario: another'),
        $control.Replace('2001-01-01T00:00:01Z', '2000-01-01T00:00:00Z'),
        $control.Replace('Example.dll', 'Unrelated.dll'),
        $control.Replace('testId="t"', 'testId="other"')
    )) {
        $rejected = $false
        try { $null = Verify $mutation } catch { $rejected = $true }
        if (!$rejected) { throw 'Incorrect suite, run or test result was accepted' }
    }
} finally {
    $directory.Delete($true)
}
