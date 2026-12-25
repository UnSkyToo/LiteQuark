using System;
using System.Collections.Generic;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    internal sealed class ProfilerRecordStore
    {
        private sealed class PendingRecord
        {
            public ProfilerRecord Record;
            public object InitialOwner;
            private HashSet<ProfilerSession> _waitingSessions = new();
            private List<PendingRecord> _children;

            public void AddDependency(PendingRecord child)
            {
                // 引用本轮操作。即使同一个 Cache 已重试，也不会把旧的等待关系转给新记录。
                (_children ??= new List<PendingRecord>()).Add(child);
                Record.AddDependency(child.Record.RecordId);
                foreach (var session in _waitingSessions) child.Subscribe(session);
            }

            public void Subscribe(ProfilerSession session)
            {
                // 已结束的子操作不再接受晚加入的请求。共享操作只向同一会话交付一次。
                if (_waitingSessions == null || !_waitingSessions.Add(session) || _children == null) return;
                foreach (var child in _children) child.Subscribe(session);
            }

            public void Complete(AssetLoadEventArgs args, long timestamp)
            {
                Record.Complete(args, timestamp);
                foreach (var session in _waitingSessions) session.AddRecord(Record);
                _waitingSessions = null;
                _children = null;
            }
        }

        private readonly List<ProfilerRecord> _records = new();
        private readonly Dictionary<object, PendingRecord> _pending = new();

        public int MaxCount { get; set; } = 1000;

        public void Link(AssetLoadEventArgs args, ProfilerSessionStore sessions)
        {
            if (!_pending.TryGetValue(args.Target, out var pending))
            {
                // 首次加载和缓存命中时，Link 先于 Begin。中途开启录制时可能只收到 Link 和 End。
                _pending.Add(args.Target, new PendingRecord { InitialOwner = args.Owner });
            }
            else if (pending.Record != null)
            {
                Attach(args.Owner, pending, sessions);
            }
        }

        public void Begin(AssetLoadEventArgs args, long id, long timestamp, ProfilerSessionStore sessions)
        {
            if (!_pending.TryGetValue(args.Target, out var pending))
            {
                pending = new PendingRecord();
                _pending.Add(args.Target, pending);
            }

            pending.Record = new ProfilerRecord(args, id, timestamp);
            if (pending.InitialOwner == null) return;
            var owner = pending.InitialOwner;
            pending.InitialOwner = null;
            Attach(owner, pending, sessions);
        }

        private void Attach(object owner, PendingRecord pending, ProfilerSessionStore sessions)
        {
            var session = sessions.GetActive(owner);
            if (session != null)
            {
                if (pending.Record.Type == AssetLoadEventType.Bundle) session.MainBundleRecordId = pending.Record.RecordId;
                pending.Subscribe(session);
            }
            else if (pending.Record.Type == AssetLoadEventType.Bundle && _pending.TryGetValue(owner, out var parent) && parent.Record != null)
            {
                parent.AddDependency(pending);
            }
        }

        public void Complete(AssetLoadEventArgs args, long timestamp)
        {
            if (!_pending.Remove(args.Target, out var pending) || pending.Record == null) return;
            pending.Complete(args, timestamp);
            _records.Add(pending.Record);
            if (_records.Count > MaxCount)
            {
                _records.RemoveRange(0, _records.Count - MaxCount);
            }
        }

        public void DiscardUnstarted(object target)
        {
            if (_pending.TryGetValue(target, out var pending) && pending.Record == null) _pending.Remove(target);
        }

        /// <summary>
        /// 根据路径查询记录
        /// </summary>
        public List<ProfilerRecord> GetByPath(string path)
        {
            var result = new List<ProfilerRecord>();
            foreach (var record in _records)
            {
                if (record.AssetPath == path || record.BundlePath == path)
                {
                    result.Add(record);
                }
            }
            return result;
        }

        /// <summary>
        /// 获取所有记录
        /// </summary>
        public List<ProfilerRecord> GetAll()
        {
            return new List<ProfilerRecord>(_records);
        }

        /// <summary>
        /// 获取最近的记录
        /// </summary>
        public List<ProfilerRecord> GetRecent(int count)
        {
            var result = new List<ProfilerRecord>();
            var startIndex = Math.Max(0, _records.Count - count);
            for (var i = startIndex; i < _records.Count; i++)
            {
                result.Add(_records[i]);
            }
            return result;
        }

        /// <summary>
        /// 获取耗时最长的记录
        /// </summary>
        public List<ProfilerRecord> GetHotspots(int count)
        {
            var sorted = new List<ProfilerRecord>(_records);
            sorted.Sort((a, b) => b.Duration.CompareTo(a.Duration));
            return sorted.GetRange(0, Math.Min(count, sorted.Count));
        }

        /// <summary>
        /// 计算统计信息
        /// </summary>
        public ProfilerStatistics GetStatistics()
        {
            var stats = new ProfilerStatistics();

            foreach (var record in _records)
            {
                stats.TotalRecordCount++;
                stats.TotalDuration += record.Duration;

                switch (record.Type)
                {
                    case AssetLoadEventType.Bundle:
                        stats.BundleCount++;
                        if (record.IsSuccess && record.Source != AssetLoadEventSource.Cached)
                        {
                            stats.TotalSize += record.Size;
                        }
                        stats.BundleTotalDuration += record.Duration;
                        switch (record.Source)
                        {
                            case AssetLoadEventSource.Remote:
                                stats.RemoteBundleCount++;
                                break;
                            case AssetLoadEventSource.Local:
                                stats.LocalBundleCount++;
                                break;
                            case AssetLoadEventSource.Cached:
                                stats.CachedBundleCount++;
                                break;
                        }
                        break;
                    case AssetLoadEventType.Asset:
                        stats.AssetCount++;
                        stats.AssetTotalDuration += record.Duration;
                        break;
                    case AssetLoadEventType.Scene:
                        stats.SceneCount++;
                        stats.SceneTotalDuration += record.Duration;
                        break;
                }

                if (!record.IsSuccess) stats.FailedCount++;
            }

            if (stats.BundleCount > 0)
                stats.AverageBundleDuration = stats.BundleTotalDuration / stats.BundleCount;
            if (stats.AssetCount > 0)
                stats.AverageAssetDuration = stats.AssetTotalDuration / stats.AssetCount;
            if (stats.SceneCount > 0)
                stats.AverageSceneDuration = stats.SceneTotalDuration / stats.SceneCount;

            return stats;
        }

        /// <summary>
        /// 清空所有数据
        /// </summary>
        public void Clear()
        {
            _records.Clear();
            ClearPending();
        }

        /// <summary>
        /// 清空 Pending 记录（禁用时调用）
        /// </summary>
        public void ClearPending() => _pending.Clear();
    }
}
