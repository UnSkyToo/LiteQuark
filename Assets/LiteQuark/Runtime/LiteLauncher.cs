using System;
using UnityEngine;

namespace LiteQuark.Runtime
{
    [DefaultExecutionOrder(9999)]
    public class LiteLauncher : MonoBehaviour
    {
        public LiteLauncherSettings Settings = new();
#if UNITY_EDITOR
        public LiteBuildProfile EditorPreview = LiteBuildProfile.Development;
#endif

        public LiteSetting CreateRuntimeSetting()
        {
#if UNITY_EDITOR
            var environment = EditorPreview;
#else
            const LiteBuildProfile environment = LiteSetting.DefaultEnvironment;
#endif
            return Settings.CreateRuntimeSetting(environment);
        }

        private void Awake()
        {
            DontDestroyOnLoad(this);
            LiteRuntime.Instance.Startup(this);
        }

        private void Update()
        {
            RunFramePhase(static () => LiteRuntime.Instance.Tick(Time.deltaTime));
#if UNITY_EDITOR
            if (Input.GetKeyDown(KeyCode.F5))
            {
                LiteRuntime.Instance.Restart();
            }
            else if (Input.GetKeyDown(KeyCode.F11))
            {
                RunFramePhase(static () => throw new InvalidOperationException("F11 simulated a Runtime frame error."));
            }
            else if (Input.GetKeyDown(KeyCode.F12))
            {
                OnApplicationPause(!LiteRuntime.Instance.IsPause);
            }
#endif
        }

        private void LateUpdate()
        {
            RunFramePhase(static () => LiteRuntime.Instance.LateTick());
        }

        private static void RunFramePhase(Action update)
        {
            try
            {
                update();
            }
            catch (Exception ex)
            {
                LiteRuntime.Instance.OnFrameError(ex.Message);
                if (LiteRuntime.Setting?.Common.ThrowException == true)
                {
                    throw;
                }
                Debug.LogException(ex);
            }
        }

        private void OnApplicationQuit()
        {
            LiteRuntime.Instance.OnApplicationQuit();
        }

        private void OnApplicationPause(bool pause)
        {
            if (pause)
            {
                LiteRuntime.Instance.OnEnterBackground();
            }
            else
            {
                LiteRuntime.Instance.OnEnterForeground();
            }
        }
    }
}
