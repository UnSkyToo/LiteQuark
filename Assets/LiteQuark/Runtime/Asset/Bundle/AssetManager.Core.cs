using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace LiteQuark.Runtime
{
    internal sealed partial class AssetManager : ITick, IDisposeAsync
    {
        private VersionPackInfo _packInfo = null;
        private AssetBundleLoader _bundleLoader = null;

        private readonly Dictionary<string, AssetBundleCache> _bundleCacheMap = new();
        private readonly List<string> _unloadBundleList = new();

        private bool _isDisposed;

        public async UniTask<bool> Initialize(IBundleProvider bundleProvider, CancellationToken ct = default)
        {
            if (bundleProvider == null)
            {
                return false;
            }

            ct.ThrowIfCancellationRequested();
            var task = bundleProvider.LoadVersionPack(AppUtils.GetVersionFileName());
            using var cancellation = ct.Register(task.Cancel);
            await task.WaitForCompletionAsync();
            ct.ThrowIfCancellationRequested();
            _packInfo = task.Result as VersionPackInfo;
            if (_packInfo == null)
            {
                return false;
            }

            _bundleLoader = new AssetBundleLoader(bundleProvider, _packInfo, LiteRuntime.Setting.Asset.ConcurrencyLimit);

            _bundleCacheMap.Clear();
            _unloadBundleList.Clear();
            _isDisposed = false;
            return true;
        }

        public async UniTask DisposeAsync()
        {
            if (_isDisposed)
            {
                return;
            }
            _isDisposed = true;

            // 关闭依赖会同步通知父包，先让所有缓存进入关闭状态。
            foreach (var cache in _bundleCacheMap.Values)
            {
                cache.MarkUnloading();
            }

            var cleanups = new List<UniTask>();
            if (_bundleLoader != null)
            {
                cleanups.Add(_bundleLoader.DisposeAsync());
            }
            foreach (var cache in _bundleCacheMap.Values)
            {
                cache.BeginReleaseContents(cleanups);
            }

            // Runtime 先关闭上层业务和 ObjectPoolSystem；其 GameObjectHandle／池实例已调用 Destroy。
            // 跨帧让这些实例完成销毁，再卸载 Bundle；此处不替代原生加载与场景卸载的等待。
            cleanups.Add(UniTask.NextFrame());
            await UniTask.WhenAll(cleanups);

            foreach (var cache in _bundleCacheMap.Values)
            {
                cache.CompleteUnload();
            }
            _bundleCacheMap.Clear();
            _unloadBundleList.Clear();

            _bundleLoader = null;
            _packInfo = null;
            AssetLoadEventDispatcher.DispatchEnd(AssetLoadEventType.SystemClosed, null, true);
        }

        public void Tick(float deltaTime)
        {
            if (_isDisposed)
            {
                return;
            }
            _bundleLoader?.Tick(deltaTime);

            foreach (var chunk in _bundleCacheMap)
            {
                chunk.Value.Tick(deltaTime);
                if (chunk.Value.CanUnload(false))
                {
                    _unloadBundleList.Add(chunk.Key);
                }
            }

            UpdateUnloadBundleList();
        }

        private void UpdateUnloadBundleList()
        {
            if (_unloadBundleList.Count > 0)
            {
                foreach (var bundlePath in _unloadBundleList)
                {
                    UnloadBundleCache(bundlePath, false);
                }
                _unloadBundleList.Clear();
            }
        }

        public string GetVersion()
        {
            return _packInfo?.Version ?? AppUtils.GetVersion();
        }

        internal bool TryGetBundleCache(string bundlePath, out AssetBundleCache cache)
        {
            return _bundleCacheMap.TryGetValue(bundlePath, out cache);
        }

        internal AssetBundleCache GetOrCreateBundleCache(string bundlePath)
        {
            if (_bundleCacheMap.TryGetValue(bundlePath, out var cache))
            {
                return cache;
            }

            var bundleInfo = _packInfo.GetBundleInfoFromBundlePath(bundlePath);
            if (bundleInfo == null)
            {
                return null;
            }

            cache = new AssetBundleCache(this, bundleInfo);
            _bundleCacheMap.Add(bundlePath, cache);
            return cache;
        }

        public bool HasAsset(string assetKey)
        {
            return _packInfo?.TryGetBundleInfoByAssetKey(assetKey, out _) ?? false;
        }

        internal float GetLoadProgress(string assetKey, Type assetType)
        {
            if (_packInfo != null && _packInfo.TryGetBundleInfoByAssetKey(assetKey, out var bundleInfo) &&
                TryGetBundleCache(bundleInfo.BundlePath, out var cache))
            {
                return cache.GetLoadProgress(assetKey, assetType);
            }
            return 0f;
        }

        public void UnloadUnusedAssets(int maxDepth)
        {
            if (_isDisposed)
            {
                return;
            }
            var depth = maxDepth;
            while (depth > 0)
            {
                depth--;

                foreach (var chunk in _bundleCacheMap)
                {
                    if (chunk.Value.CanUnload(true))
                    {
                        _unloadBundleList.Add(chunk.Key);
                    }
                }

                if (_unloadBundleList.Count > 0)
                {
                    foreach (var bundlePath in _unloadBundleList)
                    {
                        UnloadBundleCache(bundlePath, true);
                    }

                    _unloadBundleList.Clear();
                }
                else
                {
                    break;
                }
            }

            UnityEngine.Resources.UnloadUnusedAssets();
            GC.Collect();
        }

        private void UnloadBundleCache(string bundlePath, bool ignoreRetainTime)
        {
            if (_bundleCacheMap.TryGetValue(bundlePath, out var cache) && cache.TryUnloadUnused(ignoreRetainTime))
            {
                _bundleCacheMap.Remove(bundlePath);
            }
        }

        internal void LoadBundle(BundleInfo bundleInfo, AssetLoadPriority priority, Action<AssetLoadResult<IBundleResource>> callback)
        {
            _bundleLoader.LoadBundle(bundleInfo, priority, callback);
        }

        internal float GetBundleProgress(string bundlePath) => _bundleLoader?.GetProgress(bundlePath) ?? 0f;

        internal void RaiseBundlePriority(BundleInfo bundleInfo, AssetLoadPriority priority)
        {
            _bundleLoader.RaiseBundlePriority(bundleInfo, priority);
        }
    }
}
