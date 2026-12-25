using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LiteQuark.Runtime;
using UnityEditor;

namespace LiteQuark.Editor
{
    internal static class ResCollector
    {
        internal static (BundleInfo[] Bundles, IReadOnlyDictionary<string, string> SourcePaths) Collect()
        {
            var ignorePaths = new HashSet<string>(
                ResCollectorSetting.LoadSetting()?.IgnorePathList ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var sourcePaths = new Dictionary<string, string>(StringComparer.Ordinal);
            CollectRootAssets(LiteConst.AssetRootPath, sourcePaths);
            CollectExternalAssets(sourcePaths);

            // 收集只确定资源归属。跨包依赖在发布时由 Unity 构建清单提供。
            var bundles = sourcePaths
                .GroupBy(asset => GetBundlePathFromFullPath(PathUtils.GetParentPath(asset.Value), ignorePaths), asset => asset.Key)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select((group, index) =>
                {
                    var assets = group.ToArray();
                    Array.Sort(assets, StringComparer.Ordinal);
                    return new BundleInfo(index + 1, group.Key, assets, Array.Empty<string>());
                })
                .ToArray();
            return (bundles, new ReadOnlyDictionary<string, string>(sourcePaths));
        }

        private static void CollectRootAssets(string directoryPath, Dictionary<string, string> sourcePaths)
        {
            if (IsIgnoredDirectory(directoryPath) || !System.IO.Directory.Exists(directoryPath))
            {
                return;
            }

            foreach (var child in PathUtils.GetDirectoryList(directoryPath))
            {
                CollectRootAssets(child, sourcePaths);
            }

            foreach (var sourcePath in PathUtils.GetFileList(directoryPath))
            {
                if (AssetFilter(sourcePath))
                {
                    RegisterAssetSourcePath(sourcePath, sourcePaths);
                }
            }
        }

        private static void CollectExternalAssets(Dictionary<string, string> sourcePaths)
        {
            if (sourcePaths.Count == 0)
            {
                return;
            }

            // 递归查询包含输入本身，根目录内的资源已经按目录规则处理过。
            var roots = sourcePaths.Values.ToArray();
            foreach (var path in AssetDatabase.GetDependencies(roots, recursive: true))
            {
                if (path.StartsWith(LiteConst.AssetRootPath + "/", StringComparison.OrdinalIgnoreCase) ||
                    !path.StartsWith(LiteConst.AssetRootName + "/", StringComparison.Ordinal) ||
                    !AssetFilter(path) || IsIgnoredDirectory(PathUtils.GetParentPath(path)) || !System.IO.File.Exists(path))
                {
                    continue;
                }

                RegisterAssetSourcePath(path, sourcePaths);
            }
        }

        private static string GetBundlePathFromFullPath(string directoryPath, HashSet<string> ignorePaths)
        {
            var realPath = GetRealBundlePathBySetting(directoryPath, ignorePaths);

            var bundlePath = AssetPath.StripAssetRoot(realPath);
            if (string.IsNullOrEmpty(bundlePath))
            {
                return $"default{LiteConst.BundleFileExt}";
            }

            bundlePath = AssetPath.NormalizeBundlePath(bundlePath);
            return $"{bundlePath}{LiteConst.BundleFileExt}";
        }

        private static string GetRealBundlePathBySetting(string bundlePath, HashSet<string> ignorePaths)
        {
            if (ignorePaths.Count == 0)
            {
                return bundlePath;
            }

            var lastIndividualPath = bundlePath;

            while (!string.IsNullOrEmpty(bundlePath))
            {
                var parent = PathUtils.GetParentPath(bundlePath);
                if (ignorePaths.Contains(bundlePath))
                {
                    lastIndividualPath = parent;
                }
                bundlePath = parent;
            }

            return lastIndividualPath;
        }

        private static void RegisterAssetSourcePath(string sourcePath, Dictionary<string, string> sourcePaths)
        {
            var assetKey = AssetPath.ResolveProjectAssetPath(sourcePath);

            if (sourcePaths.TryGetValue(assetKey, out var existingPath))
            {
                if (!string.Equals(existingPath, sourcePath, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Asset path collision: {existingPath} <-> {sourcePath}");
                }

                return;
            }

            sourcePaths.Add(assetKey, sourcePath);
        }

        private static bool AssetFilter(string filePath)
        {
            var ext = System.IO.Path.GetExtension(filePath);
            return !filePath.EndsWith("~", StringComparison.Ordinal) &&
                   ext is not (".meta" or ".dll" or ".cs" or ".js" or ".boo" or ".psd");
        }

        private static bool IsIgnoredDirectory(string directoryPath)
        {
            return directoryPath.Contains("/#") || directoryPath.Contains("~/") ||
                   directoryPath.EndsWith("~", StringComparison.Ordinal);
        }
    }
}
