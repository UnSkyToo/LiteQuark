namespace LiteQuark.Editor
{
    public interface IBuildCallback
    {
        /// <summary>Runs after the build passes target validation, before its first step.</summary>
        void PreProjectBuild(ProjectBuildConfig config);

        void PreStepBuild(ProjectBuildConfig config, System.Type stepType, string stepName);
        void PostStepBuild(ProjectBuildConfig config, System.Type stepType, string stepName);

        /// <summary>Receives the completed report for a build that passed target validation, including a failed build.</summary>
        void PostProjectBuild(ProjectBuildConfig config, ProjectBuildReport report);
    }
}
