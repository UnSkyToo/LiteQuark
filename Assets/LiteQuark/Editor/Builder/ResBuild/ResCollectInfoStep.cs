using System;
using System.Collections.Generic;
using LiteQuark.Runtime;
using UnityEditor;

namespace LiteQuark.Editor
{
    /// <summary>
    /// Collect asset bundle info and apply
    /// </summary>
    internal sealed class ResCollectInfoStep : IBuildStep
    {
        public string Name => "Res Collect Info Step";

        public void Execute(ProjectBuilder builder)
        {
            var (bundles, sourcePaths) = ResCollector.Collect();
            var versionPack = new VersionPackInfo(builder.Version, builder.Target.ToString(),
                builder.ResConfig.HashMode, builder.ResConfig.FlatMode, bundles);

            builder.Builds = CreateAssetBundleBuilds(versionPack, sourcePaths);
            builder.PackInfo = versionPack;
        }

        private static AssetBundleBuild[] CreateAssetBundleBuilds(VersionPackInfo versionPack, IReadOnlyDictionary<string, string> sourcePaths)
        {
            var buildPathToBundle = new Dictionary<string, string>(StringComparer.Ordinal);
            var builds = new AssetBundleBuild[versionPack.BundleList.Length];

            for (var i = 0; i < versionPack.BundleList.Length; i++)
            {
                var bundleInfo = versionPack.BundleList[i];
                var bundlePath = versionPack.GetBundleFileBuildPath(bundleInfo);

                if (buildPathToBundle.TryGetValue(bundlePath, out var existingBundle))
                {
                    throw new InvalidOperationException($"Bundle build path collision: {existingBundle} <-> {bundleInfo.BundlePath}, output: {bundlePath}");
                }

                buildPathToBundle.Add(bundlePath, bundleInfo.BundlePath);

                var assetPaths = new string[bundleInfo.AssetList.Length];
                for (var j = 0; j < bundleInfo.AssetList.Length; j++)
                {
                    assetPaths[j] = sourcePaths[bundleInfo.AssetList[j]];
                }

                builds[i] = new AssetBundleBuild()
                {
                    assetBundleName = bundlePath,
                    assetNames = assetPaths,
                };
            }

            return builds;
        }
    }
}
