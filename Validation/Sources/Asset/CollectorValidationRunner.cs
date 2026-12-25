using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using LiteQuark.Editor.BundleViewer;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal sealed class CollectorValidationRunner : EditorValidation
    {
        private const string Root = "Assets/StandaloneAssets/__CollectorReview20261022";
        private const string Outside = "Assets/__CollectorOutside20261022/Shared";

        public static void Begin()
        {
            try
            {
                Run("collector/incremental-publish", IncrementalPublishValidation.Validate,
                    "Cannot mark assets and scenes in one AssetBundle", "BuildAssetBundles returned no manifest",
                    "DryRunBuild cannot publish bundle files", "App builds support Android and iOS", "App build requested Android",
                    "Validation PreProjectBuild failure", "Validation ResCollectInfoStep failure", "Validation copy failure");
                Run("collector/bundle-graph", BundleGraph);
                Run("collector/cycles", IncrementalPublishValidation.ValidateCycles, "发现循环依赖:");
                Run("collector/flat-collision", FlatBuildCollision, "Bundle build path collision");
                Run("collector/settings", ReadOnlySettings);
                Run("collector/viewer", BundleViewerPaths);
                Run("collector/upm-build", UpmBuild.Validate);
                new RegistrationSessions().Begin();
            }
            catch (Exception ex)
            {
                Results.fatalError = ex.ToString();
                Finish();
            }
        }

        private static void Finish()
        {
            Results.Finish("collector");
        }

        private sealed class RegistrationSessions
        {
            private readonly bool _optionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            private readonly EnterPlayModeOptions _options = EditorSettings.enterPlayModeOptions;
            private readonly SceneSetup[] _scenes = EditorSceneManager.GetSceneManagerSetup();
            private readonly Func<(VersionPackInfo PackInfo, IReadOnlyDictionary<string, string> AssetSourcePaths)> _source = SimulatePackSource.Collect;
            private readonly List<(VersionPackInfo PackInfo, IReadOnlyDictionary<string, string> AssetSourcePaths)> _snapshots = new();
            private double _deadline;
            private double _started;
            private bool _finished;

            internal void Begin()
            {
                Active = new ValidationCase { id = "collector/play-snapshot" };
                Results.cases.Add(Active);
                _started = EditorApplication.timeSinceStartup;
                EditorApplication.playModeStateChanged += OnPlayMode;
                EditorApplication.update += Tick;
                try
                {
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    EditorSettings.enterPlayModeOptionsEnabled = true;
                    EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;
                    Enter();
                }
                catch (Exception ex) { Fail(ex); }
            }

            private void Enter()
            {
                _deadline = EditorApplication.timeSinceStartup + 60;
                SimulatePackSource.Collect = null;
                EditorApplication.EnterPlaymode();
            }

            private void OnPlayMode(PlayModeStateChange state)
            {
                try
                {
                    if (state == PlayModeStateChange.EnteredPlayMode)
                    {
                        Check(SimulatePackSource.Collect != null, "Entering Play Mode restores editor registration without Domain Reload.");
                        var task = new LoadSimulateVersionPackTask();
                        try
                        {
                            var waiting = task.WaitForCompletionAsync().GetAwaiter();
                            var published = false;
                            waiting.OnCompleted(() =>
                            {
                                waiting.GetResult();
                                published = task.Result is VersionPackInfo manifest && manifest.IsValid && task.AssetSourcePaths != null;
                            });
                            task.Execute();
                            Check(published, "Version await continuation sees the manifest and its source paths.");
                            Check(task.State == TaskState.Succeeded && task.Result is VersionPackInfo pack && pack.IsValid && task.AssetSourcePaths != null,
                                "The real registered collector produces a usable version task result in Play Mode.");
                            _snapshots.Add(((VersionPackInfo)task.Result, task.AssetSourcePaths));
                        }
                        finally { task.Dispose(); }
                        EditorApplication.ExitPlaymode();
                    }
                    else if (state == PlayModeStateChange.EnteredEditMode)
                    {
                        if (Active.failure != null) { End(); return; }
                        if (_snapshots.Count < 2) { Enter(); return; }
                        var first = _snapshots[0];
                        var asset = first.AssetSourcePaths.First();
                        Check(first.PackInfo.TryGetBundleInfoByAssetKey(asset.Key, out _) && AssetDatabase.LoadMainAssetAtPath(asset.Value) != null,
                            "The first snapshot is still usable following the next collection.");
                        Check(!ReferenceEquals(_snapshots[0].PackInfo, _snapshots[1].PackInfo) &&
                            !ReferenceEquals(_snapshots[0].AssetSourcePaths, _snapshots[1].AssetSourcePaths),
                            "Repeated Play Mode creates independent manifest and path snapshots.");
                        Active.passed = true;
                        End();
                    }
                }
                catch (Exception ex) { Fail(ex); }
            }

            private void Tick()
            {
                if (EditorApplication.timeSinceStartup > _deadline)
                {
                    Active.failure = "Play Mode registration validation timed out.";
                    End();
                }
            }

            private void Fail(Exception ex)
            {
                Active.failure = ex.ToString();
                if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
                else End();
            }

            private void End()
            {
                if (_finished) return;
                _finished = true;
                EditorApplication.playModeStateChanged -= OnPlayMode;
                EditorApplication.update -= Tick;
                try
                {
                    EditorSettings.enterPlayModeOptionsEnabled = _optionsEnabled;
                    EditorSettings.enterPlayModeOptions = _options;
                    SimulatePackSource.Collect = _source;
                    if (!EditorApplication.isPlaying && _scenes.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(_scenes);
                }
                catch (Exception ex) { Active.passed = false; Active.failure += "\nCleanup: " + ex; }
                Active.seconds = (float)(EditorApplication.timeSinceStartup - _started);
                Debug.Log("COLLECTOR_REVIEW " + (Active.passed ? "PASS " : "FAIL ") + Active.id);
                Finish();
            }
        }

        private static CollectorValidationAsset Node(string path, params UnityEngine.Object[] references)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            AssetDatabase.Refresh();
            var asset = AssetDatabase.LoadAssetAtPath<CollectorValidationAsset>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<CollectorValidationAsset>();
                AssetDatabase.CreateAsset(asset, path);
            }
            asset.References = references;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            return asset;
        }

        private static void BundleGraph()
        {
            const string first = Root + "/Graph/A.v2/Child.v3/MixedCase.asset";
            const string second = "Assets/StandaloneAssets/Assets/__CollectorReview20261022/Other.asset";
            const string dependency = Outside + "/Shared.asset";
            const string variantPath = Outside + "/Variant#01.asset";
            const string texturePath = Outside + "/Textures~v2/Leaf.asset";
            const string embeddedPath = Outside + "/#Source/Data/Bridge.asset";
            const string excluded = Root + "/Graph/#Source/Unused.asset";
            const string unrelated = Outside + "/Unused.asset";
            const string hidden = Root + "/Graph/Source~/Hidden.txt";
            var texture = Node(texturePath);
            var shared = Node(dependency, texture);
            var variant = Node(variantPath, shared);
            var embedded = Node(embeddedPath, variant);
            Node(first, embedded, shared);
            Node(second, shared);
            Node(excluded);
            Node(unrelated);
            Directory.CreateDirectory(Path.GetDirectoryName(hidden));
            File.WriteAllText(hidden, "ignored");
            var (pack, sourcePaths) = SimulatePackSource.CreateSnapshot();
            pack.Initialize();
            var a = pack.GetBundleInfoFromAssetPath(first);
            var b = pack.GetBundleInfoFromAssetPath(second);
            var material = pack.GetBundleInfoFromAssetPath(dependency);
            var leaf = pack.GetBundleInfoFromAssetPath(texturePath);
            Check(a.BundlePath.EndsWith("/a.v2/child.v3.ab", StringComparison.Ordinal) && a != b &&
                !pack.HashMode && !pack.FlatMode && pack.BundleList.All(bundle => bundle.DependencyList.Length == 0),
                "Simulation preserves dotted paths and individual bundles without predicting published dependencies.");
            Check(b.BundlePath == "assets/__collectorreview20261022.ab" && pack.GetBundleInfoFromAssetPath(AssetPath.ToRootRelativePath(second)) == b,
                "An asset under a nested Assets directory retains its logical Bundle name and can be found using its stored path.");
            Check(new[] { embeddedPath, excluded, unrelated, hidden }.All(path => !pack.TryGetBundleInfoByAssetKey(AssetPath.Resolve(path), out _)),
                "Ignored directories and unreferenced siblings of external dependencies stay out of the index.");
            Check(leaf != material && pack.GetBundleInfoFromAssetPath(variantPath) == material &&
                material.AssetList.Length == 2 && pack.BundleList.Count(bundle => bundle.AssetList.Contains(AssetPath.Resolve(dependency))) == 1,
                "Transitive and shared external assets are indexed once by directory, including a filename containing #.");
            Check(sourcePaths[AssetPath.Resolve(first)] == first &&
                sourcePaths[AssetPath.Resolve(texturePath)] == texturePath,
                "Root and external asset keys retain their original source paths.");
        }

        private static void ReadOnlySettings()
        {
            const string defaultPath = "Assets/Editor/ResSetting.asset";
            var alternatePath = AssetDatabase.GenerateUniqueAssetPath("Assets/__CollectorAlternateSetting.asset");
            var saved = new Dictionary<string, byte[]>();
            var settings = AssetDatabase.FindAssets("t:ResCollectorSetting").Select(AssetDatabase.GUIDToAssetPath).ToArray();
            foreach (var path in settings)
            {
                saved.Add(path, File.ReadAllBytes(path));
                saved.Add(path + ".meta", File.ReadAllBytes(path + ".meta"));
            }
            try
            {
                foreach (var path in settings) Check(AssetDatabase.DeleteAsset(path), "Temporarily remove isolated settings asset: " + path);
                var before = AssetDatabase.GetAllAssetPaths().OrderBy(path => path).ToArray();
                Check(ResCollectorSetting.LoadSetting() == null, "Missing configuration is represented by null, without a transient settings object.");
                var (bundles, sourcePaths) = ResCollector.Collect();
                var simulate = SimulatePackSource.CreateSnapshot();
                Check(bundles.Length > 0 && bundles.Select(b => b.BundlePath).SequenceEqual(simulate.PackInfo.BundleList.Select(b => b.BundlePath)) &&
                    !ReferenceEquals(sourcePaths, simulate.AssetSourcePaths) && !ReferenceEquals(bundles[0], simulate.PackInfo.BundleList[0]),
                    "Default collection and simulation use the same rules and return independent results.");
                Check(before.SequenceEqual(AssetDatabase.GetAllAssetPaths().OrderBy(path => path)) &&
                    !File.Exists(defaultPath) && !File.Exists(defaultPath + ".meta") && ResCollectorSetting.LoadSetting() == null,
                    "Read-only settings lookup and both collection paths create no asset, meta or directory.");

                var created = ResCollectorSetting.CreateSetting();
                Check(File.Exists(defaultPath) && ReferenceEquals(created, ResCollectorSetting.LoadSetting()) &&
                    ReferenceEquals(created, ResCollectorSetting.CreateSetting()), "Explicit editing creates and reuses one persisted settings asset.");
                Check(AssetDatabase.MoveAsset(defaultPath, alternatePath) == string.Empty, "Move settings to a non-default project path.");
                Check(ReferenceEquals(created, ResCollectorSetting.LoadSetting()), "Read-only lookup still finds settings outside the default path.");
                CollectionRuleTiming();
            }
            finally
            {
                AssetDatabase.DeleteAsset(defaultPath);
                AssetDatabase.DeleteAsset(alternatePath);
                foreach (var pair in saved) File.WriteAllBytes(pair.Key, pair.Value);
                AssetDatabase.Refresh();
            }
        }

        private sealed class CollectorRuleBuildCallback : IBuildCallback
        {
            public CollectorRuleBuildCallback() { }

            public void PreProjectBuild(ProjectBuildConfig config)
            {
                RecordProjectCallback(config, null);
                if (config.CustomConfig.Data.GetValueOrDefault(nameof(PreProjectBuild)) is Action prepare) prepare();
            }

            public void PreStepBuild(ProjectBuildConfig config, Type stepType, string stepName)
            {
                if (config.CustomConfig.Data.GetValueOrDefault(stepType.Name) is Action prepare) prepare();
            }

            public void PostStepBuild(ProjectBuildConfig config, Type stepType, string stepName) { }
            public void PostProjectBuild(ProjectBuildConfig config, ProjectBuildReport report) => RecordProjectCallback(config, report);

            private static void RecordProjectCallback(ProjectBuildConfig config, ProjectBuildReport? report)
            {
                if (config.CustomConfig.Data.GetValueOrDefault(nameof(IncrementalPublishValidation)) is List<ProjectBuildReport?> calls)
                {
                    calls.Add(report);
                }
            }
        }

        private static void CollectionRuleTiming()
        {
            IncrementalPublishValidation.WithIsolatedSource((builder, config) =>
            {
                const string folder = LiteConst.AssetRootPath + "/Grouping/Merged.v2/Child.v3";
                const string sourcePath = folder + "/Other.txt";
                const string parentPath = LiteConst.AssetRootPath + "/Grouping/Merged.v2/alpha.txt";
                const string merged = "grouping/merged.v2.ab";
                void SetGrouping(bool merge)
                {
                    var setting = ResCollectorSetting.LoadSetting();
                    setting.SetIgnorePath(folder, merge);
                    EditorUtility.SetDirty(setting);
                    AssetDatabase.SaveAssetIfDirty(setting);
                }

                Directory.CreateDirectory(folder);
                File.WriteAllText(sourcePath, "grouping");
                File.WriteAllText(parentPath, "parent");
                AssetDatabase.Refresh();
                config.ResConfig.CopyToStreamingAssets = false;
                foreach (var stage in new[] { nameof(IBuildCallback.PreProjectBuild), nameof(ResCollectInfoStep) })
                {
                    config.CustomConfig.Data[stage] = (Action)(() => SetGrouping(true));
                    var report = builder.Build(config);
                    config.CustomConfig.Data.Remove(stage);
                    // The child is scanned first, but the parent's normalized asset key sorts first.
                    Check(report.IsSuccess && builder.Builds.Single().assetNames.SequenceEqual(new[] { parentPath, sourcePath }) &&
                        builder.Builds.Single().assetBundleName == merged,
                        $"{stage} merges the child and sorts by asset key while preserving source casing. {report.ErrorInfo}");

                    SetGrouping(false);
                    var refreshed = ResCollector.Collect();
                    Check(refreshed.Bundles.Select(b => (b.BundleID, b.BundlePath)).SequenceEqual(new[]
                        { (1, merged), (2, "grouping/merged.v2/child.v3.ab") }) &&
                        builder.PackInfo.BundleList.Single().BundlePath == merged,
                        "New collection numbers the split bundles in logical path order and preserves the completed build.");
                }
            });
        }

        private static void FlatBuildCollision()
        {
            IncrementalPublishValidation.WithIsolatedSource((builder, config) =>
            {
                const string first = LiteConst.AssetRootPath + "/a/b_c/First.txt";
                const string second = LiteConst.AssetRootPath + "/a_b/c/Second.txt";
                foreach (var path in new[] { first, second })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, path);
                }
                AssetDatabase.Refresh();
                config.ResConfig.CopyToStreamingAssets = false;
                var normal = builder.Build(config);
                Check(normal.IsSuccess && builder.Builds.Single(b => b.assetBundleName == "a/b_c.ab").assetNames.Single() == first &&
                    builder.Builds.Single(b => b.assetBundleName == "a_b/c.ab").assetNames.Single() == second,
                    "Non-flat build keeps both logical bundles and their source paths. " + normal.ErrorInfo);

                config.ResConfig.FlatMode = true;
                foreach (var hash in new[] { false, true })
                {
                    config.ResConfig.HashMode = hash;
                    var report = builder.Build(config);
                    Check(!report.IsSuccess && report.ErrorInfo.Contains("Bundle build path collision") &&
                        report.ErrorInfo.Contains("a/b_c.ab") && report.ErrorInfo.Contains("a_b/c.ab") &&
                        report.ErrorInfo.Contains("a_b_c.ab") && builder.Manifest == null,
                        "Flat collision reports both logical names and the output before native build, HashMode=" + hash);
                }
            });
        }

        private static void BundleViewerPaths()
        {
            const string outsidePath = Outside + "/Viewer/ViewerShared.asset";
            const string first = Root + "/Viewer/Group.v2/MixedCase.asset";
            const string second = Root + "/Viewer/Other/Second.asset";
            const string moved = Root + "/Viewer/Other/Moved.asset";
            var shared = Node(outsidePath);
            Node(first, shared);
            Node(second, shared);
            var expectedPaths = new[] { first, second, outsidePath };
            var tree = new BundleViewerTreeView(new TreeViewState());
            BundleViewerTreeItem[] Rows()
            {
                tree.ExpandAll();
                return tree.GetRows().Cast<BundleViewerTreeItem>().ToArray();
            }

            var findAsset = typeof(BundleViewerTreeView).GetMethod("FindFirstAssetPath", BindingFlags.Static | BindingFlags.NonPublic);
            tree.Refresh();
            foreach (var combine in new[] { true, false })
            {
                tree.CombineMode = combine;
                tree.Reload();
                var nodes = Rows();
                var assets = nodes.Where(n => expectedPaths.Contains(n.Path)).ToArray();
                Check(assets.Length == expectedPaths.Length && expectedPaths.All(path => assets.Any(n => n.Path == path)) &&
                    assets.All(n => n.Size == new FileInfo(n.Path).Length),
                    "Viewer preserves real source paths and sizes including shared assets, CombineMode=" + combine);
                Check(nodes.Where(n => n.depth == 0).Sum(n => n.Size) == nodes.Where(n => n.Type != "bundle").Sum(n => n.Size) &&
                    nodes.Where(n => n.Type == "bundle").All(n => n.Size == n.children.Cast<BundleViewerTreeItem>().Sum(c => c.Size)),
                    "Each viewer folder counts its children once, CombineMode=" + combine);
                foreach (var asset in assets)
                {
                    var bundle = (BundleViewerTreeItem)asset.parent;
                    var logicalPath = AssetPath.NormalizeBundlePath(AssetPath.StripAssetRoot(PathUtils.GetParentPath(asset.Path))) + LiteConst.BundleFileExt;
                    Check(bundle.Path == logicalPath && (string)findAsset.Invoke(null, new object[] { bundle }) == asset.Path &&
                        AssetDatabase.IsValidFolder(PathUtils.GetParentPath(asset.Path)),
                        "Logical bundle and Alt-click target match " + asset.Path);
                }
            }

            Check(AssetDatabase.MoveAsset(second, moved) == string.Empty, "Move an asset while the Viewer is open.");
            tree.CombineMode = true;
            tree.Reload();
            tree.multiColumnHeader.SetSorting(2, true);
            var stale = Rows();
            Check(stale.Single(n => n.Path == second) is { Type: "Missing", Size: 0 } && stale.All(n => n.Path != moved),
                "Changing display mode and sorting keep the previous collection and tolerate missing source files.");
            tree.Refresh();
            var updated = Rows();
            Check(updated.All(n => n.Path != second) && updated.Single(n => n.Path == moved).Size == new FileInfo(moved).Length,
                "Refresh replaces the previous collection and displays the moved file.");
        }
    }
}
