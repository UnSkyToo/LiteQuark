using System;
using System.Collections.Generic;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    /// <summary>一次实际加载或缓存访问，完成后由历史记录和所有等待它的会话共享。</summary>
    internal sealed class ProfilerRecord
    {
        public long RecordId { get; }
        public string AssetPath { get; }
        public Type AssetType { get; }
        public string BundlePath { get; }
        public AssetLoadEventSource Source { get; }
        public AssetLoadEventType Type { get; }
        public long StartTimestamp { get; }
        public long EndTimestamp { get; private set; }
        public float Duration => EndTimestamp - StartTimestamp;
        public long Size { get; private set; }
        public bool IsSuccess { get; private set; }
        public string ErrorMessage { get; private set; }
        public string DisplayPath => Type == AssetLoadEventType.Bundle ? BundlePath : AssetPath;

        // 清单中的声明与这轮实际等待的操作分开记录。命中缓存时只保留声明。
        public string[] Dependencies { get; }
        public IReadOnlyList<long> DependencyRecordIds => _dependencyRecordIds ?? (IReadOnlyList<long>)Array.Empty<long>();
        private List<long> _dependencyRecordIds;

        public ProfilerRecord(AssetLoadEventArgs args, long id, long timestamp)
        {
            RecordId = id;
            AssetPath = args.AssetPath;
            AssetType = args.AssetType;
            BundlePath = args.BundlePath;
            Type = args.TargetType;
            var remote = Type == AssetLoadEventType.Bundle && LiteRuntime.Setting?.Asset?.BundleMode == BundleLoadMode.Remote;
            Source = args.IsCached ? AssetLoadEventSource.Cached :
                remote ? AssetLoadEventSource.Remote : AssetLoadEventSource.Local;
            Dependencies = args.Dependencies;
            StartTimestamp = timestamp;
        }

        internal void AddDependency(long id) => (_dependencyRecordIds ??= new List<long>()).Add(id);

        internal void Complete(AssetLoadEventArgs args, long timestamp)
        {
            EndTimestamp = timestamp;
            IsSuccess = args.IsSuccess;
            Size = args.FileSize;
            ErrorMessage = args.ErrorMessage;
        }
    }
}
