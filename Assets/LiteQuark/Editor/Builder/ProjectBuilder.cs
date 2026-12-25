using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
        public BuildAssetBundleOptions ResBuildOptions { get; set; }
        public VersionPackInfo PackInfo { get; set; }
        public UnityEngine.AssetBundleManifest Manifest { get; set; }
        public AssetBundleBuild[] Builds { get; set; } = Array.Empty<AssetBundleBuild>();

        public ProjectBuilder()
        {
        }

        public ProjectBuildReport Build(ProjectBuildConfig buildConfig)
        {
            BuildConfig = buildConfig;
            ResBuildOptions = default;
            PackInfo = null;
            Manifest = null;
            Builds = Array.Empty<AssetBundleBuild>();

            var stepList = GenerateBuildStep(buildConfig);

            return Execute(stepList);
        }

        private IBuildStep[] GenerateBuildStep(ProjectBuildConfig config)
        {
            var stepList = new List<IBuildStep>();

            var resSteps = GenerateResBuildStep(config.ResConfig);
            stepList.Add(new BuilderConfigureStep(resSteps.Length > 0));
            stepList.AddRange(resSteps);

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

            string pendingPath = null;
            for (var i = 0; i < stepList.Length; i++)
            {
                var step = stepList[i];
                var sw = Stopwatch.StartNew();
                Log($"<{step.Name}> start.");
                try
                {
                    InvokeCallbacks(callbacks, nameof(IBuildCallback.PreStepBuild),
                        callback => callback.PreStepBuild(BuildConfig, step.GetType(), step.Name), required: true);
                    // 在首次改动缓存前标记，非增量清理也不能移除该标记。
                    if (pendingPath == null && step is ResCleanFileStep or ResBuildFileStep)
                    {
                        Directory.CreateDirectory(GetRootOutputPath());
                        pendingPath = GetBundlePendingPath();
                        File.Create(pendingPath).Dispose();
                    }
                    step.Execute(this);

                    // 以实际排定的步骤为准，发布和可选的复制都成功后才允许使用清单。
                    if (pendingPath != null && (i == stepList.Length - 1 || stepList[i + 1] is AppPrepareStep))
                    {
                        File.Delete(pendingPath);
                        pendingPath = null;
                    }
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

        private string GetBundlePendingPath() => GetBundleCachePath() + ".pending";

        internal string ResolvePlayerManifestPath()
        {
            var manifestPath = Path.Combine(GetBundleCachePath(), "BundleCache.manifest");
            var pending = File.Exists(GetBundlePendingPath());
            if (!pending && File.Exists(manifestPath)) return manifestPath;

            var versionFile = AppUtils.GetVersionFileName();
            if (File.Exists(Path.Combine(GetResOutputPath(), versionFile)) ||
                File.Exists(PathUtils.GetStreamingAssetsPath(LiteConst.Tag, versionFile)))
            {
                var reason = pending ? "Resource build incomplete" : "Bundle manifest missing";
                throw new InvalidOperationException($"{reason} ({manifestPath}). Rebuild resources before building the App.");
            }
            return null;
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
