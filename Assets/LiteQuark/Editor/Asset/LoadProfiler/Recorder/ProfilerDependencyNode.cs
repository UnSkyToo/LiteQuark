using System.Collections.Generic;

namespace LiteQuark.Editor.LoadProfiler
{
    /// <summary>会话内的展示节点。同一记录可在多条依赖路径下出现，只展开一次。</summary>
    internal sealed class ProfilerDependencyNode
    {
        public ProfilerRecord Record { get; }
        public bool IsShared { get; }
        public List<ProfilerDependencyNode> Children { get; } = new();

        public ProfilerDependencyNode(ProfilerRecord record = null, bool isShared = false)
        {
            Record = record;
            IsShared = isShared;
        }
    }
}
