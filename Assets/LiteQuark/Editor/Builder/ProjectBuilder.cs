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

        public ProjectBuilder()
        {
        }

        public ProjectBuildReport Build(ProjectBuildConfig buildConfig)
        {
            BuildConfig = buildConfig;
            Collector = new ResCollector();
            Manifest = null;
            Builds = Array.Empty<AssetBundleBuild>();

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
            var stopwatch = Stopwatch.StartNew();

            Log("Start build");
            var buildReport = new ProjectBuildReport();
            buildReport.StartTime = DateTime.Now.ToString(CultureInfo.InvariantCulture);

            var callbacks = Array.Empty<IBuildCallback>();
            buildReport.ErrorInfo = ProjectBuilderUtils.GetAppTargetError(Target, AppConfig.Enable);
            if (buildReport.ErrorInfo == null)
            {
                try
                {
                    callbacks = ProjectBuilderUtils.CreateBuildCallbacks();
                    ExecuteSteps(stepList, callbacks);
                }
                catch (Exception ex)
                {
                    buildReport.ErrorInfo = ex.Message;
                    LogError(ex.ToString());
                }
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

            InvokeCallbacks(callbacks, nameof(IBuildCallback.PostProjectBuild),
                callback => callback.PostProjectBuild(BuildConfig, buildReport), required: false);
            return buildReport;
        }

        private void ExecuteSteps(IBuildStep[] stepList, IBuildCallback[] callbacks)
        {
            PlayerSettings.bundleVersion = Version;
            InvokeCallbacks(callbacks, nameof(IBuildCallback.PreProjectBuild),
                callback => callback.PreProjectBuild(BuildConfig), required: true);

            foreach (var step in stepList)
            {
                var sw = Stopwatch.StartNew();
                Log($"<{step.Name}> start.");
                try
                {
                    InvokeCallbacks(callbacks, nameof(IBuildCallback.PreStepBuild),
                        callback => callback.PreStepBuild(BuildConfig, step.GetType(), step.Name), required: true);
                    step.Execute(this);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{step.Name} error{Environment.NewLine}{ex.Message}", ex);
                }

                InvokeCallbacks(callbacks, nameof(IBuildCallback.PostStepBuild),
                    callback => callback.PostStepBuild(BuildConfig, step.GetType(), step.Name), required: false);
                sw.Stop();
                Log($"<{step.Name}> over. status: success with {sw.ElapsedMilliseconds / 1000f}s.");
            }
        }

        private void InvokeCallbacks(IBuildCallback[] callbacks, string phase, Action<IBuildCallback> invoke, bool required)
        {
            foreach (var callback in callbacks)
            {
                try
                {
                    invoke(callback);
                }
                catch (Exception ex)
                {
                    var name = $"{callback.GetType().FullName}.{phase}";
                    if (required)
                    {
                        throw new InvalidOperationException($"{name} failed: {ex.Message}", ex);
                    }
                    LogError($"{name} failed: {ex}");
                }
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
