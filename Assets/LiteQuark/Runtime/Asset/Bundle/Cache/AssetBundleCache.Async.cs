using System;
using System.Collections.Generic;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;

namespace LiteQuark.Runtime
{
    internal sealed partial class AssetBundleCache
    {
        internal float GetLoadProgress(string assetKey, Type assetType)
        {
            if (IsLoaded)
            {
                var progress = assetType == typeof(Scene)
                    ? (_sceneCacheMap != null && _sceneCacheMap.TryGetValue(assetKey, out var scene) ? scene.LoadProgress : 0f)
                    : (_assetCacheMap.TryGetValue((assetKey, assetType), out var asset) ? asset.LoadProgress : 0f);
                return 0.5f + 0.5f * progress;
            }

            // 只在读取进度时展开依赖图，共享包按一次物理加载计入进度。
            using var _ = HashSetPool<AssetBundleCache>.Get(out var visited);
            var total = SumBundleProgress(visited);
            return 0.5f * total / visited.Count;
        }

        private float SumBundleProgress(HashSet<AssetBundleCache> visited)
        {
            if (!visited.Add(this))
            {
                return 0f;
            }

            var total = Bundle != null ? 1f : _manager.GetBundleProgress(BundlePath);
            foreach (var dependency in DependencyList)
            {
                if (_manager.TryGetBundleCache(dependency, out var cache))
                {
                    total += cache.SumBundleProgress(visited);
                }
            }
            return total;
        }

        public void LoadAssetAsync<T>(string assetKey, AssetLoadPriority priority, Action<AssetLoadResult<IAssetLease<T>>> callback) where T : UnityEngine.Object
        {
            if (Stage is AssetCacheStage.Unloading or AssetCacheStage.Unloaded)
            {
                LiteUtils.SafeInvoke(callback, AssetLoadResult<IAssetLease<T>>.Failure(new AssetError(assetKey, "Bundle cache is unloading or unloaded")));
                return;
            }

            var assetType = typeof(T);
            var cache = GetOrCreateAssetCache(assetKey, assetType);
            var requestLease = cache.AcquireLease<T>();

            AssetLoadEventDispatcher.DispatchBegin(AssetLoadEventType.Session, requestLease, assetKey, assetType, BundlePath);
            AssetLoadEventDispatcher.DispatchLink(AssetLoadEventType.Bundle, requestLease, this);
            LoadBundleAsync(priority, bundleResult =>
            {
                if (!bundleResult.Succeeded)
                {
                    AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Session, requestLease, false);
                    requestLease.Dispose();
                    LiteUtils.SafeInvoke(callback, AssetLoadResult<IAssetLease<T>>.Failure(bundleResult.Error));
                    return;
                }

                AssetLoadEventDispatcher.DispatchLink(AssetLoadEventType.Asset, requestLease, cache);
                cache.LoadAssetAsync(requestLease, result =>
                {
                    AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Session, requestLease, result.Succeeded);
                    LiteUtils.SafeInvoke(callback, result);
                });
            });
        }

        public void LoadSceneAsync(string sceneKey, AssetLoadPriority priority, Action<AssetLoadResult<IAssetLease<Scene?>>> callback)
        {
            if (Stage is AssetCacheStage.Unloading or AssetCacheStage.Unloaded)
            {
                LiteUtils.SafeInvoke(callback, AssetLoadResult<IAssetLease<Scene?>>.Failure(new AssetError(sceneKey, "Bundle cache is unloading or unloaded")));
                return;
            }

            if (!TryCreateSceneCache(sceneKey, out var cache))
            {
                LiteUtils.SafeInvoke(callback, AssetLoadResult<IAssetLease<Scene?>>.Failure(new AssetError(sceneKey, "Scene path is already in use")));
                return;
            }

            AssetLoadEventDispatcher.DispatchBegin(AssetLoadEventType.Session, cache, sceneKey, typeof(Scene), BundlePath);
            AssetLoadEventDispatcher.DispatchLink(AssetLoadEventType.Bundle, cache, this);
            LoadBundleAsync(priority, bundleResult =>
            {
                if (!bundleResult.Succeeded)
                {
                    AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Session, cache, false);
                    cache.CompleteUnload();
                    LiteUtils.SafeInvoke(callback, AssetLoadResult<IAssetLease<Scene?>>.Failure(bundleResult.Error));
                    return;
                }

                if (!TryGetSceneLoadPath(sceneKey, out var loadPath, out var pathError))
                {
                    AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Session, cache, false);
                    cache.CompleteUnload();
                    LiteUtils.SafeInvoke(callback, AssetLoadResult<IAssetLease<Scene?>>.Failure(pathError));
                    return;
                }

                AssetLoadEventDispatcher.DispatchLink(AssetLoadEventType.Scene, cache, cache);
                cache.LoadSceneAsync(Bundle, loadPath, result =>
                {
                    AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Session, cache, result.Succeeded);
                    LiteUtils.SafeInvoke(callback, result);
                });
            });
        }

        private void LoadBundleAsync(AssetLoadPriority priority, Action<AssetLoadResult<IBundleResource>> callback)
        {
            if (Stage is AssetCacheStage.Unloading or AssetCacheStage.Unloaded)
            {
                LiteUtils.SafeInvoke(callback, AssetLoadResult<IBundleResource>.Failure(new AssetError(BundlePath, "Bundle cache is unloading or unloaded")));
                return;
            }

            if (IsLoaded)
            {
                AssetLoadEventDispatcher.DispatchBegin(AssetLoadEventType.Bundle, this, bundlePath: BundlePath, dependencies: DependencyList, isCached: true);
                AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Bundle, this, true, FileSize);
                LiteUtils.SafeInvoke(callback, AssetLoadResult<IBundleResource>.Success(Bundle));
                return;
            }

            _bundleLoaderCallbackList.Add(callback);

            if (Stage == AssetCacheStage.Loading)
            {
                RaiseLoadPriority(priority);
                return;
            }

            _loadPriority = priority;
            Stage = AssetCacheStage.Loading;

            var dependencies = DependencyList;
            AssetLoadEventDispatcher.DispatchBegin(AssetLoadEventType.Bundle, this, bundlePath: BundlePath, dependencies: dependencies);
            AssetError firstError = null;
            // 汇合只记录完成状态；主包由 Cache 持有，不再暂存在汇合结果中。
            var acg = new AsyncCompletionGroup(dependencies.Length + 1,
                success => HandleBundleLoadCompleted(success, firstError));

            foreach (var dependency in dependencies)
            {
                var dependencyCache = _manager.GetOrCreateBundleCache(dependency);
                if (dependencyCache == null)
                {
                    LLog.Error("Missing dependency bundle: {0} -> {1}", BundlePath, dependency);
                    firstError ??= new AssetError(dependency, "Dependency bundle is not in the manifest");
                    acg.Signal(false);
                    continue;
                }

                _dependencyLeases.Add(dependencyCache.AcquireLease());
                AssetLoadEventDispatcher.DispatchLink(AssetLoadEventType.Bundle, this, dependencyCache);
                dependencyCache.LoadBundleAsync(_loadPriority, result =>
                {
                    firstError ??= result.Error;
                    acg.Signal(result.Succeeded);
                });
            }

            _manager.LoadBundle(_bundleInfo, _loadPriority, result =>
            {
                firstError ??= result.Error;
                if (Stage is AssetCacheStage.Unloading or AssetCacheStage.Unloaded)
                {
                    result.Value?.Dispose();
                }
                else
                {
                    Bundle = result.Value;
                }
                acg.Signal(result.Succeeded);
            });
        }

        private void HandleBundleLoadCompleted(bool success, AssetError error)
        {
            if (Stage is AssetCacheStage.Unloading or AssetCacheStage.Unloaded)
            {
                return;
            }

            if (!success || Bundle == null)
            {
                ReleaseBundle();
                ReleaseDependencyLeases();
            }

            var isLoaded = OnBundleLoaded();

            if (!isLoaded)
            {
                error ??= new AssetError(BundlePath, "Bundle load returned no result");
            }

            var result = isLoaded
                ? AssetLoadResult<IBundleResource>.Success(Bundle)
                : AssetLoadResult<IBundleResource>.Failure(error);
            var callbacks = new List<Action<AssetLoadResult<IBundleResource>>>(_bundleLoaderCallbackList);
            _bundleLoaderCallbackList.Clear();

            AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.Bundle, this, isLoaded, FileSize, isLoaded ? "" : "Bundle load failed");

            foreach (var loader in callbacks)
            {
                LiteUtils.SafeInvoke(loader, result);
            }
        }
    }
}
