namespace LiteQuark.Runtime
{
    internal sealed partial class AssetManager
    {
        public void LoadAssetAsync<T>(AssetHandle<T> handle, AssetLoadPriority priority) where T : UnityEngine.Object
        {
            var assetKey = handle.AssetKey;
            if (_isDisposed)
            {
                handle.Fail(new AssetError(assetKey, "Asset loading is closed"));
                return;
            }

            if (!_packInfo.TryGetBundleInfoByAssetKey(assetKey, out var bundleInfo))
            {
                handle.Fail(new AssetError(assetKey, "Asset is not in the bundle manifest"));
                return;
            }

            var cache = GetOrCreateBundleCache(bundleInfo.BundlePath);
            cache.LoadAssetAsync(handle, priority);
        }

        public void LoadSceneAsync(SceneHandle handle, AssetLoadPriority priority)
        {
            var sceneKey = handle.SceneKey;
            if (_isDisposed)
            {
                handle.Fail(new AssetError(sceneKey, "Scene loading is closed"));
                return;
            }

            if (!_packInfo.TryGetBundleInfoByAssetKey(sceneKey, out var bundleInfo))
            {
                handle.Fail(new AssetError(sceneKey, "Scene is not in the bundle manifest"));
                return;
            }

            var cache = GetOrCreateBundleCache(bundleInfo.BundlePath);
            cache.LoadSceneAsync(handle, priority);
        }
    }
}
