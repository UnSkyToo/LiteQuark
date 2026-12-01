using System;
using System.IO;
using System.Linq;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal static class ValidationEnvironment
    {
        internal static string Root => Directory.GetParent(Application.dataPath).Parent.FullName;

        internal static BuildTarget BundleTarget => Application.platform == RuntimePlatform.OSXEditor
            ? BuildTarget.StandaloneOSX : BuildTarget.StandaloneWindows64;

        internal static async UniTask QuitRuntime()
        {
            var runtime = LiteRuntime.Instance;
            runtime.OnApplicationQuit();
            await UniTask.WaitUntil(() => runtime.State == LiteRuntime.RuntimeState.Idle)
                .Timeout(TimeSpan.FromSeconds(10));
        }

        public static void Prepare()
        {
            // PlayerPrefs and persistentDataPath must not resolve to the normal project's application.
            PlayerSettings.companyName = "LiteQuark Validation";
            PlayerSettings.productName = "Isolated Validation";
            AssetDatabase.SaveAssets();
            BundleFixtures.PrepareFixtures();
        }

        internal static string[] SelectedSuites()
        {
            var args = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(args, "-validationSuites");
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing -validationSuites");
            return args[index + 1].Split(',');
        }

        internal static string Reports(string suite)
        {
            var path = Path.Combine(Root, "Reports", suite);
            Directory.CreateDirectory(path);
            return path;
        }

        internal static Suite[] ReadSuites() =>
            JsonUtility.FromJson<ScenarioCatalog>(File.ReadAllText(Path.Combine(Root, "Scenarios.json"))).suites;

        internal static string[] ExpectedScenarios(string suite) => ReadSuites().Single(entry => entry.name == suite).scenarios;

        [Serializable]
        private sealed class ScenarioCatalog
        {
            public Suite[] suites = Array.Empty<Suite>();
        }

        [Serializable]
        internal sealed class Suite
        {
            public string name = string.Empty;
            public string runner = string.Empty;
            public string[] scenarios = Array.Empty<string>();
        }
    }
}
