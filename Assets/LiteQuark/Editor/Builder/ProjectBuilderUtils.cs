using System;
using System.Collections.Generic;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal static class ProjectBuilderUtils
    {
        internal static string GetAppTargetError(BuildTarget target, bool buildApp)
        {
            if (!buildApp) return null;

            var active = EditorUserBuildSettings.activeBuildTarget;
            if (target is not (BuildTarget.Android or BuildTarget.iOS))
            {
                return $"App builds support Android and iOS. Requested target: {target}. Active target: {active}.";
            }
            if (target != active)
            {
                return $"App build requested {target}, but the active target is {active}. Switch to {target} in Build Settings and wait for compilation, or start Unity with -buildTarget {target}.";
            }
            return null;
        }

        internal static void CopyToStreamingAssets(string resPath, bool cleanDestination)
        {
            var destPath = PathUtils.ConcatPath(Application.streamingAssetsPath, LiteConst.Tag);
            if (cleanDestination)
            {
                PathUtils.DeleteDirectory(destPath);
            }

            PathUtils.CopyDirectory(resPath, destPath);
            AssetDatabase.Refresh();
        }

        internal static IBuildCallback[] CreateBuildCallbackInstance()
        {
            try
            {
                var result = new List<IBuildCallback>();
                var typeList = TypeCache.GetTypesDerivedFrom<IBuildCallback>();

                foreach (var type in typeList)
                {
                    if (Activator.CreateInstance(type) is IBuildCallback instance)
                    {
                        result.Add(instance);
                    }
                }

                return result.ToArray();
            }
            catch (Exception ex)
            {
                LEditorLog.Error(ex.Message);
                return Array.Empty<IBuildCallback>();
            }
        }

        internal static ICustomBuildView CreateCustomBuildView()
        {
            try
            {
                if (TypeCache.GetTypesDerivedFrom<ICustomBuildView>().Count > 0)
                {
                    return Activator.CreateInstance(TypeCache.GetTypesDerivedFrom<ICustomBuildView>()[0]) as ICustomBuildView;
                }

                return null;
            }
            catch (Exception ex)
            {
                LEditorLog.Error(ex.Message);
                return null;
            }
        }
    }
}
