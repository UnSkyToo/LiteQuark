using System.IO;
using LiteQuark.Runtime;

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
            var collector = builder.Collector;
            var versionPack = collector.GetVersionPackInfo(builder.Version, builder.Target, builder.ResConfig.HashMode, builder.ResConfig.FlatMode);

            if (builder.ResConfig.HashMode)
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
                catch (System.Exception ex) when (ex is IOException or System.UnauthorizedAccessException)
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
    }
}
