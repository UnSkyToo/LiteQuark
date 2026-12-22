namespace LiteQuark.Editor
{
    public interface IBuildCallback
    {
        /// <summary>Runs before the first step. Throw to fail the build without executing any steps.</summary>
        void PreProjectBuild(ProjectBuildConfig config);

        /// <summary>Throw to fail the build before this step runs.</summary>
        void PreStepBuild(ProjectBuildConfig config, System.Type stepType, string stepName);

        /// <summary>Notification after a successful step. Exceptions are logged and do not change the result.</summary>
        void PostStepBuild(ProjectBuildConfig config, System.Type stepType, string stepName);

        /// <summary>Receives the final report after callback creation, including preparation or step failures. Exceptions are logged.</summary>
        void PostProjectBuild(ProjectBuildConfig config, ProjectBuildReport report);
    }
}
