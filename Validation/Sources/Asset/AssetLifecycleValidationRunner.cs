using System;
using System.Linq;
using Cysharp.Threading.Tasks;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiteQuark.Editor
{
    internal sealed partial class AssetLifecycleValidationRunner : BundleValidation
    {
        internal static async UniTask RunScenarios()
        {
            await BundleSuiteRunner.Run("lifecycle/shared-retention", SharedRetention);
            await BundleSuiteRunner.Run("lifecycle/preload", PreloadErrorProtocol, "Load asset failed");
            await BundleSuiteRunner.Run("lifecycle/progress", HandleProgress);
            await BundleSuiteRunner.Run("lifecycle/retry", SharedCancellationFailureRetry, "Load bundle failed");
            await BundleSuiteRunner.Run("lifecycle/dependency-life", DependencyRetention);
            await BundleSuiteRunner.Run("lifecycle/dependency-failure", DependencyFailure, "Load bundle failed");
            await BundleSuiteRunner.Run("lifecycle/queued-cancel", QueuedCancel);
            await BundleSuiteRunner.Run("lifecycle/submitted-asset", SubmittedAsset);
            await BundleSuiteRunner.Run("lifecycle/undelivered-bundle", ShutdownBeforeBundleDelivery);
            await BundleSuiteRunner.Run("lifecycle/close-with-dependency", ShutdownWithPendingDependency, "Bundle load failed");
            await BundleSuiteRunner.Run("lifecycle/remote-cleanup", RemoteCleanup);
            await BundleSuiteRunner.Run("lifecycle/scene-path-ownership", ScenePathOwnership);
            await BundleSuiteRunner.Run("lifecycle/submitted-scene", SubmittedScene);
            await BundleSuiteRunner.Run("lifecycle/scene-restart", RestartWithScene);
            await BundleSuiteRunner.Run("lifecycle/scene-retry", SceneFailureRetry, "Load bundle failed : scene.ab");
            await BundleSuiteRunner.Run("lifecycle/priority", PrioritySharedDependencies);
            await BundleSuiteRunner.Run("lifecycle/quotas", async () =>
            {
                await AssetGroupLoaderBudgets(1);
                await Cleanup();
                await AssetGroupLoaderBudgets(3);
            });
            await BundleSuiteRunner.Run("lifecycle/prefab-handle", InstantiateFailureProtocol);
        }
    }
}
