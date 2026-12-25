using UnityEditor;

namespace LiteQuark.Editor
{
    /// <summary>
    /// Configure builder
    /// </summary>
    internal sealed class BuilderConfigureStep : IBuildStep
    {
        public string Name => "Builder Configure Step";

        private readonly bool _buildResources;

        public BuilderConfigureStep(bool buildResources)
        {
            _buildResources = buildResources;
        }

        public void Execute(ProjectBuilder builder)
        {
            // 步骤已在回调前排定，资源选项允许在本步骤的前置回调中调整。
            if (_buildResources)
            {
                builder.ResBuildOptions = builder.ResConfig.Options;
                ResBuildConfig.ValidatePublishOptions(builder.ResBuildOptions);
            }

            if (EditorUserBuildSettings.activeBuildTarget != builder.Target)
            {
                var targetGroup = BuildPipeline.GetBuildTargetGroup(builder.Target);
                EditorUserBuildSettings.SwitchActiveBuildTarget(targetGroup, builder.Target);
                AssetDatabase.Refresh();
            }

            var namedBuildTarget = LiteEditorUtils.GetNamedBuildTarget(builder.Target);
            PlayerSettings.SetScriptingBackend(namedBuildTarget, builder.AppConfig.Backend);
            PlayerSettings.SplashScreen.showUnityLogo = false;

            EditorUserBuildSettings.development = builder.AppConfig.IsDevelopmentBuild;
            PlayerSettings.applicationIdentifier = builder.AppConfig.Identifier;
            PlayerSettings.bundleVersion = builder.Version;
            PlayerSettings.productName = builder.AppConfig.ProductName;

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }
    }
}
