"""Match the reviewed xUnit identities to test results from this managed build."""

import json
import os
from pathlib import Path, PurePosixPath
import sys
import xml.etree.ElementTree as ET


def verify(references, results_dir, required_assemblies=()):
    if not isinstance(references, list):
        raise ValueError("Expected the impact check's test reference array")
    expected = set()
    for ref in references:
        parts = PurePosixPath(ref["file"]).parts
        if (parts[:2] != ("xenon", "tests") or len(parts) < 4
                or parts[2] not in ("Xenon.Compiler.Tests", "Xenon.LanguageServer.Tests")
                or not ref["className"] or not ref["method"]):
            raise ValueError(f"Invalid impact test identity: {ref}")
        expected.add((parts[2] + ".dll", ref["className"], ref["method"]))
    passed = set()
    required_assemblies = set(required_assemblies)
    native_profiles = {
        ("Xenon.EndToEnd.Tests.dll", f"Xenon.EndToEnd.Tests.{profile}RegressionTests", "Fixture")
        for profile in ("Debug", "Release")
    } if "Xenon.EndToEnd.Tests.dll" in required_assemblies else set()
    executed_assemblies = set()
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    for report in results_dir.glob("*.trx"):
        root = ET.parse(report).getroot()
        results = {}
        for result in root.findall("t:Results/t:UnitTestResult", ns):
            key = (result.get("testId"), result.get("executionId"))
            results.setdefault(key, []).append(result.get("outcome"))
        for definition in root.findall("t:TestDefinitions/t:UnitTest", ns):
            method = definition.find("t:TestMethod", ns)
            if method is None or method.get("adapterTypeName") != "executor://xunit/VsTestRunner2/netcoreapp":
                continue
            assembly = method.get("codeBase", "").replace("\\", "/").rsplit("/", 1)[-1]
            identity = (assembly, method.get("className"), method.get("name"))
            if identity not in expected and assembly not in required_assemblies:
                continue
            execution = definition.find("t:Execution", ns)
            key = (definition.get("id"), execution.get("id") if execution is not None else None)
            if results.get(key) != ["Passed"]:
                raise ValueError(f"Declared test case did not pass: {identity} {results.get(key)}")
            executed_assemblies.add(assembly)
            if identity in expected or identity in native_profiles:
                passed.add(identity)
    if missing := required_assemblies - executed_assemblies:
        raise ValueError(f"No passing execution for required test suites: {sorted(missing)}")
    if missing := expected - passed:
        raise ValueError(f"No passing execution for declared tests: {sorted(missing)}")
    if missing := native_profiles - passed:
        raise ValueError(f"No passing native fixture execution for required profiles: {sorted(missing)}")
    return len(expected)


if __name__ == "__main__":
    count = verify(json.loads(os.environ["IMPACT_TEST_REFS"]), Path(sys.argv[1]), sys.argv[2:])
    print(f"Confirmed execution of {count} declared test methods.")
