using LiteQuark.Runtime;

namespace LiteQuark.Editor
{
    /// <summary>
    /// Clears Unity's bundle cache before a non-incremental build.
    /// </summary>
    internal sealed class ResCleanFileStep : IBuildStep
    {
        public string Name => "Res Clean File Step";

        public void Execute(ProjectBuilder builder)
        {
            builder.ResConfig.ValidatePublishOptions();
            PathUtils.DeleteDirectory(builder.GetBundleCachePath());
        }
    }
}
