using System;
using System.Linq;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal sealed class BundleSuiteRunner : BundleValidation
    {
        private const string PendingKey = "LiteQuark.SessionValidation.Pending";
        private static ValidationReport Results;
        private static string _suite;
        private static bool _running;

        public static void Begin()
        {
            var suites = ValidationEnvironment.SelectedSuites();
            if (suites.Contains("lifecycle"))
                EditorSceneManager.OpenScene(EditorSceneFolder + "/host.unity");
            else
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            SessionState.SetBool(PendingKey, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void Resume()
        {
            void Start()
            {
                if (_running || !EditorApplication.isPlaying || !SessionState.GetBool(PendingKey, false)) return;
                _running = true;
                SessionState.SetBool(PendingKey, false);
                RunAll().Forget();
            }
            EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.EnteredPlayMode) Start(); };
            EditorApplication.delayCall += Start;
        }

        private static async UniTask RunAll()
        {
            var success = true;
            foreach (var suite in ValidationEnvironment.SelectedSuites())
            {
                _suite = suite;
                Results = new ValidationReport();
                LiteLauncher launcher = null;
                Application.logMessageReceived += CaptureOutsideCaseError;
                try
                {
                    launcher = new GameObject("SessionValidationLauncher").AddComponent<LiteLauncher>();
                    await ValidationWait.Until(() => LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Running, suite + " Runtime startup", 30);
                    if (suite == "addons") await AddonsValidationRunner.RunScenarios();
                    else if (suite == "lifecycle") await AssetLifecycleValidationRunner.RunScenarios();
                    else throw new ArgumentException("Unknown Bundle suite: " + suite);
                }
                catch (Exception ex) { Results.fatalError = ex.ToString(); }
                try
                {
                    await ValidationEnvironment.QuitRuntime();
                    if (launcher != null) UnityEngine.Object.Destroy(launcher.gameObject);
                    await UniTask.NextFrame();
                }
                catch (Exception ex)
                {
                    Results.fatalError += "\nSuite teardown: " + ex;
                    Results.Complete(suite);
                    EditorApplication.Exit(2);
                    return;
                }
                finally { Application.logMessageReceived -= CaptureOutsideCaseError; }
                success &= Results.Complete(suite);
            }
            EditorApplication.Exit(success ? 0 : 2);
        }

        private static void CaptureOutsideCaseError(string message, string stack, LogType type)
        {
            if (_case == null && ValidationCaseExecution.IsError(type))
                Results.unexpectedErrors.Add(message + "\n" + stack);
        }

        internal static async UniTask Run(string id, Func<UniTask> action, params string[] expected)
        {
            using (var execution = new ValidationCaseExecution(Results, id))
            {
                _case = execution.Result;
                try
                {
                    LiteRuntime.Setting.Asset.EnableRetain = true;
                    LiteRuntime.Setting.Asset.BundleRetainTime = 300;
                    await execution.RunAsync(action, Cleanup);
                    execution.RejectUnexpectedErrors(expected);
                    Debug.Log("SESSION_VALIDATION " + (_case.passed ? "PASS " : "FAIL ") + id);
                }
                finally { _case = null; }
            }
            Results.Save(_suite);
        }
    }
}
