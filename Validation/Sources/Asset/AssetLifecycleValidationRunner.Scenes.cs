using System;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using LiteQuark.Editor.LoadProfiler;
using LiteQuark.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal sealed partial class AssetLifecycleValidationRunner : BundleValidation
    {
        private static async UniTask<bool> ObserveCancellation(SceneHandle handle, CancellationToken expected)
        {
            try { await handle; }
            catch (OperationCanceledException ex) { return ex.CancellationToken == expected; }
            return false;
        }

        private static async UniTask SubmittedScene()
        {
            var h = New(true);
            using var token = new CancellationTokenSource();
            var cancelled = h.Scene(token.Token);
            h.Provider.Tick(0);
            var dependency = h.Finish("b.ab", true);
            var bundle = h.Finish("scene.ab", true);
            var lateSceneArrived = false;
            void ObserveScene(Scene scene, LoadSceneMode mode)
            {
                if (string.Equals(scene.path, ScenePath, StringComparison.OrdinalIgnoreCase)) lateSceneArrived = true;
            }

            SceneManager.sceneLoaded += ObserveScene;
            try
            {
                var waiting = ObserveCancellation(cancelled, token.Token);
                LiteRuntime.Task.Tick(0);
                token.Cancel();
                Check(waiting.Status.IsCompleted() && await waiting && cancelled.Result == null,
                    "Cancellation ends the pending wait immediately with the original token.");
                await DriveAssetsUntil(() => lateSceneArrived && !SceneManager.GetSceneByName("validation_scene").isLoaded &&
                    h.Refs("scene.ab") == 0, "Late scene delivery returns its lease and unloads the scene");
                Check(cancelled.State == AssetHandleState.Cancelled && cancelled.Result == null &&
                    await ObserveCancellation(cancelled, token.Token), "A later await still observes the original cancellation.");

                lateSceneArrived = false;
                var handle = h.Scene();
                LiteRuntime.Task.Tick(0);
                var shutdown = h.Shutdown();
                Check(!lateSceneArrived && handle.State == AssetHandleState.Failed && handle.GetAwaiter().IsCompleted &&
                    shutdown.Status == UniTaskStatus.Pending && bundle != null && dependency != null,
                    "Shutdown ends the Handle wait while Unity is still loading the scene.");
                await shutdown;
                Check(lateSceneArrived && !handle.Result.HasValue && !SceneManager.GetSceneByName("validation_scene").isLoaded &&
                    bundle == null && dependency == null, "The late scene unloads and both Bundles are released.");
            }
            finally { SceneManager.sceneLoaded -= ObserveScene; }
        }

        private static async UniTask ProfilerRestart(ProfilerCore profiler)
        {
            var runtime = LiteRuntime.Instance;
            var settings = runtime.Launcher.Settings.Asset;
            var mode = settings.BundleModeByBuild;
            var limit = settings.ConcurrencyLimit;
            async UniTask Restart()
            {
                var previous = LiteRuntime.Asset;
                runtime.Restart();
                await ValidationWait.Until(() => runtime.State == LiteRuntime.RuntimeState.Running &&
                    !ReferenceEquals(previous, LiteRuntime.Asset), "Restart with profiler recording");
            }

            try
            {
                // A single slot leaves the scene bundle pending when its material completes.
                settings.BundleModeByBuild = new BuildValue<BundleLoadMode>(BundleLoadMode.BuiltIn);
                settings.ConcurrencyLimit = 1;
                await Restart();
                settings.ConcurrencyLimit = limit;
                using var interrupted = LiteRuntime.Asset.LoadSceneHandle(ScenePath);
                var oldSession = LatestSession;
                await ValidationWait.Until(() => oldSession.BundleCount > 0 || interrupted.IsDone, "First scene dependency");
                Check(!interrupted.IsDone && oldSession.BundleCount == 1, "The scene still waits after its dependency completed.");
                var dependency = oldSession.Records.Single(r => r.Type == AssetLoadEventType.Bundle);
                await Restart();
                Check(interrupted.State == AssetHandleState.Failed && oldSession.State == ProfilerSessionState.Failed &&
                    profiler.GetAllSessions().Contains(oldSession) &&
                    profiler.GetAllRecords().Contains(dependency), "Restart retains the first session and completed dependency history.");

                using var fresh = LiteRuntime.Asset.LoadSceneHandle(ScenePath);
                var session = LatestSession;
                await ValidationWait.Until(() => fresh.IsDone, "Reload the scene after restart");
                var scene = fresh.Result.Value;
                fresh.Dispose();
                await ValidationWait.Until(() => !scene.isLoaded, "Unload reloaded scene");
                Check(session.BundleCount == 2 && session.Records.Any(r => r.Type == AssetLoadEventType.Bundle &&
                    r.BundlePath == dependency.BundlePath && r.RecordId != dependency.RecordId && r.IsSuccess),
                    "The new session records its own scene bundle and material read.");
                var load = session.Records.Single(r => r.Type == AssetLoadEventType.Scene);
                Check(session.State == ProfilerSessionState.Succeeded && load.IsSuccess && load.RecordId != session.SessionId &&
                    session.DependencyTree.Children.Single().Children.Any(child => child.Record == load),
                    "The scene request and scene load have separate identities even though they share one scene cache.");
            }
            finally
            {
                settings.BundleModeByBuild = mode;
                settings.ConcurrencyLimit = limit;
                await Restart();
            }
        }

        private static async UniTask RestartWithScene()
        {
            var runtime = LiteRuntime.Instance;
            var original = LiteRuntime.Asset;
            var launcher = runtime.Launcher;
            var startup = SceneManager.GetActiveScene();
            Check(original.HasAsset(startup.path), "The fixture manifest contains the active startup scene.");
            using var duplicateStartup = original.LoadSceneHandle(startup.path.ToUpperInvariant());
            await ValidationWait.Until(() => duplicateStartup.IsDone, "Duplicate startup scene request");
            Check(duplicateStartup.State == AssetHandleState.Failed, "The startup scene cannot become a managed gameplay scene.");

            using var handle = original.LoadSceneHandle(EditorScenePath);
            await ValidationWait.Until(() => handle.IsDone, "Additive gameplay scene");
            var scene = handle.Result.Value;
            runtime.Restart();
            await ValidationWait.Until(() => runtime.State == LiteRuntime.RuntimeState.Running &&
                !ReferenceEquals(original, LiteRuntime.Asset), "Restart while gameplay is loaded");
            Check(launcher == runtime.Launcher && startup.isLoaded && scene.isLoaded,
                "Restart reuses the Launcher and leaves the delivered scene to its owner.");

            using var duplicate = LiteRuntime.Asset.LoadSceneHandle(EditorScenePath);
            await ValidationWait.Until(() => duplicate.IsDone, "Cross-generation duplicate scene");
            Check(duplicate.State == AssetHandleState.Failed, "The previous scene must exit before the same path can load again.");
            handle.Dispose();
            await ValidationWait.Until(() => !SceneManager.GetSceneByPath(EditorScenePath).IsValid(), "Old Handle finishes unloading its scene");
            using var next = LiteRuntime.Asset.LoadSceneHandle(EditorScenePath);
            await ValidationWait.Until(() => next.IsDone, "Scene reload after its owner releases it");
            Check(next.Result.HasValue, "Released scene path reloads: " + next.Error?.Message);
            var reloaded = next.Result.Value;
            next.Dispose();
            await ValidationWait.Until(() => !reloaded.isLoaded, "Owner unloads the replacement scene");
        }

        private static async UniTask SceneFailureRetry()
        {
            var h = New(true);
            var missing = h.Assets.LoadSceneHandle("missing/validation_scene.unity");
            h.Handles.Add(missing);
            await missing;
            await missing;
            Check(missing.State == AssetHandleState.Failed && missing.Result == null,
                "Repeated waits on a missing scene finish normally without reserving the path.");
            var first = h.Scene();
            async UniTask<SceneHandle> RetryOnFailure()
            {
                await first;
                return h.Scene();
            }
            var retry = RetryOnFailure();
            h.Provider.Tick(0);
            h.Finish("b.ab", true);
            h.Finish("scene.ab", false);
            var valid = await retry;
            Check(first.State == AssetHandleState.Failed && !valid.IsDone,
                "The failure continuation can immediately reserve the same path again.");
            h.Provider.Tick(0);
            h.Finish("scene.ab", true);
            await DriveAssetsUntil(() => valid.IsDone, "Same path after Bundle failure");
            Check(valid.Result.HasValue && valid.Result.Value.path.Equals(ScenePath, StringComparison.OrdinalIgnoreCase) &&
                valid.Result.Value.GetRootGameObjects().Any(go => go.name == "SessionValidationSceneMarker"),
                "Retry loads the expected native scene.");
            var scene = valid.Result.Value;
            valid.Dispose();
            using var unloading = h.Assets.LoadSceneHandle(ScenePath);
            Check(unloading.State == AssetHandleState.Failed, "The path stays occupied while the Handle is unloading its scene.");
            await DriveAssetsUntil(() => !scene.isLoaded && h.Refs("scene.ab") == 0, "Retried scene exits and releases its Bundle lease");
            using var missingInBundle = h.Assets.LoadSceneHandle("Assets/__session_validation/nonexistent_scene.unity");
            Check(missingInBundle.State == AssetHandleState.Failed && missingInBundle.Result == null && h.Refs("scene.ab") == 0,
                "A missing scene path fails the request and releases its Bundle lease.");
        }

        private static async UniTask QueuedCancel()
        {
            var beforeDelivery = New(true);
            using var missing = beforeDelivery.Assets.LoadSceneHandle("Assets/__session_validation/nonexistent_scene.unity");
            var pending = beforeDelivery.Scene();
            async UniTask CloseOnFailure()
            {
                await missing;
                await beforeDelivery.Shutdown();
            }
            var closing = CloseOnFailure();
            beforeDelivery.Provider.Tick(0);
            beforeDelivery.Finish("b.ab", true);
            beforeDelivery.Finish("scene.ab", true);
            await closing;
            Check(missing.State == AssetHandleState.Failed && pending.State == AssetHandleState.Failed &&
                !SceneManager.GetSceneByName("validation_scene").isLoaded,
                "Closing from the first delivery fails the other reservation without starting a scene read.");
            await Cleanup();

            var h = New(true);
            var token = new CancellationToken(true);
            var cancelled = h.Scene(token);
            Check(await ObserveCancellation(cancelled, token) && await ObserveCancellation(cancelled, token) &&
                h.Locater.Calls.Count == 0, "Pre-cancellation preserves its token across waits and starts no Bundle work.");
            var queued = h.Scene();
            queued.Dispose();
            Check(await ObserveCancellation(queued, default), "Disposal cancels the scene before its first await.");
            using var duplicate = h.Assets.LoadSceneHandle(ScenePath);
            Check(duplicate.State == AssetHandleState.Failed && h.Locater.Calls.Count == 0,
                "The cancelled consumer leaves its queued scene path reserved.");
            h.Provider.Tick(0);
            h.Finish("b.ab", true);
            h.Finish("scene.ab", true);
            var task = TaskSnapshot().OfType<LoadSceneTask>().Single();
            await h.Shutdown();
            Check(!task.IsExecuted && task.State == TaskState.Cancelled && queued.State == AssetHandleState.Cancelled &&
                !SceneManager.GetSceneByName("validation_scene").isLoaded, "Closing cancels a queued task before it reaches Unity.");
        }

        private static async UniTask ScenePathOwnership()
        {
            var h = New();
            var first = h.Scene();
            async UniTask<Scene?> ObserveFirst()
            {
                await first;
                return first.Result;
            }
            var waiter1 = ObserveFirst();
            var waiter2 = ObserveFirst();
            SceneVisitorInfo[] SceneVisitors() => h.Assets.GetVisitorInfo().BundleVisitors.Single(bundle => bundle.BundlePath == "scene.ab").SceneVisitors;
            void CheckDuplicate(string stage)
            {
                using var duplicate = h.Assets.LoadSceneHandle(ScenePath.ToUpperInvariant());
                Check(duplicate.State == AssetHandleState.Failed && duplicate.Error.ResourceKey == ScenePath,
                    "Duplicate path rejected while " + stage);
            }
            CheckDuplicate("waiting for the Bundle");
            Check(SceneVisitors().Length == 0, "The debugger skips the scene while its Bundle is queued.");
            await DriveAssetsUntil(() => first.IsDone, "First scene load");
            var original = first.Result.Value;
            Check(waiter1.Status.IsCompleted() && waiter2.Status.IsCompleted() &&
                await waiter1 == original && await waiter2 == original && await ObserveFirst() == original,
                "Both pending waiters and a later await observe the same scene.");
            var scenes = SceneVisitors();
            Check(scenes.Length == 1 && scenes[0].SceneName == ScenePath, "The debugger lists the managed path under its Bundle.");
            CheckDuplicate("loaded");
            await SceneManager.UnloadSceneAsync(original).ToUniTask();
            Check(SceneVisitors().Length == 0, "The debugger hides the scene after native unload.");
            var replacement = h.Scene();
            await DriveAssetsUntil(() => replacement.IsDone, "Reload after external scene unload");
            var current = replacement.Result.Value;
            Check(!first.Result.HasValue, "The old Handle remains empty after the same path loads again.");
            first.Dispose();
            Check(replacement.Result == current && current.isLoaded && AssetPath.ResolveScene(current.path) == ScenePath,
                "Disposing the old Handle leaves the replacement scene loaded at the requested path.");
            var main = NativeBundle(h.Cache("scene.ab").Bundle);
            var dependency = NativeBundle(h.Cache("b.ab").Bundle);
            await h.Shutdown();
            Check(main == null && dependency == null, "Closing releases both native Bundles despite the outstanding scene Handle.");
            if (current.isLoaded) await SceneManager.UnloadSceneAsync(current).ToUniTask();
            Check(!replacement.Result.HasValue, "An externally unloaded scene is no longer returned by its old Handle.");
        }
    }
}
