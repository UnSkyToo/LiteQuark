using System;
using System.Linq;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal sealed partial class AddonsValidationRunner : BundleValidation
    {
        internal static async UniTask RunScenarios()
        {
            await BundleSuiteRunner.Run("addons/ui-lifetime", UIWindowLifetime, "Validation OnClose");
            await BundleSuiteRunner.Run("addons/ui-mutex", UIMutex);
            await BundleSuiteRunner.Run("addons/ui-sort", UISort);
            await BundleSuiteRunner.Run("addons/ui-camera", UICameraFallback);
            await BundleSuiteRunner.Run("addons/audio", Audio);
            await BundleSuiteRunner.Run("addons/effect-pending", EffectShutdownPendingLoads);
            await BundleSuiteRunner.Run("addons/effect-reuse", EffectTerminalReuse);
            await BundleSuiteRunner.Run("addons/config-reload", ConfigReload, "ConfigSystem: error loading");
            await BundleSuiteRunner.Run("addons/config-formats", ConfigFormats);
            await BundleSuiteRunner.Run("addons/config-close", ConfigClose);
            await BundleSuiteRunner.Run("addons/restart-ui", RuntimeRestartPendingUI);
        }

        private sealed class AssetScope : IDisposable
        {
            private readonly AssetManager _previous = Get<AssetManager>(LiteRuntime.Asset, "_manager");
            internal readonly Harness Content;

            internal AssetScope(bool manual = false)
            {
                Content = New(manual);
                Set(LiteRuntime.Asset, "_manager", Content.Provider);
            }
            public void Dispose() => Set(LiteRuntime.Asset, "_manager", _previous);
        }
    }
}
