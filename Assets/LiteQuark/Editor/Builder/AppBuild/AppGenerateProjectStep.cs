using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace LiteQuark.Editor
{
    /// <summary>
    /// Generate project
    /// </summary>
    internal sealed class AppGenerateProjectStep : IBuildStep
    {
        public string Name => "App Generate Project Step";

        public void Execute(ProjectBuilder builder)
        {
            var outputPath = builder.GetAppOutputPath();
            Directory.CreateDirectory(outputPath);

            var outputName = builder.Target == BuildTarget.Android ? GetAndroidFileName(builder) : builder.GetIOSWorkspaceName();
            var options = CreateBuildPlayerOptions(builder, $"{outputPath}/{outputName}");
            var report = BuildPipeline.BuildPlayer(options);
            if (report == null)
            {
                throw new InvalidOperationException($"BuildPlayer returned no report for {builder.Target}.");
            }
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException($"BuildPlayer for {builder.Target} ended with {report.summary.result}. {report.SummarizeErrors()}");
            }

            AssetDatabase.Refresh();
        }

        internal static BuildPlayerOptions CreateBuildPlayerOptions(ProjectBuilder builder, string locationPathName)
        {
            var cachePath = builder.GetBundleCachePath();
            var manifestPath = Path.Combine(cachePath, Path.GetFileName(cachePath) + ".manifest");
            return new BuildPlayerOptions
            {
                target = builder.Target,
                targetGroup = BuildPipeline.GetBuildTargetGroup(builder.Target),
                options = builder.AppConfig.Options,
                locationPathName = locationPathName,
                scenes = builder.GetBuildSceneList(),
                assetBundleManifestPath = File.Exists(manifestPath) ? manifestPath : null
            };
        }

        private static string GetAndroidFileName(ProjectBuilder builder)
        {
            var time = DateTime.Now;
            return $"{builder.GetLegalProductName()}_Android_{(builder.AppConfig.IsDevelopmentBuild ? "Debug" : "Release")}_{builder.Version}_{builder.AppConfig.BuildCode}_{time.Month:00}{time.Day:00}_{time.Hour:00}{time.Minute:00}.{(builder.AppConfig.IsAAB ? "aab" : "apk")}";
        }
    }
}
