using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal static partial class CorePlayModeValidationRunner
    {
        private const string CancellationFailure = "InjectedValidation lifetime cancellation";

        private sealed class ShutdownFixture
        {
            internal readonly List<string> Events = new();
            internal readonly List<string> Initialized = new();
            internal readonly Dictionary<string, ShutdownProbe> Instances = new();
            internal readonly UniTaskCompletionSource EntryGate = new();
            internal readonly UniTaskCompletionSource SystemGate = new();
            internal UniTaskCompletionSource<bool> InitializationGate;
            internal string GatedInitialization = "system 2";
            internal Type EntryType = typeof(ShutdownEntry);
            internal string FailedInitialization;
            internal string FailedDisposal;
            internal bool ThrowOnInitialize;
            internal bool ThrowOnEntryCancellation;
            internal bool InTimerCallback;
            internal bool DisposalStartedInTimerCallback;
            internal int TicksAfterDispose;
            internal Action OnTick;
            internal Action<string, float> OnLateTick;
        }

        private static ShutdownFixture _shutdownFixture;
        private static LiteLauncherSettings _previousLauncherSettings;

        private abstract class ShutdownProbe
        {
            private readonly string _name;
            private readonly ShutdownFixture _fixture;
            private bool _disposed;
            internal int Disposals;
            internal int Ticks;
            internal CancellationToken StartupToken;

            protected ShutdownProbe(string name)
            {
                _name = name;
                _fixture = _shutdownFixture;
                _fixture.Instances.Add(name, this);
            }

            public async UniTask<bool> Initialize(CancellationToken ct = default)
            {
                StartupToken = ct;
                _fixture.Initialized.Add(_name);
                if (_name == "entry" && _fixture.ThrowOnEntryCancellation)
                {
                    ct.Register(static () => throw new InvalidOperationException(CancellationFailure));
                }
                if (_name == _fixture.FailedInitialization)
                {
                    if (_fixture.ThrowOnInitialize)
                        throw new InvalidOperationException("InjectedValidation runtime initialization");
                    return false;
                }
                if (_name == _fixture.GatedInitialization && _fixture.InitializationGate != null)
                    return await _fixture.InitializationGate.Task.AttachExternalCancellation(ct);
                return true;
            }

            public void Tick(float deltaTime)
            {
                Ticks++;
                if (_disposed) _fixture.TicksAfterDispose++;
                _fixture.OnTick?.Invoke();
            }

            public void LateTick(float deltaTime) => _fixture.OnLateTick?.Invoke(_name, deltaTime);

            public async UniTask DisposeAsync()
            {
                Disposals++;
                _fixture.DisposalStartedInTimerCallback |= _fixture.InTimerCallback;
                _fixture.Events.Add(_name + " start");
                if (_name == "entry") await _fixture.EntryGate.Task;
                if (_name == "system 2") await _fixture.SystemGate.Task;
                _disposed = true;
                if (_name == _fixture.FailedDisposal) throw new InvalidOperationException("InjectedValidation partial system disposal: " + _name);
                _fixture.Events.Add(_name + " end");
            }
        }

        private sealed class ShutdownSystemOne : ShutdownProbe, ISystem, ITick, ILateTick
        {
            public ShutdownSystemOne() : base("system 1") { }
        }

        private sealed class ShutdownSystemTwo : ShutdownProbe, ISystem, ITick, ILateTick
        {
            public ShutdownSystemTwo() : base("system 2") { }
        }

        private sealed class ShutdownEntry : ShutdownProbe, IGameEntry, ITick
        {
            public ShutdownEntry() : base("entry") { }
        }

        private sealed class EntryWithoutTick : ShutdownProbe, IGameEntry, ILateTick
        {
            public EntryWithoutTick() : base("entry") { }
        }

        private sealed class SystemWithoutTick : ShutdownProbe, ISystem, ILateTick
        {
            public SystemWithoutTick() : base("system 1") { }
        }

        private static async UniTask BeginShutdownFixture(ShutdownFixture fixture, Type firstSystemType = null)
        {
            var runtime = LiteRuntime.Instance;
            await ValidationEnvironment.QuitRuntime();

            _shutdownFixture = fixture;
            _previousLauncherSettings = runtime.Launcher.Settings;
            var setting = new LiteLauncherSettings();
            setting.SystemList.Add(new LiteSystemEntry { AssemblyQualifiedName = (firstSystemType ?? typeof(ShutdownSystemOne)).AssemblyQualifiedName });
            setting.SystemList.Add(new LiteSystemEntry { AssemblyQualifiedName = typeof(ShutdownSystemTwo).AssemblyQualifiedName });
            setting.GameEntry = fixture.EntryType.AssemblyQualifiedName;
            runtime.Launcher.Settings = setting;
            runtime.Startup(runtime.Launcher);
        }

        private static UniTask DriveRuntimeUntil(Func<bool> condition, string operation)
            => ValidationWait.DriveUntil(condition, operation, () => LiteRuntime.Instance.Tick(0f), 10f);

        private static async UniTask FinishShutdownFixture(ShutdownFixture fixture)
        {
            try
            {
                fixture.InitializationGate?.TrySetResult(true);
                fixture.EntryGate.TrySetResult();
                fixture.SystemGate.TrySetResult();

                await ValidationEnvironment.QuitRuntime();
            }
            finally
            {
                LiteRuntime.Instance.Launcher.Settings = _previousLauncherSettings;
                _shutdownFixture = null;
            }
        }

        [Serializable]
        private sealed class TimeoutSetting : ISystemSetting
        {
            public BuildValue<int> Timeout;
        }

        private class EndpointProbe : ISystem, ISystemSettingProvider<TimeoutSetting>
        {
            public TimeoutSetting Setting { get; set; }
            public int Timeout { get; private set; }

            public UniTask<bool> Initialize(CancellationToken ct = default)
            {
                Timeout = Setting.Timeout.Resolve(LiteRuntime.Setting.Environment);
                return UniTask.FromResult(true);
            }

            public UniTask DisposeAsync() => UniTask.CompletedTask;
        }

        private sealed class OtherEndpointProbe : EndpointProbe { }

        private const string LogProbePrefix = "[Validation Log] ";

        private static async UniTask RuntimeSettingsProfiles()
        {
            var runtime = LiteRuntime.Instance;
            var launcher = runtime.Launcher;
            var originalSettings = launcher.Settings;
            var originalPreview = launcher.EditorPreview;
            var authored = new LiteLauncherSettings();
            var startupOrder = new List<string>();
            var logs = new List<(LogType Type, string Text)>();
            void RecordLog(string message, string stack, LogType type)
            {
                const string prefix = "Initialize ";
                if (type == LogType.Log && message.StartsWith(prefix, StringComparison.Ordinal))
                    startupOrder.Add(message.Substring(prefix.Length));
                if (message.Contains(LogProbePrefix, StringComparison.Ordinal))
                    logs.Add((type, type == LogType.Exception ? message + "\n" + stack : message));
            }
            static void WriteLogs()
            {
                LLog.Info(LogProbePrefix + "{0}", "info");
                LLog.Warning(LogProbePrefix + "warning");
                LLog.Error(LogProbePrefix + "error");
                LLog.Exception(new InvalidOperationException(LogProbePrefix + "exception"));
                LLog.Exception(new InvalidOperationException(LogProbePrefix + "original cause"), LogProbePrefix + "{0}", "exception context");
            }
            static ISystem[] RegisteredSystems() => new ISystem[]
            {
                LiteRuntime.Event, LiteRuntime.Timer, LiteRuntime.Task, LiteRuntime.Asset,
                LiteRuntime.ObjectPool, LiteRuntime.Action, LiteRuntime.Get<EndpointProbe>(), LiteRuntime.Get<OtherEndpointProbe>()
            };
            Application.logMessageReceived += RecordLog;
            try
            {
                await ValidationEnvironment.QuitRuntime();
                launcher.Settings = authored;
                authored.Task.ConcurrencyLimit = 9;
                authored.Log.ShowLogViewer = true;
                authored.Asset.BundleModeByBuild = new BuildValue<BundleLoadMode>(BundleLoadMode.Simulate);
                authored.Asset.BundleRemoteUriByBuild = new BuildValue<string>("https://release.example/", "https://dev.example/");
                const LogLevel releaseLevels = LogLevel.Warn | LogLevel.Fatal;
                authored.Log.LevelsByBuild = new BuildValue<LogLevel>(releaseLevels, LogLevel.All);
                var ui = new UISystemSetting { ResolutionWidth = 1600 };
                authored.SystemList.Add(new LiteSystemEntry { Disabled = true, AssemblyQualifiedName = typeof(UISystem).AssemblyQualifiedName, Setting = ui });
                authored.SystemList.Add(new LiteSystemEntry
                {
                    AssemblyQualifiedName = typeof(EndpointProbe).AssemblyQualifiedName,
                    Setting = new TimeoutSetting { Timeout = new BuildValue<int>(15, 0) }
                });
                authored.SystemList.Add(new LiteSystemEntry
                {
                    AssemblyQualifiedName = typeof(OtherEndpointProbe).AssemblyQualifiedName,
                    Setting = new TimeoutSetting { Timeout = new BuildValue<int>(60) }
                });
                authored.SystemList.Add(new LiteSystemEntry { AssemblyQualifiedName = typeof(TaskSystem).AssemblyQualifiedName });
                authored.SystemList.Add(new LiteSystemEntry { AssemblyQualifiedName = typeof(EndpointProbe).AssemblyQualifiedName });
                using (var inspector = new SerializedObject(launcher))
                {
                    var timeout = inspector.FindProperty("Settings.SystemList").GetArrayElementAtIndex(1)
                        .FindPropertyRelative(nameof(LiteSystemEntry.Setting)).FindPropertyRelative(nameof(TimeoutSetting.Timeout));
                    Check(BuildValueDrawer.ValueFor(timeout, LiteBuildProfile.Development, out var editable).intValue == 0 && editable,
                        "An enabled Addon override exposes its own Development value in the Inspector.");
                }
                launcher.EditorPreview = LiteBuildProfile.Release;
                var release = launcher.CreateRuntimeSetting();
                Check(release.Asset.BundleRemoteUri == "https://release.example/" && release.Log.Levels == releaseLevels,
                    "Release preview takes the release value even with a Development override.");
                launcher.EditorPreview = LiteBuildProfile.Development;
                runtime.Startup(launcher);
                var development = LiteRuntime.Setting;
                // Asset initialization is pending. The active startup already captured this registration.
                development.SystemList.RemoveAt(2);
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Development settings startup");
                var firstViewer = GameObject.Find("IngameDebugConsole(Clone)");
                Check(firstViewer != null, "Startup creates the configured log viewer.");
                var firstSystems = RegisteredSystems();
                Check(firstSystems.All(s => s != null) && startupOrder.SequenceEqual(
                    firstSystems.Select(s => s.GetType().AssemblyQualifiedName).Prepend(typeof(LogSystem).AssemblyQualifiedName)),
                    "Startup creates all seven built-ins in order, then the enabled extensions from the original list, skipping duplicate types.");
                Check(development.Environment == LiteBuildProfile.Development && development.Task.ConcurrencyLimit == 9 &&
                    development.Asset.BundleRemoteUri == "https://dev.example/",
                    "Development startup combines shared parameters and its CDN.");
                WriteLogs();
                Check(logs.Count == 5 && logs[0] == (LogType.Log, LogProbePrefix + "info") &&
                    logs[1] == (LogType.Warning, LogProbePrefix + "warning") && logs[2] == (LogType.Error, LogProbePrefix + "error") &&
                    logs[3].Type == LogType.Exception && logs[3].Text.Contains(LogProbePrefix + "exception") &&
                    logs[4].Type == LogType.Exception && logs[4].Text.Contains(LogProbePrefix + "original cause") &&
                    logs[4].Text.Contains(LogProbePrefix + "exception context"),
                    "Development emits formatted messages and one Unity Exception entry per call with its cause and context.");
                development.Task.ConcurrencyLimit = 1;
                Check(LiteRuntime.Get<UISystem>() == null && LiteRuntime.Get<EndpointProbe>().Timeout == 0 &&
                    LiteRuntime.Get<OtherEndpointProbe>().Timeout == 60,
                    "Systems using the same settings type receive their own row. An explicit zero overrides; an unchecked field inherits.");
                ((UISystemSetting)development.SystemList[0].Setting).ResolutionWidth = 640;
                development.Asset.BundleDownloadRetry.MaxRetries = 0;
                development.Asset.BundleRemoteUri = "https://runtime.example/";

                launcher.EditorPreview = LiteBuildProfile.Release;
                startupOrder.Clear();
                logs.Clear();
                launcher.enabled = true;
                try
                {
                    runtime.Restart();
                    await UniTask.WaitUntil(() => runtime.State == LiteRuntime.RuntimeState.Running && LiteRuntime.Setting != development)
                        .Timeout(TimeSpan.FromSeconds(10));
                }
                finally { launcher.enabled = false; }
                await UniTask.NextFrame();
                var viewers = UnityEngine.Object.FindObjectsOfType<Canvas>(true).Where(canvas => canvas.name == "IngameDebugConsole(Clone)").ToArray();
                Check(firstViewer == null && viewers.Length == 1 && viewers[0].gameObject.activeInHierarchy,
                    $"Restart replaces the log viewer (enabled={LiteRuntime.Setting.Log.ShowLogViewer}, previous alive={firstViewer != null}, consoles={viewers.Length}).");
                var current = LiteRuntime.Setting;
                WriteLogs();
                Check(current.Environment == LiteBuildProfile.Release && !LiteRuntime.IsDebugMode &&
                    current.Asset.BundleRemoteUri == "https://release.example/",
                    "Release restart applies the new environment and CDN.");
                Check(startupOrder.Count == 0 && logs.Count == 3 && logs[0] == (LogType.Warning, LogProbePrefix + "warning") &&
                    logs[1].Type == LogType.Exception && logs[2].Type == LogType.Exception,
                    "Release restart filters startup Info and the Error probe while emitting the Warning and both Fatal probes.");
                Check(RegisteredSystems().All(s => s != null && !firstSystems.Contains(s)),
                    "Restart publishes fresh instances of the public built-ins and enabled extensions.");
                Check(LiteRuntime.Get<EndpointProbe>().Timeout == 15 && LiteRuntime.Get<OtherEndpointProbe>().Timeout == 60,
                    "Restart resolves each registration against Release.");
                Check(current.Task.ConcurrencyLimit == 9 && ((UISystemSetting)current.SystemList[0].Setting).ResolutionWidth == 1600 &&
                    current.Asset.BundleDownloadRetry.MaxRetries > 0 && authored.Asset.BundleRemoteUriByBuild.Development == "https://dev.example/" &&
                    ui.ResolutionWidth == 1600,
                    "Runtime changes to profile, shared, nested retry and managed-reference Addon data do not write back to scene settings or leak across restart.");

                await ValidationEnvironment.QuitRuntime();
                logs.Clear();
                LLog.Info(LogProbePrefix + "idle");
                Check(logs.Count == 1 && logs[0] == (LogType.Log, LogProbePrefix + "idle"),
                    "Logging outside an active Runtime does not inherit the ended profile's filters.");

                authored.Log.LevelsByBuild.Release = LogLevel.None;
                startupOrder.Clear();
                logs.Clear();
                runtime.Startup(launcher);
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Startup with framework logs disabled");
                WriteLogs();
                Debug.Log(LogProbePrefix + "Unity");
                Check(startupOrder.Count == 0 && logs.Count == 1 && logs[0] == (LogType.Log, LogProbePrefix + "Unity"),
                    "None suppresses all LLog output from startup onward and leaves direct Unity logging available.");
            }
            finally
            {
                Application.logMessageReceived -= RecordLog;
                await ValidationEnvironment.QuitRuntime();
                launcher.Settings = originalSettings;
                launcher.EditorPreview = originalPreview;
            }
        }

        private static async UniTask RuntimeLateTick()
        {
            var runtime = LiteRuntime.Instance;
            var calls = new List<(string, float)>();
            var fixture = new ShutdownFixture
            {
                EntryType = typeof(EntryWithoutTick),
                GatedInitialization = "entry",
                InitializationGate = new UniTaskCompletionSource<bool>(),
                OnLateTick = (name, dt) => calls.Add((name, dt))
            };
            try
            {
                await BeginShutdownFixture(fixture, typeof(SystemWithoutTick));
                await DriveRuntimeUntil(() => fixture.Initialized.Contains("entry"), "Pending late-tick entry");
                runtime.Tick(1f);
                runtime.LateTick();
                Check(calls.Count == 0, "Published systems receive no late updates while the entry is initializing.");
                fixture.InitializationGate.TrySetResult(true);
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Late-tick startup");

                LiteRuntime.Setting.Common.TimeScale = 0.5f;
                runtime.Tick(0.25f);
                LiteRuntime.Setting.Common.TimeScale = 1f;
                runtime.LateTick();
                runtime.LateTick();
                Check(calls.SequenceEqual(new[] { ("entry", 0.125f), ("system 1", 0.125f), ("system 2", 0.125f) }) &&
                    fixture.Instances["entry"].Ticks == 0 && fixture.Instances["system 1"].Ticks == 0,
                    "Late-only entry and system callbacks run once in entry-first, registration order using the Update delta.");

                calls.Clear();
                runtime.Tick(0f);
                runtime.IsPause = true;
                runtime.LateTick();
                runtime.Tick(1f);
                runtime.IsPause = false;
                runtime.LateTick();
                Check(calls.Count == 0, "Pausing between phases or resuming after a skipped Update dispatches no late updates.");

                fixture.OnLateTick = (name, dt) =>
                {
                    calls.Add((name, dt));
                    if (name == "system 1") runtime.IsPause = true;
                };
                runtime.Tick(0.25f);
                runtime.LateTick();
                runtime.Tick(0.25f);
                runtime.LateTick();
                Check(runtime.IsPause &&
                    calls.SequenceEqual(new[] { ("entry", 0.25f), ("system 1", 0.25f) }),
                    "Pausing inside a late system stops the current traversal and subsequent late updates.");

                await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);
                var phases = new List<(string, int)>();
                fixture.OnTick = () => phases.Add(("update", Time.frameCount));
                fixture.OnLateTick = (name, _) => phases.Add((name, Time.frameCount));
                runtime.IsPause = false;
                runtime.Launcher.enabled = true;
                await UniTask.NextFrame(PlayerLoopTiming.LastPostLateUpdate);
                var frame = Time.frameCount;
                Check(phases.SequenceEqual(new[] { ("update", frame), ("entry", frame), ("system 1", frame), ("system 2", frame) }),
                    "The Launcher drives Update and ordered late callbacks in the same Unity frame.");
            }
            finally
            {
                runtime.Launcher.enabled = false;
                await FinishShutdownFixture(fixture);
            }
        }

        private static async UniTask RuntimeFrameErrors()
        {
            var runtime = LiteRuntime.Instance;
            foreach (var phase in new[] { "Update", "LateUpdate", "Starting" })
            {
                var fixture = new ShutdownFixture { GatedInitialization = "entry" };
                if (phase == "Starting")
                {
                    fixture.InitializationGate = new UniTaskCompletionSource<bool>();
                    fixture.ThrowOnEntryCancellation = true;
                }
                fixture.EntryGate.TrySetResult();
                fixture.SystemGate.TrySetResult();
                try
                {
                    await BeginShutdownFixture(fixture);
                    await DriveRuntimeUntil(() => fixture.Initialized.Contains("entry"), "Frame error fixture startup");
                    LiteRuntime.Setting.Log.Levels = LogLevel.None;
                    LiteRuntime.Setting.Common.ThrowException = phase == "LateUpdate";
                    var message = "InjectedValidation frame error in " + phase;
                    void ThrowFrameError() => throw new InvalidOperationException(message);
                    if (phase == "LateUpdate") fixture.OnLateTick = (_, _) => ThrowFrameError();
                    else fixture.OnTick = ThrowFrameError;

                    runtime.Launcher.enabled = true;
                    await UniTask.WaitUntil(() => runtime.State == LiteRuntime.RuntimeState.Error)
                        .Timeout(TimeSpan.FromSeconds(5));
                    var ticks = fixture.Instances["system 1"].Ticks;
                    runtime.Restart();
                    await UniTask.NextFrame();
                    await UniTask.NextFrame();
                    Check(runtime.State == LiteRuntime.RuntimeState.Error && fixture.Instances["system 1"].Ticks == ticks &&
                        _current.evidence.Count(line => line.Contains(message)) == 1,
                        phase + " logs the first exception once with logs disabled and stops dispatching frames.");
                    if (phase == "Starting")
                    {
                        await UniTask.WaitUntil(() => LiteRuntime.Setting == null).Timeout(TimeSpan.FromSeconds(5));
                        Check(_current.evidence.Any(line => line.Contains(CancellationFailure)),
                            "The cancellation callback exception is visible even with framework logs disabled.");
                        Check(fixture.Instances["entry"].StartupToken.IsCancellationRequested &&
                            fixture.Instances.Values.All(probe => probe.Disposals == 1),
                            "A frame fault cancels the pending startup and releases its systems without returning to Running.");
                    }
                }
                finally
                {
                    runtime.Launcher.enabled = false;
                    await FinishShutdownFixture(fixture);
                }
            }
        }

        private static async UniTask RuntimeShutdownOrder()
        {
            var fixture = new ShutdownFixture { EntryType = typeof(EntryWithoutTick) };
            try
            {
                await BeginShutdownFixture(fixture);
                await DriveRuntimeUntil(() => LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Running, "Probe startup");
                Check(fixture.Initialized.SequenceEqual(new[] { "system 1", "system 2", "entry" }) &&
                    LiteRuntime.Get<ShutdownSystemOne>() != null && LiteRuntime.Get<ShutdownSystemTwo>() != null,
                    "Probes initialize through Runtime configuration and publish their systems.");
                LiteRuntime.Instance.Tick(0f);
                Check(fixture.Instances["system 2"].Ticks > 0 && fixture.Instances["entry"].Ticks == 0,
                    "An entry without ITick runs its lifecycle while only the systems receive updates.");

                LiteRuntime.Instance.OnApplicationQuit();
                await DriveRuntimeUntil(() => fixture.Events.Count > 0, "Entry disposal");
                Check(fixture.Events.SequenceEqual(new[] { "entry start" }) && LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Stopping,
                    "Runtime shutdown waits for asynchronous entry disposal before starting later cleanup.");
                await UniTask.NextFrame();
                Check(fixture.Events.SequenceEqual(new[] { "entry start" }) && LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Stopping,
                    "The pending entry continues to hold shutdown across a player loop.");

                LiteRuntime.Instance.IsPause = true;
                LiteRuntime.Setting.Common.TimeScale = 0f;
                LiteRuntime.Timer.NextFrame(() =>
                {
                    fixture.InTimerCallback = true;
                    try { fixture.EntryGate.TrySetResult(); }
                    finally { fixture.InTimerCallback = false; }
                });
                LiteRuntime.Instance.Tick(0f);
                Check(fixture.Events.SequenceEqual(new[] { "entry start", "entry end" }),
                    "Paused shutdown still drives Timer, but does not start the next disposal inside its callback.");

                await DriveRuntimeUntil(() => fixture.Events.Contains("system 2 start"), "First system disposal");
                Check(fixture.Events.SequenceEqual(new[] { "entry start", "entry end", "system 2 start" }) && LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Stopping,
                    "The entry finishes before reverse-order system disposal begins.");
                await UniTask.NextFrame();
                Check(fixture.Events.Count == 3 && LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Stopping,
                    "The pending system holds shutdown across a player loop.");

                LiteRuntime.Timer.NextFrame(() =>
                {
                    fixture.InTimerCallback = true;
                    try { fixture.SystemGate.TrySetResult(); }
                    finally { fixture.InTimerCallback = false; }
                });
                LiteRuntime.Instance.Tick(0f);
                Check(fixture.Events.Count == 4 && LiteRuntime.Get<ShutdownSystemTwo>() == null &&
                    !fixture.DisposalStartedInTimerCallback && fixture.TicksAfterDispose == 0,
                    "A disposed system is unpublished and skipped by the remaining Tick before the next system is released.");
            }
            finally
            {
                await FinishShutdownFixture(fixture);
            }

            Check(fixture.Events.SequenceEqual(new[] { "entry start", "entry end", "system 2 start", "system 2 end", "system 1 start", "system 1 end" }) &&
                LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Idle,
                "Shutdown finishes the remaining systems in reverse order before returning to Idle.");
            Check(fixture.Instances.Values.All(probe => probe.Disposals == 1) && fixture.TicksAfterDispose == 0,
                "Every probe is disposed exactly once and no released probe is ticked.");
        }

        private static async UniTask RuntimeInitializationReturnsFalse()
        {
            var fixture = new ShutdownFixture { FailedInitialization = "system 2" };
            try
            {
                await BeginShutdownFixture(fixture);
                await DriveRuntimeUntil(() => fixture.Events.Contains("system 2 start"), "Failed system rollback");
                Check(fixture.Initialized.SequenceEqual(new[] { "system 1", "system 2" }) && fixture.Instances.Count == 2,
                    "A false system initialization prevents entry construction.");
                LiteRuntime.Instance.OnApplicationQuit();
                fixture.SystemGate.TrySetResult();
                await DriveRuntimeUntil(() => LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Idle, "Quit during startup rollback");
                Check(fixture.Events.SequenceEqual(new[] { "system 2 start", "system 2 end", "system 1 start", "system 1 end" }) &&
                    fixture.Instances.Values.All(probe => probe.Disposals == 1),
                    "Quitting during rollback releases the unpublished system and its dependencies exactly once.");
                Check(LiteRuntime.Get<ShutdownSystemOne>() == null && LiteRuntime.Get<ShutdownSystemTwo>() == null,
                    "Failed initialization leaves no published probe system after cleanup.");
            }
            finally { await FinishShutdownFixture(fixture); }
        }

        private static async UniTask RuntimeInitializationThrows()
        {
            var fixture = new ShutdownFixture { FailedInitialization = "entry", ThrowOnInitialize = true, ThrowOnEntryCancellation = true };
            fixture.EntryGate.TrySetResult();
            fixture.SystemGate.TrySetResult();
            var startupErrors = 0;
            void OnError(FrameworkErrorCode code, string message)
            {
                if (code == FrameworkErrorCode.Startup) startupErrors++;
            }
            LiteRuntime.OnFrameworkError += OnError;
            try
            {
                await BeginShutdownFixture(fixture);
                await DriveRuntimeUntil(() => LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Error, "Throwing initialization cleanup");
                Check(startupErrors == 1 && _current.evidence.Any(line => line.Contains(CancellationFailure)),
                    "A throwing cancellation callback is logged and the startup error is still reported once.");
                Check(fixture.Initialized.SequenceEqual(new[] { "system 1", "system 2", "entry" }),
                    "The throwing entry is created through the real initialization path.");
                Check(fixture.Events.SequenceEqual(new[] { "entry start", "entry end", "system 2 start", "system 2 end", "system 1 start", "system 1 end" }),
                    "The failed entry is cleaned before its systems are disposed in reverse order.");
                Check(fixture.Instances.Values.All(probe => probe.Disposals == 1),
                    "Initialization exceptions do not omit or duplicate disposal.");
            }
            finally
            {
                LiteRuntime.OnFrameworkError -= OnError;
                await FinishShutdownFixture(fixture);
            }
        }

        private static async UniTask RuntimeShutdownDuringInitialization()
        {
            foreach (var target in new[] { "system 2", "entry" })
            {
                var fixture = new ShutdownFixture { GatedInitialization = target, InitializationGate = new UniTaskCompletionSource<bool>() };
                var pendingSystem = target == "system 2";
                try
                {
                    await BeginShutdownFixture(fixture);
                    await DriveRuntimeUntil(() => fixture.Initialized.Contains(target), "Pending initialization: " + target);
                    var publishedSecond = pendingSystem ? null : fixture.Instances["system 2"];
                    Check(LiteRuntime.Instance.State == LiteRuntime.RuntimeState.Starting &&
                        ReferenceEquals(LiteRuntime.Get<ShutdownSystemTwo>(), publishedSecond),
                        "Only fully initialized systems are published while waiting for " + target);

                    LiteRuntime.Instance.OnApplicationQuit();
                    await DriveRuntimeUntil(() => fixture.Events.Contains(target + " start"), "Quit during initialization: " + target);
                    Check(fixture.Instances[target].StartupToken.IsCancellationRequested && !fixture.InitializationGate.Task.Status.IsCompleted() &&
                        fixture.Events.SequenceEqual(new[] { target + " start" }) && LiteRuntime.Get<ShutdownSystemOne>() != null &&
                        ReferenceEquals(LiteRuntime.Get<ShutdownSystemTwo>(), publishedSecond),
                        "Quit cancels " + target + " and leaves its published dependencies available during disposal.");
                }
                finally { await FinishShutdownFixture(fixture); }

                var expected = pendingSystem
                    ? new[] { "system 2 start", "system 2 end", "system 1 start", "system 1 end" }
                    : new[] { "entry start", "entry end", "system 2 start", "system 2 end", "system 1 start", "system 1 end" };
                Check(fixture.Events.SequenceEqual(expected) && fixture.Instances.Values.All(probe => probe.Disposals == 1) &&
                    (pendingSystem ? !fixture.Instances.ContainsKey("entry") : fixture.Instances["entry"].Ticks == 0),
                    "Quit while initializing " + target + " releases each owner once in reverse order without running the entry.");
            }
        }

        private static async UniTask RuntimeRestartStates()
        {
            var runtime = LiteRuntime.Instance;
            await ValidationEnvironment.QuitRuntime();
            runtime.Restart();
            Check(runtime.State == LiteRuntime.RuntimeState.Idle, "Restart in Idle is ignored.");

            foreach (var target in new[] { "system 2", "entry" })
            {
                var fixture = new ShutdownFixture
                {
                    InitializationGate = new UniTaskCompletionSource<bool>(),
                    GatedInitialization = target
                };
                try
                {
                    await BeginShutdownFixture(fixture);
                    await DriveRuntimeUntil(() => fixture.Initialized.Contains(target), "Gated initialization: " + target);
                    runtime.Restart();
                    LiteRuntime.Setting.Common.AutoRestartInBackground = true;
                    LiteRuntime.Setting.Common.BackgroundLimitTime = 0f;
                    runtime.OnEnterBackground();
                    runtime.OnEnterForeground();
                    runtime.Tick(0f);
                    Check(runtime.State == LiteRuntime.RuntimeState.Starting && runtime.IsFocus && !runtime.IsPause && fixture.Events.Count == 0,
                        "An overdue foreground return during startup does not request Restart.");
                    LiteRuntime.Timer.NextFrame(() => fixture.InitializationGate.TrySetResult(true));
                    runtime.Tick(0f);
                    var published = LiteRuntime.Get<ShutdownSystemTwo>();
                    if (target == "system 2")
                    {
                        Check(published != null && published.Ticks == 0,
                            "Initialization resumed by Timer publishes the system immediately without ticking it in the current traversal.");
                    }
                    await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Startup after an ignored restart");
                    runtime.Tick(0f);
                    Check(published.Ticks > 0 && runtime.State == LiteRuntime.RuntimeState.Running && fixture.Events.Count == 0,
                        "The published system is updated on the next Tick. A ignored initialization request does not turn into a delayed restart.");
                }
                finally { await FinishShutdownFixture(fixture); }
            }

            var quitting = new ShutdownFixture();
            var replacement = new ShutdownFixture();
            quitting.EntryGate.TrySetResult();
            try
            {
                await BeginShutdownFixture(quitting);
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Quit during restart setup");
                _shutdownFixture = replacement;
                runtime.Restart();
                await DriveRuntimeUntil(() => quitting.Events.Contains("system 2 start"), "Restart waits for system disposal");
                runtime.OnApplicationQuit();
                quitting.SystemGate.TrySetResult();
                await DriveRuntimeUntil(() => runtime.State != LiteRuntime.RuntimeState.Stopping, "Quit finishes pending shutdown");
                Check(runtime.State == LiteRuntime.RuntimeState.Idle && replacement.Instances.Count == 0 &&
                    quitting.Instances.Values.All(probe => probe.Disposals == 1),
                    "Quit during restart disposes the old generation once and suppresses replacement startup.");
            }
            finally
            {
                quitting.SystemGate.TrySetResult();
                await FinishShutdownFixture(replacement);
            }
        }

        private static async UniTask RuntimeRestartRequests()
        {
            var runtime = LiteRuntime.Instance;
            var previous = new ShutdownFixture { ThrowOnEntryCancellation = true };
            var replacement = new ShutdownFixture();
            replacement.EntryGate.TrySetResult();
            replacement.SystemGate.TrySetResult();
            var finalGeneration = replacement;
            try
            {
                await BeginShutdownFixture(previous);
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Restart request startup");
                var oldSystem = LiteRuntime.Get<ShutdownSystemTwo>();
                var callbackTask = LiteRuntime.Task.AddTask(_ => { });
                await DriveRuntimeUntil(() => callbackTask.State == TaskState.Running, "Callback task before restart");
                var constructedAtCompletion = callbackTask.WaitForCompletionAsync().ContinueWith(() => replacement.Instances.Count);
                _shutdownFixture = replacement;
                runtime.Restart();
                runtime.Restart();
                runtime.Tick(0f);
                await DriveRuntimeUntil(() => previous.Events.Contains("entry start"), "Restart entry gate");
                Check(_current.evidence.Any(line => line.Contains(CancellationFailure)),
                    "Restart logs the cancellation callback exception and proceeds to entry disposal.");
                Check(runtime.State == LiteRuntime.RuntimeState.Stopping && replacement.Instances.Count == 0,
                    "Repeated Running requests start one shutdown and do not initialize replacements before disposal finishes.");

                runtime.IsPause = true;
                LiteRuntime.Setting.Common.TimeScale = 0f;
                var timerFired = false;
                LiteRuntime.Timer.NextFrame(() => { timerFired = true; previous.EntryGate.TrySetResult(); });
                runtime.Restart();
                runtime.Restart();
                runtime.Tick(0f);
                Check(timerFired && previous.Events.Contains("entry end"),
                    "Ignored closing requests do not skip the Tick that completes cleanup, even while paused.");
                await DriveRuntimeUntil(() => previous.Events.Contains("system 2 start"), "Restart system gate");
                runtime.Restart();
                LiteRuntime.Timer.NextFrame(() => previous.SystemGate.TrySetResult());
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Replacement startup");
                Check(callbackTask.State == TaskState.Cancelled && constructedAtCompletion.Status == UniTaskStatus.Succeeded &&
                    await constructedAtCompletion == 0, "The old task waiter resumes before the replacement probes are constructed.");
                for (var i = 0; i < 3; i++) { runtime.Tick(0f); await UniTask.NextFrame(); }
                Check(previous.Instances.Values.All(probe => probe.Disposals == 1) && replacement.Instances.Count == 3 &&
                    replacement.Events.Count == 0 && !ReferenceEquals(oldSystem, LiteRuntime.Get<ShutdownSystemTwo>()),
                    "Exactly one replacement generation remains Running with no second queued shutdown.");

                var foregroundReplacement = new ShutdownFixture();
                foregroundReplacement.EntryGate.TrySetResult();
                foregroundReplacement.SystemGate.TrySetResult();
                finalGeneration = foregroundReplacement;
                _shutdownFixture = foregroundReplacement;
                var foregroundSystem = LiteRuntime.Get<ShutdownSystemTwo>();
                LiteRuntime.Setting.Common.AutoRestartInBackground = true;
                LiteRuntime.Setting.Common.BackgroundLimitTime = 0f;
                runtime.OnEnterBackground();
                runtime.OnEnterForeground();
                runtime.Tick(0f);
                Check(runtime.State == LiteRuntime.RuntimeState.Stopping,
                    "An overdue foreground return while Running requests the normal restart path.");
                await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Foreground replacement startup");
                Check(!ReferenceEquals(foregroundSystem, LiteRuntime.Get<ShutdownSystemTwo>()) &&
                    replacement.Instances.Values.All(probe => probe.Disposals == 1) && foregroundReplacement.Instances.Count == 3,
                    "Foreground restart disposes the previous generation once and initializes a working replacement.");
            }
            finally
            {
                previous.EntryGate.TrySetResult();
                previous.SystemGate.TrySetResult();
                await DriveRuntimeUntil(() => runtime.State != LiteRuntime.RuntimeState.Stopping, "Pending restart completion");
                await FinishShutdownFixture(finalGeneration);
            }
        }

        private static async UniTask RuntimeShutdownFailure()
        {
            var runtime = LiteRuntime.Instance;
            foreach (var failure in new[] { "system 2", "entry" })
            {
                var fixture = new ShutdownFixture { FailedDisposal = failure };
                fixture.EntryGate.TrySetResult();
                fixture.SystemGate.TrySetResult();
                try
                {
                    await BeginShutdownFixture(fixture);
                    await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Running, "Startup after prior cleanup");
                    if (failure == "entry")
                    {
                        await ValidationEnvironment.QuitRuntime();
                    }
                    else
                    {
                        runtime.Restart();
                        await DriveRuntimeUntil(() => runtime.State == LiteRuntime.RuntimeState.Idle, "Failed restart finishes cleanup");
                    }

                    Check(_current.evidence.Any(line => line.Contains("InjectedValidation partial system disposal: " + failure)) &&
                        runtime.State == LiteRuntime.RuntimeState.Idle && fixture.Instances.Values.All(probe => probe.Disposals == 1) &&
                        LiteRuntime.Get<ShutdownSystemTwo>() == null && LiteRuntime.Asset == null && LiteRuntime.Task == null,
                        $"A failing {failure} is logged, remaining systems are released, and Runtime returns to Idle.");
                }
                finally { await FinishShutdownFixture(fixture); }
            }
        }
    }
}
