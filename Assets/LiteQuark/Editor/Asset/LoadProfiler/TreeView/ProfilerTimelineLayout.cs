using System;
using System.Collections.Generic;

namespace LiteQuark.Editor.LoadProfiler
{
    /// <summary>窗口和 HTML 共用的会话时间线。每个操作单独占一行，原始记录保持不变。</summary>
    internal sealed class ProfilerTimelineLayout
    {
        public readonly ProfilerSession Session;
        public readonly long EndTimestamp;
        public readonly List<ProfilerRecordInterval> Rows;

        public ProfilerTimelineLayout(ProfilerSession session)
        {
            Session = session;
            EndTimestamp = session.EndTimestamp;
            Rows = new List<ProfilerRecordInterval>(session.Records.Count);
            foreach (var record in session.Records)
            {
                Rows.Add(new ProfilerRecordInterval(record, session));
            }
            Rows.Sort((a, b) => a.StartTimestamp == b.StartTimestamp
                ? a.Record.RecordId.CompareTo(b.Record.RecordId)
                : a.StartTimestamp.CompareTo(b.StartTimestamp));
        }
    }

    /// <summary>同一操作在指定会话中的时间区间。全局视图保留完整区间。</summary>
    internal readonly struct ProfilerRecordInterval
    {
        public readonly ProfilerRecord Record;
        public readonly long StartTimestamp;
        public readonly long EndTimestamp;

        public long Duration => EndTimestamp - StartTimestamp;
        public bool IsClipped => StartTimestamp != Record.StartTimestamp || EndTimestamp != Record.EndTimestamp;
        public string DurationLabel => IsClipped ? "In Session" : "Duration";

        public ProfilerRecordInterval(ProfilerRecord record, ProfilerSession session)
        {
            Record = record;
            StartTimestamp = session == null ? record.StartTimestamp : Math.Max(record.StartTimestamp, session.RequestTimestamp);
            EndTimestamp = session == null ? record.EndTimestamp : Math.Min(record.EndTimestamp, session.EndTimestamp);
        }
    }
}
