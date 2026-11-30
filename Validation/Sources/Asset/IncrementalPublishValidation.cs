using System.IO;
using System.Linq;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace LiteQuark.Editor
{
    internal sealed class IncrementalPublishValidation : EditorValidation
    {
        private const string Source = LiteConst.AssetRootPath;
        private const string Streaming = "Assets/StreamingAssets/" + LiteConst.Tag;

        internal static void Validate()
        {
            var savedSource = AssetDatabase.GenerateUniqueAssetPath("Assets/__PublishSource");
            var savedStreaming = AssetDatabase.GenerateUniqueAssetPath("Assets/__PublishStreaming");
            var hadStreaming = AssetDatabase.IsValidFolder(Streaming);
            var version = PlayerSettings.bundleVersion;
            var showLogo = PlayerSettings.SplashScreen.showUnityLogo;
            var target = ValidationEnvironment.BundleTarget;
            var config = new ProjectBuildConfig(target, "0.0.9001", new ResBuildConfig(), new AppBuildConfig
            {
                Enable = false,
                Backend = PlayerSettings.GetScriptingBackend(LiteEditorUtils.GetNamedBuildTarget(target)),
                IsDevelopmentBuild = EditorUserBuildSettings.development,
                Identifier = PlayerSettings.applicationIdentifier,
                ProductName = PlayerSettings.productName
            }, null);
            var builder = new ProjectBuilder();

            MoveFolder(Source, savedSource);
            try
            {
                if (hadStreaming) MoveFolder(Streaming, savedStreaming);
                Directory.CreateDirectory(Source + "/Items");
                string Build(string content)
                {
                    File.WriteAllText(Source + "/Items/entry.txt", content);
                    AssetDatabase.Refresh();
                    var report = builder.Build(config);
                    Check(report.IsSuccess, "Resource build succeeds: " + report.ErrorInfo);
                    var manifestName = AppUtils.GetVersionFileName();
                    var manifest = File.ReadAllBytes(Path.Combine(report.OutputResPath, manifestName));
                    var pack = VersionPackInfo.FromBinaryData(manifest);
                    var bundle = pack.BundleList.Single();
                    var name = pack.GetBundleFileLoadPath(bundle);
                    var bytes = File.ReadAllBytes(Path.Combine(report.OutputResPath, name));
                    Check(bytes.Length > 0 && bundle.Size == bytes.Length, "Published size matches the bundle on disk.");
                    Check(Directory.GetFiles(report.OutputResPath, "*", SearchOption.AllDirectories).Length == 2 &&
                        Directory.GetFiles(Streaming, "*.ab", SearchOption.AllDirectories).Length == 1 &&
                        File.ReadAllBytes(Path.Combine(Streaming, name)).SequenceEqual(bytes) &&
                        File.ReadAllBytes(Path.Combine(Streaming, manifestName)).SequenceEqual(manifest),
                        "Only the current bundle and its manifest are published and copied.");
                    return name;
                }

                var first = Build("A");
                config.ResConfig.IncrementalBuild = true;
                Check(Build("A") == first, "Unchanged input retains the published hash.");
                var output = builder.GetResOutputPath();
                var manifestPath = Path.Combine(output, AppUtils.GetVersionFileName());
                var firstManifest = File.ReadAllBytes(manifestPath);
                var marker = Path.Combine(Streaming, "keep.txt");
                File.WriteAllText(marker, "previous copy");
                File.WriteAllText(Source + "/Items/entry.txt", "B");
                AssetDatabase.Refresh();
                config.ResConfig.Options |= BuildAssetBundleOptions.DryRunBuild;
                foreach (var incremental in new[] { false, true })
                {
                    config.ResConfig.IncrementalBuild = incremental;
                    var dry = builder.Build(config);
                    Check(!dry.IsSuccess && dry.ErrorInfo.Contains("DryRunBuild") &&
                        File.Exists(Path.Combine(builder.GetBundleCachePath(), "items.ab")) &&
                        File.ReadAllBytes(manifestPath).SequenceEqual(firstManifest) &&
                        File.Exists(marker), $"DryRunBuild preserves the cache, publication and streaming copy (incremental={incremental}).");
                }
                config.ResConfig.Options &= ~BuildAssetBundleOptions.DryRunBuild;

                var oldBundle = Path.Combine(output, first);
                new FileInfo(oldBundle).IsReadOnly = true;
                try
                {
                    Check(Build("B") != first, "Changed input is published and copied even when an old bundle is read-only.");
                }
                finally
                {
                    foreach (var path in new[] { oldBundle, Path.Combine(output + ".previous", first) })
                    {
                        if (File.Exists(path)) new FileInfo(path).IsReadOnly = false;
                    }
                }
                Check(Build("A") == first, "Reverting content republishes the original hash.");

                // Unity rejects a scene and a text asset assigned to the same bundle.
                Check(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), Source + "/Items/invalid.unity", true),
                    "The invalid bundle contains a scene alongside the text asset.");
                File.WriteAllText(marker, "previous copy");
                var failed = builder.Build(config);
                Check(!failed.IsSuccess && failed.ErrorInfo.Contains("BuildAssetBundles returned no manifest") &&
                    File.Exists(Path.Combine(failed.OutputResPath, first)) && File.Exists(marker),
                    "A failed native build retains the previous publication and skips the streaming copy.");
            }
            finally
            {
                PlayerSettings.bundleVersion = version;
                PlayerSettings.SplashScreen.showUnityLogo = showLogo;
                AssetDatabase.DeleteAsset(Source);
                MoveFolder(savedSource, Source);
                if (!hadStreaming || AssetDatabase.IsValidFolder(savedStreaming)) AssetDatabase.DeleteAsset(Streaming);
                if (AssetDatabase.IsValidFolder(savedStreaming)) MoveFolder(savedStreaming, Streaming);
            }
        }

        private static void MoveFolder(string from, string to)
        {
            var error = AssetDatabase.MoveAsset(from, to);
            if (!string.IsNullOrEmpty(error)) throw new IOException(error);
        }
    }
}
