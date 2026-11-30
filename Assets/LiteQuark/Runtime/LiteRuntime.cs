using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace LiteQuark.Runtime
{
    public sealed partial class LiteRuntime : Singleton<LiteRuntime>
    {
        internal enum RuntimeState : byte
        {
            Idle,
            Starting,
            Running,
            Stopping,
            Error,
        }

        public static event System.Action<FrameworkErrorCode, string> OnFrameworkError;

        public static bool IsDebugMode => Setting?.Environment == LiteBuildProfile.Development;

        public bool IsPause { get; set; }
        public bool IsFocus { get; private set; }
        public bool CanLateTick => _state == RuntimeState.Running && !IsPause;

        public LiteLauncher Launcher { get; private set; }

        private LiteSetting _setting = null;
        private IGameEntry _gameEntry;
        private int _lateTickFrame = -1;
        private float _enterBackgroundTime = 0.0f;
        private bool _restartRequested;
        private bool _quitRequested;
        private CancellationTokenSource _lifetime;
        private UniTaskCompletionSource _stopRunning;

        private RuntimeState _state = RuntimeState.Idle;
        internal RuntimeState State => _state;

        private LiteRuntime()
        {
        }

        internal void Startup(LiteLauncher launcher)
        {
            if (_state != RuntimeState.Idle)
            {
                throw new System.InvalidOperationException($"Cannot startup runtime in state {_state}.");
            }

            IsPause = false;
            IsFocus = true;
            Launcher = launcher;
            _lateTickFrame = -1;
            _enterBackgroundTime = 0.0f;
            _restartRequested = false;
            _quitRequested = false;
            _state = RuntimeState.Starting;
            RunAsync().Forget();
        }

        private async UniTask RunAsync()
        {
            using var lifetime = new CancellationTokenSource();
            _lifetime = lifetime;

            var ready = await InitializeAsync(lifetime.Token);
            if (ready && !lifetime.IsCancellationRequested)
            {
                _state = RuntimeState.Running;
                _stopRunning = new UniTaskCompletionSource();
                await _stopRunning.Task;
            }
            else
            {
                if (!lifetime.IsCancellationRequested)
                {
                    _state = RuntimeState.Stopping;
                    CancelLifetime();
                    LiteUtils.SafeInvoke(OnFrameworkError, FrameworkErrorCode.Startup, "Runtime startup failed");
                }
                // A failed startup can resume inside a Task tick. Quit starts releasing immediately.
                if (!_quitRequested)
                {
                    await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate);
                }
            }

            var released = true;
            if (_gameEntry != null)
            {
                released = await FinishAtFrameBoundary(TryDisposeAsync(_gameEntry));
                _gameEntry = null;
            }
            released &= await SystemCenter.Instance.DisposeAsync();

            _lifetime = null;
            _stopRunning = null;
            _setting = null;
            _state = !_quitRequested && (!ready || _state == RuntimeState.Error)
                ? RuntimeState.Error : RuntimeState.Idle;
            if (_restartRequested && released && _state == RuntimeState.Idle)
            {
                Startup(Launcher);
            }
        }

        private async UniTask<bool> InitializeAsync(CancellationToken ct)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                _setting = Launcher.CreateRuntimeSetting();
                Application.targetFrameRate = _setting.Common.TargetFrameRate;
                Input.multiTouchEnabled = _setting.Common.MultiTouch;
                Screen.sleepTimeout = SleepTimeout.NeverSleep;
                Random.InitState((int)System.DateTime.Now.Ticks);

                if (!await SystemCenter.Instance.InitializeSystem(ct))
                {
                    return false;
                }
                LLog.Info("Runtime: InitSystem duration {0}s", watch.Elapsed.TotalSeconds);
                Get<LogSystem>().OpenViewer();
                if (string.IsNullOrWhiteSpace(_setting.GameEntry))
                {
                    return true;
                }

                var type = System.Type.GetType(_setting.GameEntry, throwOnError: true);
                if (!typeof(IGameEntry).IsAssignableFrom(type))
                {
                    throw new System.InvalidOperationException($"Game entry {type} must implement {nameof(IGameEntry)}.");
                }

                _gameEntry = (IGameEntry)System.Activator.CreateInstance(type);
                var initialized = await _gameEntry.Initialize(ct);
                if (!initialized && !ct.IsCancellationRequested)
                {
                    Debug.LogError($"Initialize game entry {type.FullName} failed");
                }
                return initialized;
            }
            catch (System.OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return false;
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                return false;
            }
        }

        internal void OnApplicationQuit()
        {
            _quitRequested = true;
            _restartRequested = false;
            if (_lifetime == null)
            {
                _state = RuntimeState.Idle;
            }
            else
            {
                RequestStop();
            }
        }

        private void RequestStop()
        {
            if (_state != RuntimeState.Error)
            {
                _state = RuntimeState.Stopping;
            }
            CancelLifetime();
            _stopRunning?.TrySetResult();
        }

        private void CancelLifetime()
        {
            try
            {
                _lifetime.Cancel();
            }
            catch (System.AggregateException ex)
            {
                Debug.LogException(ex);
            }
        }

        internal void OnFrameError(string message)
        {
            var starting = _state == RuntimeState.Starting;
            _state = RuntimeState.Error;
            if (starting)
            {
                CancelLifetime();
            }
            LiteUtils.SafeInvoke(OnFrameworkError, FrameworkErrorCode.Unknown, message);
        }

        public void Tick(float deltaTime)
        {
            _lateTickFrame = -1;
            if (_state is RuntimeState.Idle or RuntimeState.Error)
            {
                return;
            }

            if (_state == RuntimeState.Running && _restartRequested)
            {
                Debug.ClearDeveloperConsole();
                RequestStop();
                return;
            }

            var isShuttingDown = _state == RuntimeState.Stopping;

            if (IsPause && !isShuttingDown)
            {
                return;
            }

            LiteTime.UnscaledDeltaTime = Time.unscaledDeltaTime;

            if (isShuttingDown)
            {
                deltaTime = LiteTime.UnscaledDeltaTime;
            }
#if UNITY_EDITOR
            else
            {
                deltaTime *= _setting.Common.TimeScale;
            }
#endif
            LiteTime.DeltaTime = deltaTime;
            SystemCenter.Instance.Tick(deltaTime);
            if (_state == RuntimeState.Running && _gameEntry is ITick tick)
            {
                tick.Tick(deltaTime);
            }
            if (CanLateTick)
            {
                _lateTickFrame = Time.frameCount;
            }
        }

        public void LateTick()
        {
            if (_lateTickFrame != Time.frameCount)
            {
                return;
            }
            _lateTickFrame = -1;
            if (!CanLateTick)
            {
                return;
            }

            var deltaTime = LiteTime.DeltaTime;
            if (_gameEntry is ILateTick entry)
            {
                entry.LateTick(deltaTime);
            }
            SystemCenter.Instance.LateTick(deltaTime);
        }

        internal static async UniTask<bool> TryDisposeAsync(IDisposeAsync target)
        {
            try
            {
                await target.DisposeAsync();
                return true;
            }
            catch (System.Exception ex)
            {
                // 释放失败即使在关闭框架日志时也要报告。
                Debug.LogException(ex);
                return false;
            }
        }

        internal static async UniTask<bool> FinishAtFrameBoundary(UniTask<bool> task)
        {
            var pending = task.Status == UniTaskStatus.Pending;
            var result = await task;
            if (pending)
            {
                // A Timer or Task tick may have resumed this continuation inline.
                await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate);
            }
            return result;
        }

        public void Restart()
        {
            if (_state == RuntimeState.Running)
            {
                _restartRequested = true;
            }
        }

        public void OnEnterForeground()
        {
            if (IsFocus)
            {
                return;
            }

            IsPause = false;
            IsFocus = true;

            LLog.Info("OnEnterForeground");
            Event?.Send<EnterForegroundEvent>();

            if (_state == RuntimeState.Running && _setting.Common.AutoRestartInBackground &&
                Time.realtimeSinceStartup - _enterBackgroundTime >= _setting.Common.BackgroundLimitTime)
            {
                Restart();
                return;
            }

            _enterBackgroundTime = Time.realtimeSinceStartup;
        }

        public void OnEnterBackground()
        {
            if (!IsFocus)
            {
                return;
            }

            IsPause = true;
            IsFocus = false;

            LLog.Info("OnEnterBackground");
            Event?.Send<EnterBackgroundEvent>();
            _enterBackgroundTime = Time.realtimeSinceStartup;
        }

        /// <summary>
        /// Get System
        /// </summary>
        public static T Get<T>() where T : ISystem
        {
            return SystemCenter.Instance.GetSystem<T>();
        }

        internal static void FrameworkError(FrameworkErrorCode code, string message)
        {
            LLog.Error("FrameworkError: {0}, {1}", code, message);
            OnFrameworkError?.Invoke(code, message);
        }

        public static LiteSetting Setting => Instance._setting;

        // frequently used system
        public static EventSystem Event => Get<EventSystem>();
        public static TaskSystem Task => Get<TaskSystem>();
        public static TimerSystem Timer => Get<TimerSystem>();
        public static AssetSystem Asset => Get<AssetSystem>();
        public static ObjectPoolSystem ObjectPool => Get<ObjectPoolSystem>();
        public static ActionSystem Action => Get<ActionSystem>();
    }
}
