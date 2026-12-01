using System;
using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LiteQuark.Runtime;
using UnityEngine;

namespace LiteQuark.Editor
{
    [TestFixture, Category("manifest")]
    internal sealed class ManifestTests : FrameworkFixture
    {
        [Test, Description("manifest/asset-keys")]
        public void AssetKeys()
        {
            RoundTrip("default.ab", "config.json", "default/config.json", "data/assets/icon.png", "packages/demo/a.txt", "a/b/a/b/d.png");
            ExternalPaths();
            StrictPaths();
            Duplicates();
            LegacyRelative();
            LegacyAmbiguity();
        }

        [Test, Description("manifest/dependency-ids")]
        public void DependencyIds()
        {
            Dependencies();
            InvalidDependencies();
        }

        private static string Key(string relative) => (LiteConst.AssetRootPath + "/" + relative).ToLowerInvariant();
        private static BundleInfo Bundle(int id, string path, string[] assets, params string[] deps) => new(id, path, assets, deps) { Hash = "hash" + id, Size = 1000 + id };
        private static VersionPackInfo Pack(params BundleInfo[] bundles) => new("review", "windows", false, false, bundles);
        private static string Decode(byte[] bytes) => Encoding.UTF8.GetString(LiteConst.SecurityMode ? SecurityUtils.DecryptBytes(bytes, LiteConst.SecurityKey) : bytes);
        private static byte[] Encode(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            return LiteConst.SecurityMode ? SecurityUtils.EncryptBytes(bytes, LiteConst.SecurityKey) : bytes;
        }
        private static void RoundTrip(string bundlePath, params string[] relatives)
        {
            var originals = relatives.Select(Key).ToArray();
            var source = Pack(Bundle(11, bundlePath, (string[])originals.Clone()));
            var bytes = source.ToBinaryData();
            Check(source.BundleList[0].AssetList.SequenceEqual(originals), "Writing keeps every full path unchanged.");
            var stored = LitJson.JsonMapper.ToObject<VersionPackInfo>(Decode(bytes));
            Check(stored.BundleList[0].AssetList.SequenceEqual(originals), "Serialized bytes store full paths without removing any directory.");
            var restored = VersionPackInfo.FromBinaryData(bytes);
            Check(restored.BundleList[0].AssetList.SequenceEqual(originals), "Reading keeps every full path unchanged.");
            restored.Initialize();
            foreach (var path in originals)
                Check(restored.TryGetBundleInfoByAssetKey(path, out var info) && info.BundleID == 11, "Full identity is indexed: " + path);
        }
        private static void ExternalPaths()
        {
            foreach (var bundlePath in new[] { "unrelated.ab", "default.ab", "assets/shared.ab", "a/default.ab" })
            {
                var paths = new[] { "assets/shared/material.mat", Key("a/default/icon.png") };
                var restored = VersionPackInfo.FromBinaryData(Pack(Bundle(7, bundlePath, (string[])paths.Clone())).ToBinaryData());
                restored.Initialize();
                Check(restored.BundleList[0].AssetList.SequenceEqual(paths), "No Bundle-name prefix inference: " + bundlePath);
                Check(restored.GetBundleInfoFromAssetPath("Assets/Shared/Material.mat").BundleID == 7, "Explicit root-external path remains accessible.");
            }
        }
        private static void StrictPaths()
        {
            Check(AssetPath.ResolveProjectAssetPath("Assets\\StandaloneAssets\\Data\\A.txt") == Key("data/a.txt"), "A full project file path produces the same lowercase manifest key with either separator.");
            foreach (var path in new[] { "data/a.txt", "packages/demo/a.txt", "Packages/com.example/a.txt", "Assets", "Assets/folder", "Assets/a.txt/", "Assets/../a.txt" })
            {
                var rejected = false;
                try { AssetPath.ResolveProjectAssetPath(path); } catch (ArgumentException) { rejected = true; }
                Check(rejected, "Strict internal input is rejected: " + path);
            }
            Check(AssetPath.Resolve("packages/demo/a.txt") == Key("packages/demo/a.txt"), "Public input still allows ordinary root-relative packages.");
            Check(AssetPath.Resolve("assets/demo/a.txt") != Key("assets/demo/a.txt"), "Public assets-prefix ambiguity remains explicitly deferred.");
        }
        private static void Dependencies()
        {
            var source = Pack(
                Bundle(7, "ui/main.ab", new[] { Key("ui/main/window.prefab") }, "assets/shared.ab", "default.ab"),
                Bundle(42, "assets/shared.ab", new[] { "assets/shared/material.mat" }, "default.ab"),
                Bundle(105, "default.ab", new[] { Key("config.json"), Key("default/config.json") }));
            source.Initialize();
            var firstAssets = source.BundleList[0].AssetList;
            var deps = source.BundleList[0].DependencyList;
            var assets = source.BundleList.SelectMany(bundle => bundle.AssetList).ToArray();
            var json = source.ToJsonData();
            var bytes = source.ToBinaryData();
            Check(json == Decode(bytes) && json == source.ToJsonData() && json == Decode(source.ToBinaryData()),
                "Repeated JSON and binary exports of the same indexed manifest agree.");
            Check(ReferenceEquals(deps, source.BundleList[0].DependencyList) && deps.SequenceEqual(new[] { "assets/shared.ab", "default.ab" }) &&
                ReferenceEquals(source.GetBundleInfoFromAssetPath(assets[0]), source.BundleList[0]) &&
                ReferenceEquals(source.GetBundleInfoFromBundlePath(deps[0]), source.BundleList[1]),
                "Export preserves the original dependencies and the live asset and bundle indexes.");

            Check(ReferenceEquals(firstAssets, source.BundleList[0].AssetList) && firstAssets.Single() == Key("ui/main/window.prefab"),
                "Export leaves the original asset array intact.");
            var root = LitJson.JsonMapper.ToObject(json);
            Check(root.Keys.Cast<string>().OrderBy(k => k).SequenceEqual(new[] { "IsValid", "Version", "Platform", "HashMode", "FlatMode", "BundleList" }.OrderBy(k => k)),
                "The exported manifest retains its wire fields.");
            var raw = LitJson.JsonMapper.ToObject<VersionPackInfo>(json);
            Check(raw.BundleList[0].DependencyList.SequenceEqual(new[] { "42", "105" }) && raw.BundleList[1].DependencyList.Single() == "105",
                "Serialized dependency IDs retain their order, including sparse IDs.");
            var restored = VersionPackInfo.FromBinaryData(bytes);
            restored.Initialize();
            Check(restored.BundleList[0].DependencyList.SequenceEqual(deps) && restored.BundleList[1].DependencyList.Single() == "default.ab" &&
                restored.BundleList.SelectMany(bundle => bundle.AssetList).SequenceEqual(assets),
                "Import restores the dependency paths and full asset identities.");
            Check(restored.Version == source.Version && restored.Platform == source.Platform &&
                restored.BundleList.All(bundle => bundle.Hash == "hash" + bundle.BundleID && bundle.Size == 1000 + bundle.BundleID),
                "Version and bundle metadata survive the round trip.");
            Check(restored.GetBundleInfoFromAssetPath("config.json")?.BundleID == 105 &&
                restored.GetBundleInfoFromAssetPath("default/config.json")?.BundleID == 105, "Both business-relative asset paths remain indexed.");
        }
        [Test, Description("manifest/bundle-filenames")]
        public void BundleNames()
        {
            foreach (var flat in new[] { false, true })
            foreach (var hash in new[] { false, true })
            {
                var bundle = Bundle(17, "ui/icons.ab", new[] { Key("ui/icon.png") });
                bundle.Hash = "abc123";
                var pack = new VersionPackInfo("names", "windows", hash, flat, new[] { bundle });
                var expectedBuild = flat ? "ui_icons.ab" : "ui/icons.ab";
                var expectedLoad = hash ? (flat ? "ui_icons_abc123.ab" : "ui/icons_abc123.ab") : expectedBuild;
                if (LiteConst.SecurityMode && hash && flat) expectedLoad = "abc123.ab";
                Check(pack.GetBundleFileBuildPath(bundle) == expectedBuild, "Exact build name: hash=" + hash + ", flat=" + flat);
                Check(pack.GetBundleFileLoadPath(bundle) == expectedLoad, "Exact load name follows current SecurityMode: " + expectedLoad);
                Check(pack.GetBundleFileLoadPath(bundle) == expectedLoad && bundle.BundlePath == "ui/icons.ab", "Cache lookup leaves logical Bundle identity unchanged.");
                var restored = VersionPackInfo.FromBinaryData(pack.ToBinaryData());
                Check(restored.HashMode == hash && restored.FlatMode == flat && restored.GetBundleFileBuildPath(restored.BundleList[0]) == expectedBuild && restored.GetBundleFileLoadPath(restored.BundleList[0]) == expectedLoad, "Naming survives manifest round trip.");
            }
            foreach (var ch in "/ \\:*?\"'<>|~#%&@+{}[]")
            {
                var bundle = Bundle(1, "unused.ab", Array.Empty<string>());
                bundle.BundlePath = "prefix" + ch + "suffix.ab";
                var pack = new VersionPackInfo("characters", "windows", false, true, new[] { bundle });
                Check(pack.GetBundleFileBuildPath(bundle) == "prefix_suffix.ab", "Existing flatten character maps to underscore: " + ch);
            }
            var dotted = Bundle(1, "data.v2/icons.ab", Array.Empty<string>());
            Check(new VersionPackInfo("dots", "windows", false, true, new[] { dotted }).GetBundleFileBuildPath(dotted) == "data.v2_icons.ab", "Dots remain intact in flattened names.");
        }

        private static void InvalidDependencies()
        {
            var rejected = false;
            var deps = new[] { "shared.ab", "missing.ab" };
            var pack = Pack(Bundle(1, "ui.ab", new[] { Key("ui/icon.png") }, deps), Bundle(2, "shared.ab", Array.Empty<string>()));
            try { pack.ToBinaryData(); } catch (KeyNotFoundException) { rejected = true; }
            Check(rejected && deps.SequenceEqual(new[] { "shared.ab", "missing.ab" }),
                "An unknown dependency fails export without converting an earlier valid path.");
            deps[1] = "shared.ab";
            Check(VersionPackInfo.FromBinaryData(pack.ToBinaryData()).BundleList[0].DependencyList.SequenceEqual(deps),
                "The same manifest can be exported after correcting the missing dependency.");
            rejected = false;
            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("Dependency ID not found: 999"));
            try { VersionPackInfo.FromBinaryData(Encode(LitJson.JsonMapper.ToJson(Pack(Bundle(1, "ui.ab", new[] { Key("ui/icon.png") }, "999"))))); } catch (KeyNotFoundException) { rejected = true; }
            Check(rejected, "Unknown dependency ID fails during reading.");
        }
        // Fixed wire-format input, deliberately independent of any historical implementation.
        private static VersionPackInfo ReadRelativeFixture(string storedPath)
        {
            var json = "{\"IsValid\":true,\"Version\":\"fixture\",\"Platform\":\"windows\",\"HashMode\":false,\"FlatMode\":false,\"BundleList\":[{\"BundleID\":7,\"BundlePath\":\"data.ab\",\"Hash\":\"\",\"Size\":0,\"AssetList\":[\"" + storedPath + "\"],\"DependencyList\":[]}]}";
            return VersionPackInfo.FromBinaryData(Encode(json));
        }
        private static void LegacyRelative()
        {
            var restored = ReadRelativeFixture("probe.txt");
            Check(restored.BundleList[0].AssetList.Single() == "probe.txt", "New reader deliberately does not restore old relative paths.");
            var rejected = false;
            try { restored.Initialize(); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Ordinary legacy relative content is rejected when indexing; regenerate from sources.");
        }
        private static void LegacyAmbiguity()
        {
            var restored = ReadRelativeFixture("assets/icon.png");
            restored.Initialize();
            Check(restored.BundleList[0].AssetList.Single() == "assets/icon.png", "An ambiguous old token can look like a full project path.");
            Check(!restored.TryGetBundleInfoByAssetKey(Key("data/assets/icon.png"), out _) && restored.TryGetBundleInfoByAssetKey("assets/icon.png", out _), "Without a format marker, parse success cannot establish legacy compatibility (documented limitation).");
        }

        private static void Duplicates()
        {
            var rejected = false;
            try { Pack(Bundle(1, "a.ab", new[] { Key("a.txt"), Key("a.txt").ToUpperInvariant() })).Initialize(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Full-path aliases cannot introduce duplicate resource identities.");
        }
    }
}
