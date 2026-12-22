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

        internal static IBuildCallback[] CreateBuildCallbacks()
        {
            var result = new List<IBuildCallback>();
            foreach (var type in TypeCache.GetTypesDerivedFrom<IBuildCallback>())
            {
                if (type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                try
                {
                    result.Add((IBuildCallback)Activator.CreateInstance(type));
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Cannot create build callback {type.FullName}: {ex.GetBaseException().Message}", ex);
                }
            }
            return result.ToArray();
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
