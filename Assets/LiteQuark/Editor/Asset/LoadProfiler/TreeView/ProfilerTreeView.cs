using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LiteQuark.Editor.LoadProfiler
{
    internal class ProfilerTreeView : UnityEditor.IMGUI.Controls.TreeView
    {
        public event Action<List<ProfilerTreeItem>> OnItemsSelected;

        public ProfilerViewMode CurrentViewMode { get; set; } = ProfilerViewMode.Sessions;

        private readonly Dictionary<int, ProfilerTreeItem> _itemCacheMap = new();
        private int _durationSortedAscendingType; // 0=default, 1=ascending, -1=descending

        public ProfilerTreeView(TreeViewState state)
            : base(state, CreateHeader())
        {
            multiColumnHeader.sortingChanged += OnHeaderSortingChanged;
            showAlternatingRowBackgrounds = true;
            rowHeight = 20;
        }

        private static MultiColumnHeader CreateHeader()
        {
            var columns = new[]
            {
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Name"),
                    width = 250,
                    minWidth = 100,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Type"),
                    width = 60,
                    minWidth = 40,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Source"),
                    width = 60,
                    minWidth = 40,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Duration (ms)"),
                    width = 100,
                    minWidth = 60,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Size"),
                    width = 80,
                    minWidth = 50,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Status"),
                    width = 90,
                    minWidth = 40,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Path"),
                    width = 300,
                    minWidth = 100,
                    canSort = false,
                },
            };

            var state = new MultiColumnHeaderState(columns);
            return new MultiColumnHeader(state);
        }

        public void Refresh()
        {
            var selected = GetSelection().Where(_itemCacheMap.ContainsKey).Select(id => _itemCacheMap[id].Key).ToArray();
            var expanded = GetExpanded().Where(_itemCacheMap.ContainsKey).Select(id => _itemCacheMap[id].Key).ToArray();
            Reload();
            if (selected.Length == 0 && expanded.Length == 0) return;

            var ids = _itemCacheMap.Values.ToDictionary(item => item.Key, item => item.id);
            SetExpanded(expanded.Where(ids.ContainsKey).Select(key => ids[key]).ToArray());
            SetSelection(selected.Where(ids.ContainsKey).Select(key => ids[key]).ToArray());
        }

        protected override TreeViewItem BuildRoot()
        {
            var root = new TreeViewItem { id = 0, depth = -1, displayName = "Root" };
            _itemCacheMap.Clear();
            var items = new List<TreeViewItem>();
            if (Application.isPlaying)
            {
                if (CurrentViewMode == ProfilerViewMode.Sessions)
                {
                    BuildSessionView(items);
                }
                else
                {
                    var hotspots = CurrentViewMode == ProfilerViewMode.Hotspots;
                    var records = hotspots ? ProfilerCore.Instance.GetHotspotRecords(50) : ProfilerCore.Instance.GetRecentRecords(500);
                    if (!hotspots && _durationSortedAscendingType == 0) records.Reverse();
                    foreach (var record in records) items.Add(CreateItem(null, record));
                    if (!hotspots) SortByDuration(items);
                }
            }
            SetupParentsAndChildrenFromDepths(root, items);
            return root;
        }

        private ProfilerTreeItem CreateItem(ProfilerSession session, ProfilerRecord record, ProfilerTreeItem parent = null, bool shared = false)
        {
            var item = new ProfilerTreeItem(session, record, shared ? parent.RecordId : 0)
            {
                id = _itemCacheMap.Count + 1,
                depth = parent == null ? 0 : parent.depth + 1
            };
            parent?.AddChild(item);
            _itemCacheMap.Add(item.id, item);
            return item;
        }

        private void SortByDuration(List<TreeViewItem> items)
        {
            if (_durationSortedAscendingType == 0 || items == null) return;
            items.Sort((a, b) => _durationSortedAscendingType *
                ((ProfilerTreeItem)a).Duration.CompareTo(((ProfilerTreeItem)b).Duration));
        }

        private void BuildSessionView(List<TreeViewItem> items)
        {
            var sessions = ProfilerCore.Instance.GetAllSessions();
            if (_durationSortedAscendingType == 0) sessions.Reverse();
            else
            {
                // 一次排序对所有进行中的请求使用同一时刻。
                var now = ProfilerCore.Timestamp;
                long Duration(ProfilerSession session) => (session.State == ProfilerSessionState.Pending
                    ? now : session.EndTimestamp) - session.RequestTimestamp;
                sessions.Sort((a, b) => _durationSortedAscendingType * Duration(a).CompareTo(Duration(b)));
            }

            foreach (var session in sessions)
            {
                var sessionItem = CreateItem(session, null);
                items.Add(sessionItem);

                var tree = session.DependencyTree;
                if (tree != null && tree.Children.Count > 0)
                {
                    AddDependencyNodeChildren(sessionItem, tree);
                    continue;
                }

                foreach (var record in session.Records) CreateItem(session, record, sessionItem);
                SortByDuration(sessionItem.children);
            }
        }

        private void AddDependencyNodeChildren(ProfilerTreeItem parent, ProfilerDependencyNode node)
        {
            foreach (var child in node.Children)
            {
                var item = CreateItem(parent.Session, child.Record, parent, child.IsShared);
                if (child.Children.Count > 0) AddDependencyNodeChildren(item, child);
            }
            SortByDuration(parent.children);
        }

        protected override void RowGUI(RowGUIArgs args)
        {
            if (args.item is not ProfilerTreeItem item)
            {
                return;
            }

            for (var i = 0; i < args.GetNumVisibleColumns(); i++)
            {
                var rect = args.GetCellRect(i);
                var columnIndex = args.GetColumn(i);

                switch (columnIndex)
                {
                    case 0: // Name
                        rect.xMin += GetContentIndent(item);
                        var color = item.State == ProfilerSessionState.Failed ? ProfilerStyles.ErrorColor : ProfilerStyles.GetLoadTypeColor(item.LoadType);
                        using (new ColorScope(color))
                        {
                            EditorGUI.LabelField(rect, item.displayName);
                        }
                        break;
                    case 1: // Type
                        EditorGUI.LabelField(rect, item.LoadType.ToString());
                        break;
                    case 2: // Source
                        using (new ColorScope(ProfilerStyles.GetLoadSourceColor(item.LoadSource)))
                        {
                            EditorGUI.LabelField(rect, item.LoadSource.ToString());
                        }
                        break;
                    case 3: // Duration
                        var duration = item.Duration;
                        using (new ColorScope(GetDurationColor(duration)))
                        {
                            EditorGUI.LabelField(rect, $"{duration:F1}");
                        }
                        break;
                    case 4: // Size
                        EditorGUI.LabelField(rect, item.Size > 0 ? LiteEditorUtils.GetSizeString(item.Size) : "-");
                        break;
                    case 5: // Status
                        using (new ColorScope(ProfilerStyles.GetStateColor(item.State)))
                        {
                            EditorGUI.LabelField(rect, item.State.ToString());
                        }
                        break;
                    case 6: // Path
                        EditorGUI.LabelField(rect, item.Path);
                        break;
                }
            }
        }

        private Color GetDurationColor(float duration)
        {
            if (duration < 10) return Color.green;
            if (duration < 50) return Color.yellow;
            if (duration < 100) return new Color(1f, 0.6f, 0f);
            return ProfilerStyles.ErrorColor;
        }

        private void OnHeaderSortingChanged(MultiColumnHeader header)
        {
            // Hotspots 模式不支持排序（已经是按耗时降序）
            if (CurrentViewMode == ProfilerViewMode.Hotspots)
            {
                return;
            }

            if (header.sortedColumnIndex == 3) // Duration column
            {
                _durationSortedAscendingType = header.IsSortedAscending(3) ? 1 : -1;
            }
            else
            {
                // 其他列点击时清除排序状态
                _durationSortedAscendingType = 0;
            }
            Refresh();
        }

        protected override void SelectionChanged(IList<int> selectedIds)
        {
            base.SelectionChanged(selectedIds);
            OnItemsSelected?.Invoke(selectedIds.Where(_itemCacheMap.ContainsKey).Select(id => _itemCacheMap[id]).ToList());
        }

        protected override bool DoesItemMatchSearch(TreeViewItem item, string search)
        {
            if (string.IsNullOrEmpty(search))
            {
                return true;
            }

            if (item is ProfilerTreeItem profilerItem)
            {
                var lowerSearch = search.ToLowerInvariant();
                return profilerItem.displayName.ToLowerInvariant().Contains(lowerSearch) ||
                       profilerItem.Path.ToLowerInvariant().Contains(lowerSearch);
            }

            return base.DoesItemMatchSearch(item, search);
        }

        public void SelectRecord(ProfilerSession session, ProfilerRecord record)
        {
            var sessionId = CurrentViewMode == ProfilerViewMode.Sessions ? session.SessionId : 0;
            var selected = GetSelection();
            if (selected.Count == 1 && _itemCacheMap.TryGetValue(selected[0], out var current) &&
                current.SessionId == sessionId && current.Record == record) return;

            foreach (var item in _itemCacheMap.Values)
            {
                if (item.Key != (sessionId, record.RecordId, 0L)) continue;
                SetSelection(new[] { item.id }, TreeViewSelectionOptions.RevealAndFrame);
                return;
            }
            SetSelection(Array.Empty<int>());
        }
    }
}
