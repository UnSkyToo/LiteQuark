using System;
using System.Collections.Generic;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    internal enum ProfilerSessionState
    {
        Pending,
        Succeeded,
        Failed,
        Interrupted
    }

    /// <summary>一次独立的资源或场景请求。不同会话可以引用同一条加载记录。</summary>
    internal sealed class ProfilerSession
    {
        public long SessionId { get; }
        public string RequestPath { get; }
        public Type AssetType { get; }
        public long RequestTimestamp { get; }
        public ProfilerSessionState State { get; private set; }
        public long EndTimestamp => State == ProfilerSessionState.Pending ? ProfilerCore.Timestamp : _endTimestamp;
        public float TotalDuration => EndTimestamp - RequestTimestamp;
        public long MainBundleRecordId { get; internal set; }
        public List<ProfilerRecord> Records { get; } = new();
        // 录制结束前仍可能收到新记录，此时只展示已完成的操作。
        public ProfilerDependencyNode DependencyTree => State == ProfilerSessionState.Pending
            ? null : _dependencyTree ??= ProfilerTreeBuilder.Build(this);
        public int BundleCount => _countedBundles.Count;
        public int AssetCount { get; private set; }
        public long TotalSize { get; private set; }

        private readonly HashSet<string> _countedBundles = new();
        private long _endTimestamp;
        private ProfilerDependencyNode _dependencyTree;

        public ProfilerSession(long id, string path, Type assetType, long timestamp)
        {
            SessionId = id;
            RequestPath = path;
            AssetType = assetType;
            RequestTimestamp = timestamp;
        }

        public void AddRecord(ProfilerRecord record)
        {
            Records.Add(record);
            // 保留每次缓存命中，会话涉及的包数和文件大小只按逻辑路径计一次。
            if (record.Type == AssetLoadEventType.Bundle && _countedBundles.Add(record.BundlePath))
            {
                TotalSize += record.Size;
            }
            if (record.Type == AssetLoadEventType.Asset) AssetCount++;
        }

        public void Complete(ProfilerSessionState state, long timestamp)
        {
            State = state;
            _endTimestamp = timestamp;
        }
    }
}
