using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using System.Threading;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal abstract class BundleValidation
    {
        protected const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        protected static Harness Current;
        protected static ValidationCase _case;

        protected static UniTask DriveAssetsUntil(Func<bool> ready, string operation, float seconds = 12f)
            => ValidationWait.DriveUntil(ready, operation, TickAssetFixture, seconds);

        protected static void TickAssetFixture()
        {
            if (Current != null && !Current.Disposed) Current.Provider.Tick(0);
        }

        protected static async UniTask Cleanup()
        {
            if (Current == null) return;
            foreach (var handle in Current.Handles) handle.Dispose();
            Current.Locater.FinishOutstanding();
            var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Where(s => s.name == "validation_scene" || s.name.StartsWith("editor_validation_", StringComparison.Ordinal)).ToArray();
            foreach (var scene in scenes)
            {
                if (!string.IsNullOrEmpty(_case.failure) && scene.IsValid() && scene.isLoaded)
                {
                    // Test isolation only: do not let a failed production ownership path contaminate later cases.
                    _case.CleanupFailed("Harness-only cleanup of leaked fixture Scene " + scene.name + "#" + scene.handle +
                        "; this is not counted as successful production cleanup.");
                    SceneManager.UnloadSceneAsync(scene);
                }
                try
                {
                    await DriveAssetsUntil(() => !scene.IsValid() || !scene.isLoaded, "Scene cleanup", 15);
                }
                catch (TimeoutException ex)
                {
                    _case.Fail("Production scene cleanup did not finish: " + scene.name + "#" + scene.handle + "\n" + ex);
                    if (scene.IsValid() && scene.isLoaded)
                    {
                        _case.CleanupFailed("Harness-only cleanup after timeout for Scene " + scene.name + "#" + scene.handle +
                            "; the production cleanup failure remains a failed case.");
                        SceneManager.UnloadSceneAsync(scene);
                        await DriveAssetsUntil(() => !scene.IsValid() || !scene.isLoaded, "Harness scene isolation cleanup", 15);
                    }
                }
            }
            if (!Current.Disposed)
            {
                Current.Assets.UnloadUnusedAssets(20);
                await Current.Shutdown();
            }
            foreach (var bundle in Current.Locater.Opened)
            {
                if (bundle == null) continue;
                _case.CleanupFailed("Harness-only cleanup of native Bundle " + bundle.name);
                bundle.Unload(true);
            }
            Current = null;
            await UniTask.Yield();
        }

        protected static Harness New(bool manual = false, int concurrency = 10)
        {
            Current = new Harness(manual, concurrency);
            return Current;
        }

        protected static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, Private).GetValue(target);

        protected static void Set(object target, string field, object value) => target.GetType().GetField(field, Private).SetValue(target, value);

        protected static void Check(bool condition, string message) => _case.Check(condition, message);

        protected static List<ITask> TaskSnapshot()
        {
            var tasks = new List<ITask>();
            LiteRuntime.Task.CopyTasksTo(tasks);
            return tasks;
        }

        protected static List<GateTask> FillGroup(int groupId, int count)
        {
            var tasks = new List<GateTask>();
            for (var i = 0; i < count; i++)
            {
                var task = new GateTask();
                tasks.Add(task);
                LiteRuntime.Task.AddTask(task, groupId);
            }
            return tasks;
        }

        protected static async UniTask ReleaseGates(List<GateTask> gates)
        {
            foreach (var task in gates) task.Cancel();
            await DriveAssetsUntil(() => gates.All(task => task.Disposed), "Gate tasks retired");
        }

        protected sealed class GateTask : BaseTask
        {
            internal bool Disposed;
            protected override void OnExecute() { }
            protected override void OnDispose() { Disposed = true; }
        }

        protected static AssetBundle NativeBundle(IBundleResource resource) => resource == null ? null : Get<AssetBundle>(resource, "_bundle");

        protected sealed class Harness
        {
            internal readonly AssetManager Provider = new();
            internal readonly AssetSystem Assets = new();
            internal readonly Locator Locater;
            internal readonly List<IDisposable> Handles = new();
            internal bool Disposed;
            internal SceneHandle Scene(CancellationToken token = default)
            {
                var handle = Assets.LoadSceneHandle(ScenePath, ct: token);
                Handles.Add(handle);
                return handle;
            }
            internal async UniTask Shutdown()
            {
                if (Disposed) return;
                var shutdown = Assets.DisposeAsync();
                await DriveAssetsUntil(() => shutdown.Status.IsCompleted(), "Asset fixture shutdown");
                await shutdown;
                Disposed = true;
            }
            internal Harness(bool manual, int concurrency = 10, bool scheduleManual = false)
            {
                Locater = new Locator(manual, scheduleManual);
                var pack = new VersionPackInfo("validation", "windows", false, false, new[]
                {
                    new BundleInfo(1, "text.ab", new[] { TextPath, SecondTextPath, "assets/__session_validation/missing.txt" }, null),
                    new BundleInfo(2, "b.ab", new[] { MaterialPath }, null),
                    new BundleInfo(3, "a.ab", new[] { PrefabPath }, new[] { "b.ab" }),
                    new BundleInfo(4, "c.ab", new[] { SecondPrefabPath }, new[] { "b.ab" }),
                    new BundleInfo(5, "scene.ab", new[] { ScenePath, "assets/__session_validation/nonexistent_scene.unity" }, new[] { "b.ab" }),
                    new BundleInfo(6, "audio.ab", new[] { AudioPath }, null),
                    new BundleInfo(7, "effect.ab", new[] { EffectPath }, null),
                    new BundleInfo(8, "config.ab", new[] { BinaryConfigPath }, null),
                    new BundleInfo(9, "spawn.ab", new[] { SpawnPath }, new[] { "a.ab", "c.ab" }),
                    new BundleInfo(10, "prefab-first.ab", new[] { PrefabFirstPath }, new[] { "a.ab", "b.ab" }),
                    new BundleInfo(11, "material-first.ab", new[] { MaterialFirstPath }, new[] { "b.ab", "c.ab" })
                });
                foreach (var bundle in pack.BundleList)
                {
                    var file = new FileInfo(Path.Combine(BundleFolder, bundle.BundlePath));
                    if (file.Exists) bundle.Size = file.Length;
                }
                pack.Initialize();
                Set(Provider, "_packInfo", pack);
                Set(Provider, "_bundleLoader", new AssetBundleLoader(Locater, pack, concurrency));
                Set(Assets, "_manager", Provider);
            }
            internal AssetHandle<T> Asset<T>(string path, CancellationToken token = default) where T : UnityEngine.Object
            {
                var handle = Assets.LoadAssetHandle<T>(path, ct: token); Handles.Add(handle); return handle;
            }
            internal bool Has(string path) => Provider.TryGetBundleCache(path, out _);
            internal AssetBundleCache Cache(string path) => Provider.GetOrCreateBundleCache(path);
            internal int Refs(string path) => Get<int>(Cache(path), "_refCount");
            internal AssetInfoCache Entry(string bundle, string path, Type type = null) => Get<Dictionary<(string, Type), AssetInfoCache>>(Cache(bundle), "_assetCacheMap")[(path, type ?? typeof(TextAsset))];
            internal int AssetRefs(string bundle, string path, Type type = null) => Get<int>(Entry(bundle, path, type), "_refCount");
            internal AssetBundle Finish(string path, bool success)
            {
                AssetBundle bundle = null;
                if (success)
                {
                    bundle = AssetBundle.LoadFromFile(Path.Combine(BundleFolder, path));
                    if (bundle == null) throw new Exception("Controlled bundle could not load: " + path);
                    Locater.Opened.Add(bundle);
                }
                Locater.Manual[path].Finish(bundle);
                Get<AssetBundleLoader>(Provider, "_bundleLoader").Tick(0);
                return bundle;
            }
        }

        protected sealed class Locator : IBundleProvider
        {
            private readonly bool _manual;
            private readonly bool _scheduleManual;
            internal readonly Dictionary<string, int> Calls = new();
            internal readonly List<string> Started = new();
            internal readonly Dictionary<string, ManualTask> Manual = new();
            internal readonly List<AssetBundle> Opened = new();
            internal Locator(bool manual, bool scheduleManual = false) { _manual = manual; _scheduleManual = scheduleManual; }
            public BaseTask LoadVersionPack(string name) => throw new NotSupportedException();
            public ILoadBundleTask LoadBundle(string path, string hash)
            {
                Calls[path] = Calls.TryGetValue(path, out var count) ? count + 1 : 1;
                Started.Add(path);
                if (_manual)
                {
                    var task = new ManualTask();
                    Manual[path] = task;
                    if (_scheduleManual) LiteRuntime.Task.AddTask(task, LiteConst.TaskGroupId.Asset, TaskPriority.Urgent);
                    else task.Execute();
                    return task;
                }
                var localTask = new LoadLocalBundleTask(Path.Combine(BundleFolder, path));
                LiteRuntime.Task.AddTask(localTask, LiteConst.TaskGroupId.Asset, TaskPriority.Urgent);
                return localTask;
            }
            internal void FinishOutstanding()
            {
                foreach (var task in Manual.Values.ToArray()) if (!task.IsDone) task.Finish(null);
            }
        }

        protected sealed class ManualTask : BaseTask, ILoadBundleTask
        {
            public IBundleResource GetBundle() => Result as IBundleResource;
            internal void Finish(AssetBundle bundle)
            {
                if (IsDone)
                {
                    if (bundle != null && (State != TaskState.Succeeded || !ReferenceEquals(NativeBundle(GetBundle()), bundle)))
                        bundle.Unload(true);
                    return;
                }
                Complete(bundle != null ? new AssetBundleResource(bundle) : null);
            }
            protected override void OnExecute() { }
        }
    }
}
