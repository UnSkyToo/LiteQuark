using System;
using System.Collections.Generic;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    internal sealed class ProfilerSessionStore
    {
        // 请求用 Asset Lease 或 SceneInfoCache 标识，历史只保留已结束的观察。
        private readonly Dictionary<object, ProfilerSession> _activeSessions = new();
        private readonly Queue<ProfilerSession> _history = new();
        private int _maxCount = 100;

        public int MaxCount
        {
            get => _maxCount;
            set
            {
                _maxCount = Math.Max(0, value);
                TrimHistory();
            }
        }

        public void Create(AssetLoadEventArgs args, long id, long timestamp)
        {
            _activeSessions.Add(args.Target, new ProfilerSession(id, args.AssetPath, args.AssetType, timestamp));
        }

        public ProfilerSession GetActive(object request) => _activeSessions.GetValueOrDefault(request);

        public void Complete(object request, bool success, long timestamp)
        {
            if (!_activeSessions.Remove(request, out var session)) return;
            Archive(session, success ? ProfilerSessionState.Succeeded : ProfilerSessionState.Failed, timestamp);
        }

        public void InterruptActive(long timestamp)
        {
            foreach (var session in _activeSessions.Values)
            {
                Archive(session, ProfilerSessionState.Interrupted, timestamp);
            }
            _activeSessions.Clear();
        }

        private void Archive(ProfilerSession session, ProfilerSessionState state, long timestamp)
        {
            session.Complete(state, timestamp);
            _history.Enqueue(session);
            TrimHistory();
        }

        private void TrimHistory()
        {
            while (_history.Count > _maxCount) _history.Dequeue();
        }

        public List<ProfilerSession> GetAll()
        {
            // 历史按结束顺序淘汰，展示和导出按请求发起顺序排列。
            var sessions = new List<ProfilerSession>(_history.Count + _activeSessions.Count);
            sessions.AddRange(_history);
            sessions.AddRange(_activeSessions.Values);
            sessions.Sort((a, b) => a.SessionId.CompareTo(b.SessionId));
            return sessions;
        }

        public void Clear()
        {
            _history.Clear();
            _activeSessions.Clear();
        }
    }
}
