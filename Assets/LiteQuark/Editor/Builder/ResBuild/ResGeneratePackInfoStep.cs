using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteQuark.Runtime;
using UnityEngine;

namespace LiteQuark.Editor
{
    /// <summary>
    /// Writes the runtime version pack as UTF-8 JSON bytes, encrypted in security mode.
    /// </summary>
    internal sealed class ResGeneratePackInfoStep : IBuildStep
    {
        public string Name => "Res Generate PackInfo Step";

        public void Execute(ProjectBuilder builder)
        {
            var versionPack = builder.PackInfo;
            ApplyDirectDependencies(versionPack, builder.Manifest);
            if (versionPack.HashMode)
            {
                versionPack.ApplyHash(builder.Manifest);
            }

            var cachePath = builder.GetBundleCachePath();
            var outputPath = builder.GetResOutputPath();
            var stagingPath = outputPath + ".staging";
            var previousPath = outputPath + ".previous";
            PathUtils.DeleteDirectory(stagingPath);
            Directory.CreateDirectory(stagingPath);
            try
            {
                foreach (var bundle in versionPack.BundleList)
                {
                    var source = new FileInfo(Path.Combine(cachePath, versionPack.GetBundleFileBuildPath(bundle)));
                    var destination = Path.Combine(stagingPath, versionPack.GetBundleFileLoadPath(bundle));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    source.CopyTo(destination);
                    bundle.Size = source.Length;
                }
                File.WriteAllBytes(Path.Combine(stagingPath, AppUtils.GetVersionFileName()), versionPack.ToBinaryData());

                if (Directory.Exists(outputPath))
                {
                    PathUtils.DeleteDirectory(previousPath);
                    Directory.Move(outputPath, previousPath);
                }
                Directory.Move(stagingPath, outputPath);
                try
                {
                    PathUtils.DeleteDirectory(previousPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LEditorLog.Warning($"Resources published. Could not remove backup at {previousPath} ({ex.Message}).");
                }
            }
            finally
            {
                if (!Directory.Exists(outputPath) && Directory.Exists(previousPath))
                {
                    Directory.Move(previousPath, outputPath);
                }
                PathUtils.DeleteDirectory(stagingPath);
            }
        }

        private static void ApplyDirectDependencies(VersionPackInfo pack, AssetBundleManifest manifest)
        {
            // Unity 返回的是构建文件名。FlatMode 会改变文件名，发布时才追加 Hash。
            var byFile = pack.BundleList.ToDictionary(pack.GetBundleFileBuildPath, StringComparer.Ordinal);
            var bundles = new Dictionary<string, BundleInfo>(pack.BundleList.Length, StringComparer.Ordinal);
            foreach (var file in manifest.GetAllAssetBundles())
            {
                if (!byFile.TryGetValue(file, out var bundle))
                {
                    throw new InvalidOperationException($"Unexpected bundle in build manifest: {file}");
                }

                var dependencies = manifest.GetDirectDependencies(file);
                for (var i = 0; i < dependencies.Length; i++)
                {
                    if (!byFile.TryGetValue(dependencies[i], out var dependency))
                    {
                        throw new InvalidOperationException($"Unknown bundle dependency: {file} -> {dependencies[i]}");
                    }
                    dependencies[i] = dependency.BundlePath;
                }
                Array.Sort(dependencies, StringComparer.Ordinal);
                bundle.DependencyList = dependencies;
                bundles.Add(bundle.BundlePath, bundle);
            }

            if (bundles.Count != pack.BundleList.Length)
            {
                var missing = pack.BundleList.First(bundle => !bundles.ContainsKey(bundle.BundlePath));
                throw new InvalidOperationException($"Bundle missing from build manifest: {missing.BundlePath}");
            }
            AssetBundleDependencyValidator.Validate(bundles);
        }
    }
}
