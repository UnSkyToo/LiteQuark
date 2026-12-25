using UnityEditor.IMGUI.Controls;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    internal sealed class ProfilerTreeItem : TreeViewItem
    {
        public ProfilerSession Session { get; }
        public ProfilerRecord Record { get; }
        public long SessionId => Session?.SessionId ?? 0;
        public long RecordId => Record?.RecordId ?? 0;
        public string Path => Record?.DisplayPath ?? Session.RequestPath;
        public float Duration => Record == null ? Session.TotalDuration : new ProfilerRecordInterval(Record, Session).Duration;
        public long Size => Record?.Size ?? Session.TotalSize;
        public AssetLoadEventType LoadType => Record?.Type ?? AssetLoadEventType.Session;
        public AssetLoadEventSource LoadSource => Record?.Source ?? AssetLoadEventSource.Unknown;
        public ProfilerSessionState State => Record == null ? Session.State :
            Record.IsSuccess ? ProfilerSessionState.Succeeded : ProfilerSessionState.Failed;

        // 普通记录从平铺切换为依赖树后仍是同一行，只有重复引用需要区分父节点。
        public (long Session, long Record, long SharedParent) Key => (SessionId, RecordId, _sharedParentId);
        private readonly long _sharedParentId;

        public ProfilerTreeItem(ProfilerSession session, ProfilerRecord record, long sharedParentId = 0)
        {
            Session = session;
            Record = record;
            _sharedParentId = sharedParentId;
            displayName = PathUtils.GetFileName(Path);
            if (Record == null) displayName = $"[{SessionId}] {displayName}";
            if (sharedParentId != 0) displayName += $" [Shared #{RecordId}]";
        }
    }
}
