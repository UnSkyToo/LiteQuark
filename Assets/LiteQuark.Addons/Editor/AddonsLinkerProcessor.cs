using System.IO;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEditor.UnityLinker;

namespace LiteQuark.Editor
{
    internal sealed class AddonsLinkerProcessor : IUnityLinkerProcessor
    {
        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            // Unity discovers link.xml under Assets automatically. UPM requires its physical path.
            var package = PackageInfo.FindForAssembly(typeof(AddonsLinkerProcessor).Assembly);
            return package == null ? null : Path.Combine(package.resolvedPath, "Runtime", "link.xml");
        }
    }
}
