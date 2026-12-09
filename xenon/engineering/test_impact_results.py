from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import xml.etree.ElementTree as ET

from check_impact_results import verify


class ImpactResultsTests(unittest.TestCase):
    reference = {"file": "xenon/tests/Xenon.Compiler.Tests/Syntax/BindingTests.cs",
                 "className": "Xenon.Compiler.Tests.Syntax.BindingTests", "method": "Binds"}

    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.results_dir = Path(directory.name)

    def report(self, cases, *, assembly="Xenon.Compiler.Tests.dll", class_name=None, method="Binds"):
        root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
        definitions = ET.SubElement(root, "TestDefinitions")
        results = ET.SubElement(root, "Results")
        for i, outcome in enumerate(cases):
            uid = str(i)
            definition = ET.SubElement(definitions, "UnitTest", id=uid)
            ET.SubElement(definition, "Execution", id=uid)
            ET.SubElement(definition, "TestMethod", codeBase="/build/" + assembly,
                          className=class_name or self.reference["className"], name=method,
                          adapterTypeName="executor://xunit/VsTestRunner2/netcoreapp")
            if outcome:
                ET.SubElement(results, "UnitTestResult", testId=uid, executionId=uid, outcome=outcome)
        ET.ElementTree(root).write(self.results_dir / "run.trx")

    def test_all_reported_theory_rows_pass(self):
        self.report(["Passed", "Passed"])
        self.assertEqual(verify([self.reference], self.results_dir), 1)

    def test_native_harness_tests_cannot_replace_either_fixture_profile(self):
        assembly = "Xenon.EndToEnd.Tests.dll"
        self.report(["Passed"], assembly=assembly, class_name="Xenon.EndToEnd.Tests.HarnessTests")
        with self.assertRaisesRegex(ValueError, "required profiles"):
            verify([], self.results_dir, [assembly])
        self.report(["Passed"], assembly=assembly, class_name="Xenon.EndToEnd.Tests.DebugRegressionTests", method="Fixture")
        (self.results_dir / "run.trx").rename(self.results_dir / "debug.trx")
        with self.assertRaisesRegex(ValueError, "ReleaseRegressionTests"):
            verify([], self.results_dir, [assembly])
        self.report(["Passed"], assembly=assembly, class_name="Xenon.EndToEnd.Tests.ReleaseRegressionTests", method="Fixture")
        self.assertEqual(verify([], self.results_dir, [assembly]), 0)

    def test_rejects_partial_execution(self):
        for outcome in ("NotExecuted", "Failed", None):
            with self.subTest(outcome=outcome):
                self.report(["Passed", outcome])
                with self.assertRaisesRegex(ValueError, "did not pass"):
                    verify([self.reference], self.results_dir)

    def test_rejects_another_class_or_assembly_with_the_same_method(self):
        for changes in ({"class_name": "Unrelated.BindingTests"}, {"assembly": "Another.dll"}):
            with self.subTest(changes=changes):
                self.report(["Passed"], **changes)
                with self.assertRaisesRegex(ValueError, "No passing execution"):
                    verify([self.reference], self.results_dir)

    def test_absent_report_fails_when_a_test_is_required(self):
        self.assertEqual(verify([], self.results_dir), 0)
        with self.assertRaisesRegex(ValueError, "No passing execution"):
            verify([self.reference], self.results_dir)

    def test_full_managed_job_requires_each_suite_even_without_impact_declarations(self):
        suites = ["Xenon.Compiler.Tests.dll", "Xenon.LanguageServer.Tests.dll"]
        self.report(["Passed"])
        with self.assertRaisesRegex(ValueError, "No passing execution for required test suites"):
            verify([], self.results_dir, suites)
        self.report(["Passed", "NotExecuted"])
        with self.assertRaisesRegex(ValueError, "did not pass"):
            verify([], self.results_dir, suites[:1])
        self.report(["Passed", "Passed"])
        self.assertEqual(verify([], self.results_dir, suites[:1]), 0)
