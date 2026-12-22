using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal static partial class BundleFixtures
    {
        internal const string Fixture = "Assets/__session_validation";
        internal const string TextPath = "assets/__session_validation/payload.txt";
        internal const string SecondTextPath = "assets/__session_validation/second.txt";
        internal const string BinaryConfigPath = "assets/__session_validation/config.bytes";
        internal const string PrefabPath = "assets/__session_validation/a.prefab";
        internal const string MaterialPath = "assets/__session_validation/shared.mat";
        internal const string AudioPath = "assets/__session_validation/tone.wav";
        internal const string EffectPath = "assets/__session_validation/effect.prefab";
        internal const string ScenePath = "assets/__session_validation/validation_scene.unity";
        internal const string EditorSceneFolder = "Assets/StandaloneAssets/_session_validation";
        internal const string EditorScenePath = EditorSceneFolder + "/editor_validation_scene.unity";
        internal static string BundleFolder => Path.Combine(ValidationEnvironment.Root, "Bundles", "common");

        internal static void PrepareFixtures()
        {
            var selected = ValidationEnvironment.SelectedSuites();
            var suites = selected.Where(name => name == "tasks" || name == "lifecycle" || name == "addons").ToArray();
            if (suites.Length == 0) return;
            var scenes = suites.Contains("lifecycle");
            if (AssetDatabase.IsValidFolder(Fixture))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Fixture);
            }
            Directory.CreateDirectory(Fixture);
            Directory.CreateDirectory(BundleFolder);
            File.WriteAllText(Fixture + "/payload.txt", "LiteQuark session validation");
            File.WriteAllText(Fixture + "/second.txt", "Second asset in the shared text bundle");
            AssetDatabase.Refresh();
            var shader = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            if (shader == null) throw new Exception("No fixture shader available.");
            var material = new Material(shader) { color = Color.cyan };
            AssetDatabase.CreateAsset(material, Fixture + "/shared.mat");
            foreach (var name in new[] { "a", "c" })
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = "validation_" + name;
                go.GetComponent<Renderer>().sharedMaterial = material;
                if (name == "a" && suites.Contains("addons"))
                {
                    var button = new GameObject("Accept", typeof(RectTransform), typeof(UnityEngine.UI.Button));
                    button.transform.SetParent(go.transform, false);
                }
                PrefabUtility.SaveAsPrefabAsset(go, Fixture + "/" + name + ".prefab");
                UnityEngine.Object.DestroyImmediate(go);
            }
            var builds = new List<AssetBundleBuild>
            {
                Build("text.ab", "payload.txt", "second.txt"), Build("b.ab", "shared.mat"),
                Build("a.ab", "a.prefab"), Build("c.ab", "c.prefab")
            };
            if (scenes)
            {
                Directory.CreateDirectory(EditorSceneFolder);
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = "SessionValidationSceneMarker";
                marker.GetComponent<Renderer>().sharedMaterial = material;
                EditorSceneManager.SaveScene(scene, Fixture + "/validation_scene.unity");
                EditorSceneManager.SaveScene(scene, EditorScenePath, true);
                var host = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(host, EditorSceneFolder + "/host.unity");
                builds.Add(Build("scene.ab", "validation_scene.unity"));
            }
            if (suites.Contains("addons")) builds.AddRange(BuildMedia());
            AssetDatabase.SaveAssets();
            var manifest = BuildPipeline.BuildAssetBundles(BundleFolder, builds.ToArray(),
                BuildAssetBundleOptions.UncompressedAssetBundle, ValidationEnvironment.BundleTarget);
            if (manifest == null) throw new Exception("Fixture bundle build failed.");
            if (!manifest.GetAllDependencies("a.ab").Contains("b.ab") ||
                !manifest.GetAllDependencies("c.ab").Contains("b.ab") ||
                (scenes && !manifest.GetAllDependencies("scene.ab").Contains("b.ab")))
                throw new Exception("Fixtures did not produce the required real shared dependency.");
            var dependencies = string.Join("\n", manifest.GetAllAssetBundles().Select(b => b + " -> " + string.Join(",", manifest.GetAllDependencies(b))));
            foreach (var suite in suites)
            {
                var report = Directory.CreateDirectory(ValidationEnvironment.Reports(suite));
                File.WriteAllText(Path.Combine(report.FullName, "fixture-dependencies.txt"), dependencies);
            }
            Debug.Log("Built shared fixture bundles for " + string.Join(", ", suites));
        }

        private static AssetBundleBuild Build(string bundle, params string[] assets) =>
            new() { assetBundleName = bundle, assetNames = assets.Select(asset => Fixture + "/" + asset).ToArray() };
    }
}
