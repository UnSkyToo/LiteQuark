using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEngine;
using System.Runtime.ExceptionServices;
using static LiteQuark.Editor.BundleFixtures;

namespace LiteQuark.Editor
{
    internal sealed partial class AddonsValidationRunner : BundleValidation
    {
        private sealed class RestartFixture
        {
            internal readonly LiteLauncherSettings OriginalSetting = LiteRuntime.Instance.Launcher.Settings;
            internal readonly GameObject Camera = new("RestartUICamera", typeof(Camera));
            internal readonly string Scratch = Path.Combine(ValidationEnvironment.Root, "Scratch", "restart_" + Guid.NewGuid().ToString("N"));
            internal readonly UniTaskCompletionSource DisposeGate = new();
            internal readonly List<Exception> Errors = new();
            internal GateTask AssetGate;
            internal ExceptionDispatchInfo Failure;
            internal bool RequestRestart;
            internal string PlatformFolder => Path.Combine(Scratch, AppUtils.GetCurrentPlatformName().ToLowerInvariant());
            internal string ContentFolder => Path.Combine(PlatformFolder, AppUtils.GetMainVersion());

            internal RestartFixture(Action<ProbeUI> onOpen)
            {
                ProbeUI.Opening = onOpen;
                UniTaskScheduler.UnobservedTaskException += OnUnobserved;
            }

            internal void CaptureFailure(Exception error)
            {
                if (Failure == null) Failure = ExceptionDispatchInfo.Capture(error);
                else if (!ReferenceEquals(Failure.SourceException, error)) Errors.Add(error);
            }

            internal void OnUnobserved(Exception error)
            {
                // Restart is fire-and-forget; retain its original exception without suppressing the normal error log.
                CaptureFailure(error);
                Debug.LogException(error);
            }
        }

        private static RestartFixture _restartFixture;

        private sealed class RestartSystemProbe : ISystem
        {
            public UniTask<bool> Initialize(CancellationToken ct = default) => UniTask.FromResult(true);
            public UniTask DisposeAsync() => _restartFixture.DisposeGate.Task;
        }

        private sealed class RestartEntryProbe : IGameEntry, ITick
        {
            public UniTask<bool> Initialize(CancellationToken ct = default) => UniTask.FromResult(true);
            public UniTask DisposeAsync() => UniTask.CompletedTask;

            public void Tick(float deltaTime)
            {
                if (!_restartFixture.RequestRestart) return;
                _restartFixture.RequestRestart = false;
                LiteRuntime.Instance.Restart();
            }
        }

        private static async UniTask RuntimeRestartPendingUI()
        {
            var runtime = LiteRuntime.Instance;
            var opened = new List<ProbeUI>();
            var updates = 0;
            var closes = 0;
            var fixture = new RestartFixture(ui =>
            {
                opened.Add(ui);
                ui.Updating = () => updates++;
                ui.Closing = () => closes++;
            });
            var content = fixture.ContentFolder;
            try
            {
                Directory.CreateDirectory(content);
                Check((File.GetAttributes(fixture.Scratch) & FileAttributes.ReparsePoint) == 0,
                    "Restart content uses a new ordinary directory in the owned Scratch root.");
                foreach (var bundle in new[] { "a.ab", "b.ab" }) File.Copy(Path.Combine(BundleFolder, bundle), Path.Combine(content, bundle));
                var pack = new VersionPackInfo(AppUtils.GetVersion(), AppUtils.GetCurrentPlatformName(), false, false, new[]
                {
                    new BundleInfo(1, "b.ab", new[] { MaterialPath }, null),
                    new BundleInfo(2, "a.ab", new[] { PrefabPath }, new[] { "b.ab" })
                });
                File.WriteAllBytes(Path.Combine(content, AppUtils.GetVersionFileName()), pack.ToBinaryData());
                var setting = new LiteLauncherSettings();
                setting.Asset.BundleModeByBuild = new BuildValue<BundleLoadMode>(BundleLoadMode.Remote);
                setting.Asset.BundleRemoteUri = new Uri(fixture.Scratch + Path.DirectorySeparatorChar).AbsoluteUri;
                setting.Asset.DisableUnityWebCache = true;
                setting.Asset.TaskConcurrencyLimit = 1;
                setting.SystemList.Add(new LiteSystemEntry { AssemblyQualifiedName = typeof(RestartSystemProbe).AssemblyQualifiedName });
                setting.SystemList.Add(new LiteSystemEntry
                {
                    AssemblyQualifiedName = typeof(UISystem).AssemblyQualifiedName,
                    Setting = new UISystemSetting { UICamera = fixture.Camera.GetComponent<Camera>() }
                });
                setting.GameEntry = typeof(RestartEntryProbe).AssemblyQualifiedName;

                await ValidationEnvironment.QuitRuntime();
                _restartFixture = fixture;
                runtime.Launcher.Settings = setting;
                runtime.Startup(runtime.Launcher);
                await ValidationWait.Until(() => runtime.State == LiteRuntime.RuntimeState.Running, "Restart fixture startup");
                var oldUI = LiteRuntime.Get<UISystem>();
                var oldRoot = oldUI.CanvasRoot;

                // Warm the Bundle while leaving its GameObject-typed extraction for OpenUI.
                GameObject prefab;
                using (var warmup = LiteRuntime.Asset.LoadAssetHandle<UnityEngine.Object>(PrefabPath))
                {
                    await ValidationWait.Until(() => warmup.IsDone, "Restart prefab Bundle warmup");
                    prefab = warmup.Result as GameObject;
                    Check(prefab != null, "The real prefab Bundle is ready before opening the UI.");
                }
                fixture.AssetGate = new GateTask();
                LiteRuntime.Task.AddTask(fixture.AssetGate, LiteConst.TaskGroupId.Asset);
                await ValidationWait.Until(() => fixture.AssetGate.IsExecuted, "Restart Asset group gate");

                object extraction = null;
                var extractionSucceeded = false;
                void ObserveExtraction(AssetLoadEventArgs load)
                {
                    if (load.TargetType != AssetLoadEventType.Asset) return;
                    if (load.Timing == AssetLoadEventTiming.Begin && load.AssetType == typeof(GameObject) && load.AssetPath == PrefabPath)
                        extraction = load.Target;
                    else if (load.Timing == AssetLoadEventTiming.End && ReferenceEquals(load.Target, extraction))
                        extractionSucceeded = load.IsSuccess;
                }
                AssetLoadEventDispatcher.OnLoadEvent += ObserveExtraction;
                try
                {
                    var pending = Open(oldUI).Preserve();
                    Check(extraction != null && !extractionSucceeded && pending.Status == UniTaskStatus.Pending,
                        "OpenUI is waiting for GameObject extraction behind the occupied asset slot.");
                    fixture.RequestRestart = true;
                    await ValidationWait.Until(() => pending.Status.IsCompleted(), "Restart cancels the old OpenUI");
                    var cancelled = false;
                    try { await pending; } catch (OperationCanceledException) { cancelled = true; }
                    Check(cancelled && runtime.State == LiteRuntime.RuntimeState.Stopping && ReferenceEquals(oldUI.CanvasRoot, null),
                        "The old UISystem cancels OpenUI and relinquishes its Canvas before restart completes.");

                    fixture.AssetGate.Cancel();
                    await ValidationWait.Until(() => extractionSucceeded, "Late prefab extraction after UI cancellation");
                    await UniTask.NextFrame();
                    LiteRuntime.Asset.UnloadUnusedAssets();
                    Check(opened.Count == 0 && oldRoot == null && prefab == null,
                        "Late delivery does not open the cancelled window or retain its prefab, and the old Canvas is destroyed.");
                }
                finally { AssetLoadEventDispatcher.OnLoadEvent -= ObserveExtraction; }

                fixture.DisposeGate.TrySetResult();
                await ValidationWait.Until(() => runtime.State == LiteRuntime.RuntimeState.Running &&
                    LiteRuntime.Get<UISystem>() != oldUI, "New UISystem after restart");
                var newUI = LiteRuntime.Get<UISystem>();
                var newRoot = newUI.CanvasRoot;
                Check(newUI.UICamera == fixture.Camera.GetComponent<Camera>(), "The new UISystem uses the configured scene camera.");

                var request = Open(newUI).Preserve();
                await ValidationWait.Until(() => request.Status.IsCompleted(), "New UISystem opens the same prefab");
                var ui = await request;
                var go = ui == null ? null : ui.Go;
                Check(ui != null && opened.Count == 1 && ReferenceEquals(opened[0], ui) && ReferenceEquals(ui.System, newUI) &&
                    go != null && go.transform.IsChildOf(newRoot) && go.GetComponent<Renderer>().sharedMaterial != null,
                    "The new round reloads the same prefab and dependency, calls only the new OnOpen, and parents it under the new Canvas.");
                await ValidationWait.Until(() => updates > 0, "New UI participates in Runtime Tick");
                var prefabBundle = AssetBundle.GetAllLoadedAssetBundles().Single(bundle => bundle.name == "a.ab");
                newUI.CloseUI(ui);
                await ValidationWait.Until(() => go == null, "New UI deferred close destruction");
                LiteRuntime.Asset.UnloadUnusedAssets();
                Check(closes == 1 && ui.State == UIState.Closed && ui.Go == null && prefabBundle == null,
                    "The new window closes once and releases its instance and prefab.");
                var roots = UnityEngine.Object.FindObjectsOfType<RectTransform>(true).Where(root => root.parent == null && root.name == "Canvas").ToArray();
                Check(roots.Length == 1 && roots[0] == newRoot && opened.Count == 1, "Only the replacement UI and Canvas were delivered.");
            }
            catch (Exception ex) { fixture.CaptureFailure(ex); }
            finally { await FinishRestartFixture(fixture); }
        }

        private static async UniTask FinishRestartFixture(RestartFixture fixture)
        {
            var runtime = LiteRuntime.Instance;
            // Keep cleanup local to this fixture, but attempt independent steps even if shutdown or an earlier step fails.
            void Clean(Action action)
            {
                try { action(); }
                catch (Exception ex) { fixture.Errors.Add(ex); }
            }

            Clean(() => fixture.AssetGate?.Cancel());
            Clean(() => fixture.DisposeGate.TrySetResult());
            try
            {
                if (runtime.State == LiteRuntime.RuntimeState.Stopping)
                    await ValidationWait.Until(() => runtime.State != LiteRuntime.RuntimeState.Stopping, "Restart fixture leaves shutdown");
                if (runtime.State != LiteRuntime.RuntimeState.Idle)
                    await ValidationEnvironment.QuitRuntime();
                await ValidationWait.Until(() => !UnityEngine.Object.FindObjectsOfType<RectTransform>(true).Any(root => root.parent == null && root.name == "Canvas"),
                    "Restart fixture Canvas cleanup");
            }
            catch (Exception ex) { fixture.Errors.Add(ex); }

            UniTaskScheduler.UnobservedTaskException -= fixture.OnUnobserved;
            _restartFixture = null;
            Clean(() => UnityEngine.Object.DestroyImmediate(fixture.Camera));
            ProbeUI.Opening = null;
            foreach (var file in new[] { "a.ab", "b.ab", AppUtils.GetVersionFileName() })
                Clean(() => File.Delete(Path.Combine(fixture.ContentFolder, file)));
            foreach (var folder in new[] { fixture.ContentFolder, fixture.PlatformFolder, fixture.Scratch })
                Clean(() => { if (Directory.Exists(folder)) Directory.Delete(folder); });

            if (runtime.State == LiteRuntime.RuntimeState.Idle)
            {
                try
                {
                    runtime.Launcher.Settings = fixture.OriginalSetting;
                    runtime.Startup(runtime.Launcher);
                    await ValidationWait.Until(() => runtime.State == LiteRuntime.RuntimeState.Running, "Restore baseline Runtime after restart fixture");
                }
                catch (Exception ex) { fixture.Errors.Add(ex); }
            }

            if (fixture.Failure != null)
            {
                if (fixture.Errors.Count == 0) fixture.Failure.Throw();
                throw new AggregateException("Restart fixture failed; additional errors include cleanup failures.",
                    new[] { fixture.Failure.SourceException }.Concat(fixture.Errors));
            }
            if (fixture.Errors.Count == 1) ExceptionDispatchInfo.Capture(fixture.Errors[0]).Throw();
            if (fixture.Errors.Count > 1) throw new AggregateException("Restart fixture cleanup failed.", fixture.Errors);
        }
    }
}
