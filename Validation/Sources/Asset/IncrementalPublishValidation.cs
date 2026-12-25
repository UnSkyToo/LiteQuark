using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiteQuark.Editor
{
    internal sealed class IncrementalPublishValidation : EditorValidation
    {
        private const string Source = LiteConst.AssetRootPath;
        private const string Streaming = "Assets/StreamingAssets/" + LiteConst.Tag;

        private static string PlayerManifest(ProjectBuilder builder) =>
            AppGenerateProjectStep.CreateBuildPlayerOptions(builder, builder.GetAppOutputPath()).assetBundleManifestPath;

        private static void CheckPlayerRejected(ProjectBuilder builder)
        {
            static bool Rejected(Action action)
            {
                try { action(); }
                catch (InvalidOperationException ex)
                {
                    return ex.Message.Contains("BundleCache.manifest") && ex.Message.Contains("Rebuild resources");
                }
                return false;
            }

            var previous = Path.Combine(builder.GetAppOutputPath(), "previous-output.txt");
            Directory.CreateDirectory(builder.GetAppOutputPath());
            File.WriteAllText(previous, "previous App");
            try
            {
                Check(Rejected(() => new AppPrepareStep().Execute(builder)) && File.Exists(previous),
                    "App preparation rejects unusable manifests before cleaning the previous App.");
                Check(Rejected(() => PlayerManifest(builder)), "Player options reject unusable manifests and explain how to recover.");
            }
            finally { File.Delete(previous); }
        }

        internal static void WithIsolatedSource(Action<ProjectBuilder, ProjectBuildConfig> validate)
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
            MoveFolder(Source, savedSource);
            try
            {
                if (hadStreaming) MoveFolder(Streaming, savedStreaming);
                validate(new ProjectBuilder(), config);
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

        internal static void Validate()
        {
            WithIsolatedSource((builder, config) =>
            {
                var target = config.Target;
                // Win64 exercises the Player options without invoking the mobile Player build.
                var appOnly = new ProjectBuilder();
                var disabled = new ResBuildConfig { Enable = false, Options = BuildAssetBundleOptions.DryRunBuild };
                var noResources = new ProjectBuildConfig(target, "0.0.9002", disabled, config.AppConfig, null);
                noResources.CustomConfig.Data[nameof(IBuildCallback.PreProjectBuild)] = (Action)(() => disabled.Enable = true);
                Check(appOnly.Build(noResources).IsSuccess && PlayerManifest(appOnly) == null,
                    "Without scheduled resource steps, a late Enable change requires neither resource validation nor a Bundle manifest.");
                var projectCallbacks = new List<ProjectBuildReport?>();
                config.CustomConfig.Data[nameof(IncrementalPublishValidation)] = projectCallbacks;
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
                var nativeManifest = Path.Combine(builder.GetBundleCachePath(), "BundleCache.manifest");
                var pending = builder.GetBundleCachePath() + ".pending";
                Check(PlayerManifest(builder) == nativeManifest && File.Exists(nativeManifest) && !File.Exists(pending),
                    "Player build uses the native manifest from the matching Bundle cache.");
                CheckPlayerRejected(appOnly); // Only StreamingAssets contains the version file for this build.
                Check(projectCallbacks.Count == 2 && !projectCallbacks[0].HasValue && projectCallbacks[1]?.IsSuccess == true &&
                    !string.IsNullOrEmpty(projectCallbacks[1]?.EndTime), "A successful build sends Pre then Post with the completed report.");
                config.ResConfig.IncrementalBuild = true;
                Check(Build("A") == first, "Unchanged input retains the published hash.");
                var output = builder.GetResOutputPath();
                var manifestPath = Path.Combine(output, AppUtils.GetVersionFileName());
                var firstManifest = File.ReadAllBytes(manifestPath);
                var marker = Path.Combine(Streaming, "keep.txt");
                File.WriteAllText(marker, "previous copy");
                File.WriteAllText(Source + "/Items/entry.txt", "B");
                AssetDatabase.Refresh();
                foreach (var stage in new[] { nameof(IBuildCallback.PreProjectBuild), nameof(ResCollectInfoStep) })
                {
                    projectCallbacks.Clear();
                    var message = $"Validation {stage} failure";
                    config.CustomConfig.Data[stage] = (Action)(() => throw new InvalidOperationException(message));
                    var rejected = builder.Build(config);
                    config.CustomConfig.Data.Remove(stage);
                    Check(!rejected.IsSuccess && rejected.ErrorInfo.Contains(message) &&
                        builder.PackInfo == null && builder.Manifest == null && builder.Builds.Length == 0,
                        $"{stage} failure stops collection and reports the original error.");
                    Check(projectCallbacks.Count == 2 && !projectCallbacks[0].HasValue && projectCallbacks[1].Equals(rejected) &&
                        !string.IsNullOrEmpty(rejected.EndTime), $"PostProjectBuild receives the completed {stage} failure report once.");
                    Check(!File.Exists(pending) && File.Exists(nativeManifest) && File.ReadAllBytes(manifestPath).SequenceEqual(firstManifest) && File.Exists(Path.Combine(output, first)) &&
                        File.ReadAllBytes(Path.Combine(Streaming, AppUtils.GetVersionFileName())).SequenceEqual(firstManifest) && File.Exists(marker),
                        $"{stage} failure preserves the previous publication and StreamingAssets.");
                }
                config.ResConfig.Options |= BuildAssetBundleOptions.DryRunBuild;
                config.CustomConfig.Data[nameof(IBuildCallback.PreProjectBuild)] = (Action)(() => config.ResConfig.Enable = false);
                foreach (var incremental in new[] { false, true })
                {
                    config.ResConfig.IncrementalBuild = incremental;
                    var firstStep = incremental ? nameof(ResCollectInfoStep) : nameof(ResCleanFileStep);
                    var started = false;
                    config.CustomConfig.Data[firstStep] = (Action)(() => started = true);
                    var dry = builder.Build(config);
                    config.CustomConfig.Data.Remove(firstStep);
                    config.ResConfig.Enable = true;
                    Check(!dry.IsSuccess && dry.ErrorInfo.Contains("DryRunBuild") && !started,
                        $"DryRunBuild fails before {firstStep} even if the callback disables the scheduled resource build.");
                    Check(!File.Exists(pending) && File.Exists(nativeManifest) &&
                        File.Exists(Path.Combine(builder.GetBundleCachePath(), "items.ab")) &&
                        File.ReadAllBytes(manifestPath).SequenceEqual(firstManifest) &&
                        File.Exists(marker), $"DryRunBuild preserves the cache, publication and streaming copy (incremental={incremental}).");
                }
                config.CustomConfig.Data.Remove(nameof(IBuildCallback.PreProjectBuild));
                config.ResConfig.Options &= ~BuildAssetBundleOptions.DryRunBuild;

                config.CustomConfig.Data[nameof(ResCopyToStreamingAssetStep)] = (Action)(() => throw new InvalidOperationException("Validation copy failure"));
                var copyFailure = builder.Build(config);
                config.CustomConfig.Data.Remove(nameof(ResCopyToStreamingAssetStep));
                Check(!copyFailure.IsSuccess && copyFailure.ErrorInfo.Contains("Validation copy failure") &&
                    File.Exists(pending) && File.Exists(nativeManifest) && File.Exists(marker),
                    "A rejected copy leaves the new native manifest pending and preserves the previous copy.");
                CheckPlayerRejected(builder);
                var second = Build("B");
                Check(second != first && !File.Exists(pending) && PlayerManifest(builder) == nativeManifest,
                    "A successful incremental retry with unchanged input clears the pending marker.");

                var oldBundle = Path.Combine(output, second);
                new FileInfo(oldBundle).IsReadOnly = true;
                try
                {
                    Check(Build("A") == first, "Reverting content republishes the original hash even when an old bundle is read-only.");
                }
                finally
                {
                    foreach (var path in new[] { oldBundle, Path.Combine(output + ".previous", second) })
                    {
                        if (File.Exists(path)) new FileInfo(path).IsReadOnly = false;
                    }
                }
                File.WriteAllText(marker, "previous copy");
                config.AppConfig.Enable = true;
                projectCallbacks.Clear();
                PlayerSettings.bundleVersion = "0.0.9002";
                var unsupported = builder.Build(config);
                Check(!unsupported.IsSuccess && unsupported.ErrorInfo.Contains(target.ToString()) &&
                    PlayerSettings.bundleVersion == "0.0.9002" && File.Exists(marker),
                    "An unsupported App target preserves the project version and streaming copy.");
                var android = new ProjectBuildConfig(BuildTarget.Android, config.Version, config.ResConfig, config.AppConfig, config.CustomConfig);
                var mismatch = builder.Build(android);
                Check(!mismatch.IsSuccess && mismatch.ErrorInfo.Contains(target.ToString()) &&
                    mismatch.ErrorInfo.Contains("Build Settings") && mismatch.ErrorInfo.Contains("-buildTarget Android") &&
                    EditorUserBuildSettings.activeBuildTarget == target && PlayerSettings.bundleVersion == "0.0.9002" && File.Exists(marker),
                    "An Android App request from the desktop editor reports how to switch, preserving the active target, version and streaming copy.");
                Check(projectCallbacks.Count == 0 && File.Exists(nativeManifest), "Rejected App targets skip callbacks and keep the native manifest.");
                config.AppConfig.Enable = false;

                // Unity rejects a scene and a text asset assigned to the same bundle.
                Check(EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), Source + "/Items/invalid.unity", true),
                    "The invalid bundle contains a scene alongside the text asset.");
                var failed = builder.Build(config);
                Check(projectCallbacks.Count == 2 && !projectCallbacks[0].HasValue && projectCallbacks[1].Equals(failed),
                    "A failed build step sends Pre then Post with the same report returned to the caller.");
                Check(!failed.IsSuccess && failed.ErrorInfo.Contains("BuildAssetBundles returned no manifest") &&
                    File.Exists(pending) && File.Exists(Path.Combine(failed.OutputResPath, first)) && File.Exists(marker),
                    "A failed native build leaves the build pending, retains the previous publication and skips the streaming copy.");
                AssetDatabase.DeleteAsset(Source + "/Items/invalid.unity");
                var external = AssetDatabase.GenerateUniqueAssetPath("Assets/__PublishExternal");
                try { PublishDirectDependencies(builder, config, external); }
                finally { AssetDatabase.DeleteAsset(external); }
            });
        }

        private static void PublishDirectDependencies(ProjectBuilder builder, ProjectBuildConfig config, string external)
        {
            const string nested = Source + "/Graph/Props&Prefabs/Nested.prefab";
            const string model = Source + "/Graph/Models/Cube.prefab";
            var surface = external + "/Materials/Surface.mat";
            var image = external + "/Textures/Tile.asset";
            foreach (var path in new[] { nested, model, surface, image }) Directory.CreateDirectory(Path.GetDirectoryName(path));
            AssetDatabase.Refresh();
            var texture = new Texture2D(2, 2);
            AssetDatabase.CreateAsset(texture, image);
            var material = new Material(Shader.Find("Unlit/Texture")) { mainTexture = texture };
            AssetDatabase.CreateAsset(material, surface);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var parent = new GameObject("Nested");
            try
            {
                cube.GetComponent<Renderer>().sharedMaterial = material;
                PrefabUtility.InstantiatePrefab(PrefabUtility.SaveAsPrefabAsset(cube, model), parent.transform);
                Check(PrefabUtility.SaveAsPrefabAsset(parent, nested) != null, "Save a prefab containing another prefab instance.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(parent);
                UnityEngine.Object.DestroyImmediate(cube);
            }

            // ManifestTests covers the full naming matrix. Exercise both native path forms here.
            foreach (var (flat, hash) in new[] { (false, false), (true, true) })
            {
                var res = config.ResConfig;
                res.IncrementalBuild = false;
                res.Options |= BuildAssetBundleOptions.DryRunBuild;
                res.FlatMode = !flat;
                res.HashMode = !hash;
                var callbacks = config.CustomConfig.Data;
                callbacks[nameof(BuilderConfigureStep)] = (Action)(() => res.Options &= ~BuildAssetBundleOptions.DryRunBuild);
                callbacks[nameof(ResCleanFileStep)] = (Action)(() => res.Options |= BuildAssetBundleOptions.DryRunBuild);
                callbacks[nameof(ResCollectInfoStep)] = (Action)(() => { res.FlatMode = flat; res.HashMode = hash; });
                callbacks[nameof(ResGeneratePackInfoStep)] = (Action)(() => { res.FlatMode = !flat; res.HashMode = !hash; });
                var mode = $"FlatMode={flat}, HashMode={hash}";
                var report = builder.Build(config);
                Check(report.IsSuccess, $"Publish the nested prefab dependency graph ({mode}): {report.ErrorInfo}");
                var pack = VersionPackInfo.FromBinaryData(File.ReadAllBytes(Path.Combine(report.OutputResPath, AppUtils.GetVersionFileName())));
                pack.Initialize();
                var root = pack.GetBundleInfoFromAssetPath(nested);
                var middle = pack.GetBundleInfoFromAssetPath(surface);
                var leaf = pack.GetBundleInfoFromAssetPath(image);
                var buildPath = pack.GetBundleFileBuildPath(root);
                Check(pack.FlatMode == flat && pack.HashMode == hash &&
                    (hash ? root.Hash == builder.Manifest.GetAssetBundleHash(buildPath).ToString() : string.IsNullOrEmpty(root.Hash)),
                    "Published naming and hashes follow the collection step despite later callback changes, " + mode);
                Check(builder.Manifest.GetDirectDependencies(buildPath).SequenceEqual(new[] { pack.GetBundleFileBuildPath(middle) }) &&
                    builder.Manifest.GetAllDependencies(buildPath).Contains(pack.GetBundleFileBuildPath(leaf)),
                    "The built prefab references the material directly and the texture indirectly, " + mode);
                Check(root.DependencyList.SequenceEqual(new[] { middle.BundlePath }) && middle.DependencyList.SequenceEqual(new[] { leaf.BundlePath }) &&
                    leaf.DependencyList.Length == 0 && File.Exists(Path.Combine(report.OutputResPath, pack.GetBundleFileLoadPath(root))),
                    "The published pack uses native direct dependencies and logical paths, " + mode);
            }
        }

        internal static void ValidateCycles()
        {
            WithIsolatedSource((builder, config) =>
            {
                const string folder = Source + "/Cycle";
                const string first = folder + "/A.anim";
                const string second = folder + "/B.anim";
                const string moved = folder + "/Child/B.anim";
                Directory.CreateDirectory(folder + "/Child");
                AssetDatabase.Refresh();
                var a = new AnimationClip();
                var b = new AnimationClip();
                AssetDatabase.CreateAsset(a, first);
                AssetDatabase.CreateAsset(b, second);
                AnimationUtility.SetAnimationEvents(a, new[] { new AnimationEvent { functionName = "Play", objectReferenceParameter = b } });
                AnimationUtility.SetAnimationEvents(b, new[] { new AnimationEvent { functionName = "Play", objectReferenceParameter = a } });
                AssetDatabase.SaveAssets();

                config.ResConfig.CopyToStreamingAssets = false;
                var initial = builder.Build(config);
                Check(initial.IsSuccess, "Mutually referencing assets can be published in the same Bundle: " + initial.ErrorInfo);
                var manifestPath = Path.Combine(initial.OutputResPath, AppUtils.GetVersionFileName());
                var original = File.ReadAllBytes(manifestPath);
                Check(VersionPackInfo.FromBinaryData(original).BundleList.Single().DependencyList.Length == 0,
                    "Intra-bundle references generate no self dependency.");

                Check(AssetDatabase.MoveAsset(second, moved) == string.Empty, "Split the cycle across two Bundles.");
                config.ResConfig.IncrementalBuild = true;
                var nativeManifest = PlayerManifest(builder);
                // A Windows reader can prevent deletion of the new root manifest during publication.
                FileStream reader = null;
                config.CustomConfig.Data[nameof(ResGeneratePackInfoStep)] = (Action)(() =>
                    reader = File.Open(nativeManifest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                try
                {
                    var rejected = builder.Build(config);
                    var cacheBundle = Path.Combine(builder.GetBundleCachePath(), "cycle.ab");
                    Check(!rejected.IsSuccess && reader != null && rejected.ErrorInfo.Contains("发现循环依赖") &&
                        File.ReadAllBytes(manifestPath).SequenceEqual(original) && File.Exists(nativeManifest) &&
                        File.Exists(cacheBundle) && File.Exists(cacheBundle + ".manifest"),
                        "A rejected cycle keeps the previous release and the new cache, including the open native manifest.");
                }
                finally
                {
                    reader?.Dispose();
                    config.CustomConfig.Data.Remove(nameof(ResGeneratePackInfoStep));
                }
                CheckPlayerRejected(builder);

                AnimationUtility.SetAnimationEvents(a, Array.Empty<AnimationEvent>());
                AssetDatabase.SaveAssets();
                var fixedReport = builder.Build(config);
                Check(fixedReport.IsSuccess && PlayerManifest(builder) == nativeManifest,
                    "Publication and Player manifest selection recover after removing the cycle. " + fixedReport.ErrorInfo);
                var pack = VersionPackInfo.FromBinaryData(File.ReadAllBytes(manifestPath));
                pack.Initialize();
                var firstBundle = pack.GetBundleInfoFromAssetPath(first);
                Check(firstBundle.DependencyList.Length == 0 && pack.GetBundleInfoFromAssetPath(moved).DependencyList.SequenceEqual(new[] { firstBundle.BundlePath }),
                    "The published pack retains only the remaining native dependency.");
            });
        }

        private static void MoveFolder(string from, string to)
        {
            var error = AssetDatabase.MoveAsset(from, to);
            if (!string.IsNullOrEmpty(error)) throw new IOException(error);
        }
    }
}
