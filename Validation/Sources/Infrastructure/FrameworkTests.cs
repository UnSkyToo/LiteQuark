using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal static class EditModeTests
    {
        public static void Begin() => FrameworkTests.Execute(TestMode.EditMode);
    }

    internal static class PlayModeTests
    {
        public static void Begin() => FrameworkTests.Execute(TestMode.PlayMode);
    }

    internal sealed class FrameworkTests : ICallbacks
    {
        private const string Pending = "LiteQuark.Validation.TestSuites";

        internal static void Execute(TestMode mode)
        {
            var suites = ValidationEnvironment.SelectedSuites();
            var runner = mode == TestMode.EditMode ? nameof(EditModeTests) : nameof(PlayModeTests);
            var catalog = ValidationEnvironment.ReadSuites().Where(entry => entry.runner == runner).ToArray();
            var assembly = "LiteQuark.Validation." + mode;
            var api = ScriptableObject.CreateInstance<TestRunnerApi>();
            void StartTests()
            {
                SessionState.SetString("LiteQuark.Validation.FrameworkRun", Guid.NewGuid().ToString("N"));
                SessionState.SetString(Pending, string.Join(",", suites));
                api.Execute(new ExecutionSettings(new Filter
                {
                    testMode = mode, categoryNames = suites, assemblyNames = new[] { assembly }
                }));
            }

            if (!suites.ToHashSet().SetEquals(catalog.Select(entry => entry.name)))
            {
                StartTests();
                return;
            }

            api.RetrieveTestList(mode, root =>
            {
                try
                {
                    var tests = root.Children.SingleOrDefault(test => test.IsTestAssembly && test.Name == assembly + ".dll");
                    if (tests == null) throw new InvalidOperationException("No tests discovered in " + assembly);
                    ValidateDiscovery(tests, catalog);
                    StartTests();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    foreach (var suite in suites)
                        new ValidationReport { fatalError = ex.Message }.Complete(suite);
                    EditorApplication.Exit(2);
                }
            });
        }

        private static void ValidateDiscovery(ITestAdaptor assembly, ValidationEnvironment.Suite[] catalog)
        {
            var remaining = catalog.ToDictionary(entry => entry.name, entry => entry.scenarios.ToHashSet());
            foreach (var test in TestCases(assembly))
            {
                var owners = test.Categories.Where(remaining.ContainsKey).ToArray();
                if (owners.Length != 1)
                    throw new InvalidOperationException("Missing or ambiguous suite for discovered test: " + test.FullName);
                if (!remaining[owners[0]].Remove(test.Description))
                    throw new InvalidOperationException($"Unexpected or duplicate scenario in {owners[0]}: {test.Description} ({test.FullName})");
            }
            var missing = remaining.Values.SelectMany(ids => ids).ToArray();
            if (missing.Length > 0) throw new InvalidOperationException("Undiscovered scenarios: " + string.Join(", ", missing));
        }

        private static IEnumerable<ITestAdaptor> TestCases(ITestAdaptor test)
        {
            if (!test.IsSuite) yield return test;
            else foreach (var child in test.Children)
                foreach (var leaf in TestCases(child)) yield return leaf;
        }

        // Play Mode may reload assemblies before Unity delivers the final result tree.
        [InitializeOnLoadMethod]
        private static void Register() => ScriptableObject.CreateInstance<TestRunnerApi>().RegisterCallbacks(new FrameworkTests());

        public void RunStarted(ITestAdaptor testsToRun) { }
        public void TestStarted(ITestAdaptor test) { }
        public void TestFinished(ITestResultAdaptor result) { }

        public void RunFinished(ITestResultAdaptor result)
        {
            var pending = SessionState.GetString(Pending, "");
            if (pending.Length == 0) return;
            SessionState.EraseString(Pending);
            var success = false;
            try { success = SaveResults(result, pending.Split(',')); }
            catch (Exception ex) { Debug.LogException(ex); }
            EditorApplication.delayCall += () => EditorApplication.Exit(success ? 0 : 2);
        }

        private static bool SaveResults(ITestResultAdaptor result, string[] suites)
        {
            var run = SessionState.GetString("LiteQuark.Validation.FrameworkRun", "");
            SessionState.EraseString("LiteQuark.Validation.FrameworkRun");
            var reports = suites.ToDictionary(suite => suite, _ => new ValidationReport());
            foreach (var node in ResultNodes(result))
            {
                if (node.Test.IsSuite)
                {
                    RecordSuiteFailure(node, reports);
                    continue;
                }
                var matches = suites.Where(name => node.Test.Categories.Contains(name)).ToArray();
                if (matches.Length != 1)
                {
                    foreach (var report in reports.Values) report.fatalError = "Missing or ambiguous suite for test: " + node.FullName;
                    continue;
                }
                var item = new ValidationCase
                {
                    id = node.Test.Description ?? node.FullName,
                    passed = node.TestStatus == TestStatus.Passed,
                    seconds = (float)node.Duration, checks = node.AssertCount
                };
                var key = run + node.FullName;
                var json = SessionState.GetString(key, "");
                SessionState.EraseString(key);
                if (json.Length > 0)
                {
                    item.evidence.AddRange(JsonUtility.FromJson<FrameworkEvidence>(json).checks);
                    item.checks = item.evidence.Count;
                }
                if (item.passed && item.checks == 0) item.Fail("Missing assertion evidence for " + node.FullName);
                if (!string.IsNullOrWhiteSpace(node.Output)) item.evidence.Add(node.Output);
                if (node.TestStatus != TestStatus.Passed) item.Fail(node.ResultState + ": " + node.Message + "\n" + node.StackTrace);
                reports[matches[0]].cases.Add(item);
            }
            var success = true;
            foreach (var suite in suites)
                success &= reports[suite].Complete(suite);
            return success;
        }

        private static void RecordSuiteFailure(ITestResultAdaptor node, Dictionary<string, ValidationReport> reports)
        {
            // UTF 1.1 exposes NUnit's FailureSite as a suffix on ResultState.
            if (node.TestStatus != TestStatus.Failed || node.ResultState.EndsWith("(Child)", StringComparison.Ordinal) ||
                node.ResultState.EndsWith("(Parent)", StringComparison.Ordinal)) return;

            var owners = ResultNodes(node).SelectMany(child => child.Test.Categories).Where(reports.ContainsKey).Distinct().ToArray();
            var error = $"{node.FullName} {node.ResultState}: {node.Message}\n{node.StackTrace}";
            foreach (var suite in owners.Length == 0 ? reports.Keys.ToArray() : owners)
            {
                var report = reports[suite];
                report.fatalError = string.IsNullOrEmpty(report.fatalError) ? error : report.fatalError + "\n" + error;
            }
        }

        private static IEnumerable<ITestResultAdaptor> ResultNodes(ITestResultAdaptor result)
        {
            yield return result;
            if (result.HasChildren)
                foreach (var child in result.Children)
                    foreach (var node in ResultNodes(child)) yield return node;
        }
    }
}
