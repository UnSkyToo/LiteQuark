using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using LiteQuark.Runtime;
using UnityEditor;

namespace LiteQuark.Editor
{
    internal sealed class ProjectBuilder
    {
        public ProjectBuildConfig BuildConfig { get; private set; }

        public BuildTarget Target => BuildConfig.Target;
        public string Version => BuildConfig.Version;
        public ResBuildConfig ResConfig => BuildConfig.ResConfig;
        public AppBuildConfig AppConfig => BuildConfig.AppConfig;
        public ResCollector Collector { get; private set; }
        public UnityEngine.AssetBundleManifest Manifest { get; set; }
        public AssetBundleBuild[] Builds { get; set; } = Array.Empty<AssetBundleBuild>();

        private IBuildCallback[] _buildCallbacks = Array.Empty<IBuildCallback>();

        public ProjectBuilder()
        {
        }

        public ProjectBuildReport Build(ProjectBuildConfig buildConfig)
        {
            BuildConfig = buildConfig;
            Collector = new ResCollector();
            Manifest = null;
            Builds = Array.Empty<AssetBundleBuild>();
            _buildCallbacks = ProjectBuilderUtils.CreateBuildCallbackInstance();

            var stepList = GenerateBuildStep(buildConfig);

            return Execute(stepList);
        }

        private IBuildStep[] GenerateBuildStep(ProjectBuildConfig config)
        {
            var stepList = new List<IBuildStep>();

            stepList.Add(new BuilderConfigureStep());

            var resStep = GenerateResBuildStep(config.ResConfig);
            stepList.AddRange(resStep);

            var appStep = GenerateAppBuildStep(config.AppConfig);
            stepList.AddRange(appStep);

            return stepList.ToArray();
        }

        private IBuildStep[] GenerateResBuildStep(ResBuildConfig config)
        {
            if (!config.Enable)
            {
                return Array.Empty<IBuildStep>();
            }

            var steps = new List<IBuildStep>();

            if (!config.IncrementalBuild)
            {
                steps.Add(new ResCleanFileStep());
            }

            steps.Add(new ResCollectInfoStep());
            steps.Add(new ResBuildFileStep());
            steps.Add(new ResGeneratePackInfoStep());

            if (config.CopyToStreamingAssets)
            {
                steps.Add(new ResCopyToStreamingAssetStep());
            }

            return steps.ToArray();
        }

        private IBuildStep[] GenerateAppBuildStep(AppBuildConfig config)
        {
            if (!config.Enable)
            {
                return Array.Empty<IBuildStep>();
            }

            var steps = new List<IBuildStep>();

            steps.Add(new AppPrepareStep());
            steps.Add(new AppGenerateProjectStep());
            steps.Add(new AppCompileProjectStep());
            // steps.Add(new AppCleanStep());

            return steps.ToArray();
        }

        private ProjectBuildReport Execute(IBuildStep[] stepList)
        {
            var stopwatch = new Stopwatch();
            stopwatch.Start();

            Log("Start build");
            var buildReport = new ProjectBuildReport();
            buildReport.StartTime = DateTime.Now.ToString(CultureInfo.InvariantCulture);

            buildReport.ErrorInfo = ProjectBuilderUtils.GetAppTargetError(Target, AppConfig.Enable);
            var passedPreflight = buildReport.ErrorInfo == null;
            if (passedPreflight)
            {
                buildReport.ErrorInfo = ExecuteSteps(stepList);
            }
            else
            {
                LogError(buildReport.ErrorInfo);
            }

            stopwatch.Stop();
            buildReport.IsSuccess = buildReport.ErrorInfo == null;
            Log($"Complete build {(buildReport.IsSuccess ? "success" : $"failed({buildReport.ErrorInfo})")} with {stopwatch.ElapsedMilliseconds / 1000f}s.");
            buildReport.ElapsedSeconds = stopwatch.ElapsedMilliseconds / 1000f;
            buildReport.OutputRootPath = GetRootOutputPath();
            buildReport.OutputResPath = GetResOutputPath();
            buildReport.OutputAppPath = GetAppOutputPath();
            buildReport.EndTime = DateTime.Now.ToString(CultureInfo.InvariantCulture);

            if (passedPreflight)
            {
                PostProjectCallback(buildReport);
            }
            return buildReport;
        }

        private string ExecuteSteps(IBuildStep[] stepList)
        {
            PlayerSettings.bundleVersion = Version;

            PreProjectCallback();

            foreach (var step in stepList)
            {
                var sw = new Stopwatch();
                sw.Start();
                Log($"<{step.Name}> start.");
                string error = null;
                try
                {
                    PreStepCallback(step.GetType(), step.Name);
                    step.Execute(this);
                    PostStepCallback(step.GetType(), step.Name);
                }
                catch (Exception ex)
                {
                    error = $"{step.Name} error{Environment.NewLine}{ex.Message}";
                    LogError(error);
                }

                sw.Stop();
                Log($"<{step.Name}> over. status: {(error == null ? "success" : "failed")} with {sw.ElapsedMilliseconds / 1000f}s.");
                if (error != null) return error;
            }
            return null;
        }

        private void PreProjectCallback()
        {
            try
            {
                foreach (var callback in _buildCallbacks)
                {
                    callback?.PreProjectBuild(BuildConfig);
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        private void PostProjectCallback(ProjectBuildReport report)
        {
            try
            {
                foreach (var callback in _buildCallbacks)
                {
                    callback?.PostProjectBuild(BuildConfig, report);
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        private void PreStepCallback(Type stepType, string stepName)
        {
            try
            {
                foreach (var callback in _buildCallbacks)
                {
                    callback?.PreStepBuild(BuildConfig, stepType, stepName);
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        private void PostStepCallback(Type stepType, string stepName)
        {
            try
            {
                foreach (var callback in _buildCallbacks)
                {
                    callback?.PostStepBuild(BuildConfig, stepType, stepName);
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        public void Log(string msg)
        {
            LEditorLog.Info($"[{LiteConst.Tag}] {msg}");
        }

        public void LogError(string msg)
        {
            LEditorLog.Error($"[{LiteConst.Tag}] {msg}");
        }

        public string GetResOutputPath()
        {
            return $"{GetRootOutputPath()}/Res";
        }

        internal string GetBundleCachePath()
        {
            return $"{GetRootOutputPath()}/BundleCache";
        }

        public string GetAppOutputPath()
        {
            return $"{GetRootOutputPath()}/App";
        }

        public string GetRootOutputPath()
        {
            return LiteEditorUtils.GetLiteQuarkRootPath($"Build/{Target}/{Version}/{(AppConfig.IsDevelopmentBuild ? "Debug" : "Release")}");
        }

        public string GetIOSWorkspaceName()
        {
            return "XCodeProject";
        }

        public string GetLegalProductName()
        {
            var legalProductName = AppConfig.ProductName;
            foreach (var c in System.IO.Path.GetInvalidFileNameChars())
            {
                legalProductName = legalProductName.Replace(c, '_');
            }

            return legalProductName.Replace(' ', '_');
        }

        public string[] GetBuildSceneList()
        {
            var names = new List<string>();

            foreach(var scene in EditorBuildSettings.scenes)
            {
                if (scene is { enabled: true })
                {
                    names.Add (scene.path);
                }
            }

            return names.ToArray();
        }
    }
}
