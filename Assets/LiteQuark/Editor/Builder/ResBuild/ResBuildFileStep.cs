using UnityEditor;

namespace LiteQuark.Editor
{
    /// <summary>
    /// Build asset bundle
    /// </summary>
    internal sealed class ResBuildFileStep : IBuildStep
    {
        public string Name => "Res Build Step";

        public void Execute(ProjectBuilder builder)
        {
            builder.ResConfig.ValidatePublishOptions();
            var outputPath = builder.GetBundleCachePath();
            System.IO.Directory.CreateDirectory(outputPath);
            var buildOptions = builder.ResConfig.Options;
            buildOptions &= ~BuildAssetBundleOptions.AppendHashToAssetBundleName;
            builder.Manifest = BuildPipeline.BuildAssetBundles(outputPath, builder.Builds, buildOptions, builder.Target);
            if (builder.Manifest == null)
            {
                throw new System.InvalidOperationException("BuildAssetBundles returned no manifest.");
            }
            AssetDatabase.Refresh();
        }
    }
}
