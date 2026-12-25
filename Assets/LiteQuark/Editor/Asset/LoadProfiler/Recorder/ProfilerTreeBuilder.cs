using System.Collections.Generic;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    internal static class ProfilerTreeBuilder
    {
        public static ProfilerDependencyNode Build(ProfilerSession session)
        {
            var root = new ProfilerDependencyNode();
            var bundles = new Dictionary<long, ProfilerRecord>();
            foreach (var record in session.Records)
            {
                if (record.Type == AssetLoadEventType.Bundle) bundles.Add(record.RecordId, record);
            }

            var main = root;
            if (bundles.TryGetValue(session.MainBundleRecordId, out var bundle))
            {
                var expanded = new HashSet<long>();
                main = BuildBundle(bundle, bundles, expanded);
                root.Children.Add(main);
            }

            // 同一次 Asset 提取可以由主包读取和主包缓存命中分别加入。
            foreach (var record in session.Records)
            {
                if (record.Type != AssetLoadEventType.Bundle) main.Children.Add(new ProfilerDependencyNode(record));
            }
            return root;
        }

        private static ProfilerDependencyNode BuildBundle(ProfilerRecord record,
            Dictionary<long, ProfilerRecord> bundles, HashSet<long> expanded)
        {
            if (!expanded.Add(record.RecordId)) return new ProfilerDependencyNode(record, isShared: true);

            var node = new ProfilerDependencyNode(record);
            foreach (var id in record.DependencyRecordIds)
            {
                if (bundles.TryGetValue(id, out var child))
                {
                    node.Children.Add(BuildBundle(child, bundles, expanded));
                }
            }
            return node;
        }
    }
}
