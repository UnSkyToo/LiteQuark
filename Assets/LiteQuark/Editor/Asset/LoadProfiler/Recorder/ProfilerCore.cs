using System.Collections.Generic;
using System.Diagnostics;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    internal sealed class ProfilerCore : Singleton<ProfilerCore>
    {
        private readonly ProfilerSessionStore _sessionStore = new();
        private readonly ProfilerRecordStore _recordStore = new();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        internal static long Timestamp => Clock.ElapsedMilliseconds;
        private long _nextId;

        public bool IsEnabled { get; private set; }

        public int MaxRecordCount
        {
            get => _recordStore.MaxCount;
            set => _recordStore.MaxCount = value;
        }

        public int MaxSessionCount
        {
            get => _sessionStore.MaxCount;
            set => _sessionStore.MaxCount = value;
        }

        private ProfilerCore()
        {
            SetEnabled(true);
        }

        public void SetEnabled(bool enabled)
        {
            if (IsEnabled == enabled) return;

            IsEnabled = enabled;
            if (enabled)
            {
                AssetLoadEventDispatcher.OnLoadEvent += HandleLoadEvent;
            }
            else
            {
                AssetLoadEventDispatcher.OnLoadEvent -= HandleLoadEvent;
                ClearPending();
            }
        }

        private void ClearPending()
        {
            _recordStore.ClearPending();
            _sessionStore.InterruptActive(Timestamp);
        }

        public void Clear()
        {
            _recordStore.Clear();
            _sessionStore.Clear();
        }

        private void HandleLoadEvent(AssetLoadEventArgs args)
        {
            if (args.TargetType == AssetLoadEventType.SystemClosed)
            {
                ClearPending();
                return;
            }

            if (args.Timing == AssetLoadEventTiming.Link)
            {
                _recordStore.Link(args, _sessionStore);
                return;
            }

            var timestamp = Timestamp;
            if (args.Timing == AssetLoadEventTiming.Begin)
            {
                var id = ++_nextId;
                if (args.TargetType == AssetLoadEventType.Session)
                {
                    _sessionStore.Create(args, id, timestamp);
                }
                else
                {
                    _recordStore.Begin(args, id, timestamp, _sessionStore);
                }
            }
            else if (args.TargetType == AssetLoadEventType.Session)
            {
                // 已打开的场景会在 Scene Begin 前被拒绝，请求与加载共用同一个目标对象。
                if (!args.IsSuccess) _recordStore.DiscardUnstarted(args.Target);
                _sessionStore.Complete(args.Target, args.IsSuccess, timestamp);
            }
            else
            {
                _recordStore.Complete(args, timestamp);
            }
        }

        public List<ProfilerSession> GetAllSessions() => _sessionStore.GetAll();
        public List<ProfilerRecord> GetRecordsByPath(string path) => _recordStore.GetByPath(path);
        public List<ProfilerRecord> GetAllRecords() => _recordStore.GetAll();
        public List<ProfilerRecord> GetRecentRecords(int count) => _recordStore.GetRecent(count);
        public List<ProfilerRecord> GetHotspotRecords(int count) => _recordStore.GetHotspots(count);
        public ProfilerStatistics GetStatistics() => _recordStore.GetStatistics();
    }
}
