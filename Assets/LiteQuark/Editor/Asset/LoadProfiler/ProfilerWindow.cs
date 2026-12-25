using System.Collections.Generic;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LiteQuark.Editor.LoadProfiler
{
    internal enum ProfilerViewMode
    {
        Sessions,
        Records,
        Hotspots,
        Timeline
    }

    internal sealed class ProfilerWindow : EditorWindow
    {
        private TreeViewState _treeState;
        private ProfilerTreeView _treeView;
        private ProfilerTimelineView _timelineView;
        private SearchField _searchField;
        private readonly List<ProfilerSession> _selectedSessions = new();
        private ProfilerSession _selectedSession;
        private ProfilerRecord _selectedRecord;
        private Vector2 _detailScrollPos;

        private bool _autoRefresh = true;
        private float _refreshTimer;
        private const float RefreshInterval = 0.5f;

        private ProfilerViewMode _selectedViewMode;

        // 全局视图只展示操作本身，保留原会话供切回 Sessions 或 Timeline 时使用。
        internal ProfilerSession DetailSession => _selectedViewMode is ProfilerViewMode.Records or ProfilerViewMode.Hotspots
            ? null : _selectedSession;

        private bool _showAllSessions;

        [MenuItem("Lite/Asset/Profiler")]
        private static void ShowWindow()
        {
            var window = GetWindow<ProfilerWindow>("Profiler");
            window.minSize = new Vector2(1000, 600);
            window.Show();
        }

        private void OnEnable()
        {
            _treeState ??= new TreeViewState();
            _treeView = new ProfilerTreeView(_treeState);
            _timelineView = new ProfilerTimelineView();
            _searchField = new SearchField();

            _treeView.OnItemsSelected += OnTreeViewItemsSelected;
            _timelineView.OnRecordSelected += OnTimelineRecordSelected;
            _treeView.Refresh();

            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        }

        private void OnTreeViewItemsSelected(List<ProfilerTreeItem> items)
        {
            var first = items.Count > 0 ? items[0] : null;
            _selectedSession = first?.Session;
            _selectedRecord = first?.Record;
            _detailScrollPos = Vector2.zero;

            _selectedSessions.Clear();
            foreach (var item in items)
            {
                if (item.Record == null) _selectedSessions.Add(item.Session);
            }
            if (_selectedSessions.Count == 0 && _selectedSession != null) _selectedSessions.Add(_selectedSession);
            if (!_showAllSessions) UpdateTimelineView();
        }

        private void OnTimelineRecordSelected(ProfilerRecord record, ProfilerSession session)
        {
            _selectedSession = session;
            _selectedRecord = record;
            _detailScrollPos = Vector2.zero;
            if (_showAllSessions)
            {
                _selectedSessions.Clear();
                _selectedSessions.Add(session);
            }
            Repaint();
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode || state == PlayModeStateChange.ExitingPlayMode)
            {
                ClearSelection();
                _treeView.Refresh();
                Repaint();
            }
        }

        private void Update()
        {
            if (_autoRefresh && Application.isPlaying)
            {
                _refreshTimer += Time.deltaTime;
                if (_refreshTimer >= RefreshInterval)
                {
                    _refreshTimer = 0;
                    RefreshView();
                    Repaint();
                }
            }
        }

        private void OnGUI()
        {
            DrawToolbar();

            if (!Application.isPlaying)
            {
                DrawNotPlayingMessage();
                return;
            }

            DrawStatistics();

            using (new EditorGUILayout.HorizontalScope())
            {
                // 时间线模式使用不同的布局
                if (_selectedViewMode == ProfilerViewMode.Timeline)
                {
                    DrawTimelineView();
                }
                else
                {
                    DrawTreeView();
                }
                DrawDetailPanel();
            }
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                // Enable/Disable profiler
                var isEnabled = Application.isPlaying && ProfilerCore.Instance.IsEnabled;
                var newEnabled = GUILayout.Toggle(isEnabled, "Enable Profiler", EditorStyles.toolbarButton, GUILayout.Width(100));
                if (newEnabled != isEnabled && Application.isPlaying)
                {
                    ProfilerCore.Instance.SetEnabled(newEnabled);
                    RefreshView();
                }

                GUILayout.Space(10);

                // View mode
                var mode = (ProfilerViewMode)EditorGUILayout.EnumPopup(_selectedViewMode, EditorStyles.toolbarPopup, GUILayout.Width(80));
                if (mode != _selectedViewMode) SetViewMode(mode);

                GUILayout.Space(10);

                // Auto refresh
                _autoRefresh = GUILayout.Toggle(_autoRefresh, "Auto Refresh", EditorStyles.toolbarButton, GUILayout.Width(90));

                // Manual refresh
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(60)))
                {
                    RefreshView();
                }

                GUILayout.Space(10);

                // Clear
                if (GUILayout.Button("Clear", EditorStyles.toolbarButton, GUILayout.Width(50)) && Application.isPlaying)
                {
                    ClearHistory();
                }

                GUILayout.FlexibleSpace();

                // Export
                if (GUILayout.Button("Export", EditorStyles.toolbarDropDown, GUILayout.Width(60)))
                {
                    ShowExportMenu();
                }
            }
        }

        internal void SetViewMode(ProfilerViewMode mode)
        {
            _selectedViewMode = mode;
            if (mode != ProfilerViewMode.Timeline) _treeView.CurrentViewMode = mode;
            RefreshView();
            if (mode != ProfilerViewMode.Timeline && _selectedRecord != null && _selectedSession != null)
            {
                _treeView.SelectRecord(_selectedSession, _selectedRecord);
            }
        }

        private void RefreshView()
        {
            if (_selectedViewMode == ProfilerViewMode.Timeline) UpdateTimelineView();
            else _treeView.Refresh();
        }

        private void ClearSelection()
        {
            _selectedSessions.Clear();
            _selectedSession = null;
            _selectedRecord = null;
            _timelineView.Clear();
            _treeView.SetSelection(System.Array.Empty<int>());
        }

        internal void ClearHistory()
        {
            ProfilerCore.Instance.Clear();
            ClearSelection();
            _treeView.Refresh();
        }

        private void ShowExportMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Export Sessions (JSON)"), false, ExportSessionsJson);
            menu.AddItem(new GUIContent("Export Records (CSV)"), false, ExportRecordsCsv);
            menu.AddItem(new GUIContent("Export Statistics (TXT)"), false, ExportStatistics);
            menu.AddItem(new GUIContent("Export Timeline (HTML)"), false, ExportTimelineHtml);
            menu.ShowAsContext();
        }

        private void ExportSessionsJson()
        {
            var sessions = ProfilerCore.Instance.GetAllSessions();
            if (sessions.Count == 0)
            {
                EditorUtility.DisplayDialog("Export", "No sessions to export.", "OK");
                return;
            }

            var path = EditorUtility.SaveFilePanel("Export Sessions", "", "profiler_sessions", "json");
            if (!string.IsNullOrEmpty(path))
            {
                ProfilerExportUtils.ExportToJson(sessions, path);
            }
        }

        private void ExportRecordsCsv()
        {
            var records = ProfilerCore.Instance.GetAllRecords();
            if (records.Count == 0)
            {
                EditorUtility.DisplayDialog("Export", "No records to export.", "OK");
                return;
            }

            var path = EditorUtility.SaveFilePanel("Export Records", "", "profiler_records", "csv");
            if (!string.IsNullOrEmpty(path))
            {
                ProfilerExportUtils.ExportToCsv(records, path);
            }
        }

        private void ExportStatistics()
        {
            var stats = ProfilerCore.Instance.GetStatistics();
            var path = EditorUtility.SaveFilePanel("Export Statistics", "", "profiler_statistics", "txt");
            if (!string.IsNullOrEmpty(path))
            {
                ProfilerExportUtils.ExportStatistics(stats, path);
            }
        }

        private void ExportTimelineHtml()
        {
            var sessions = ProfilerCore.Instance.GetAllSessions();
            if (sessions.Count == 0)
            {
                EditorUtility.DisplayDialog("Export", "No sessions to export.", "OK");
                return;
            }

            var path = EditorUtility.SaveFilePanel("Export Timeline", "", "profiler_timeline", "html");
            if (!string.IsNullOrEmpty(path))
            {
                ProfilerExportUtils.ExportTimelineHtml(sessions, path);
            }
        }

        private void DrawNotPlayingMessage()
        {
            var rect = new Rect(0, 20, position.width, position.height - 20);
            EditorGUI.DrawRect(rect, new Color(0.2f, 0.2f, 0.2f, 1f));
            GUI.Label(rect, "Enter Play Mode to start profiling", ProfilerStyles.NotPlayingStyle);
        }

        private void DrawStatistics()
        {
            var stats = ProfilerCore.Instance.GetStatistics();

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox, GUILayout.Height(50)))
            {
                DrawStatItem("Records", stats.TotalRecordCount.ToString());
                DrawStatItem("Bundles", $"{stats.BundleCount} (L:{stats.LocalBundleCount} R:{stats.RemoteBundleCount} C:{stats.CachedBundleCount})");
                DrawStatItem("Assets", stats.AssetCount.ToString());
                DrawStatItem("Avg Bundle", $"{stats.AverageBundleDuration:F1}ms");
                DrawStatItem("Avg Asset", $"{stats.AverageAssetDuration:F1}ms");
                DrawStatItem("Loaded File Size", LiteEditorUtils.GetSizeString(stats.TotalSize));
                DrawStatItem("Failed", stats.FailedCount.ToString(), stats.FailedCount > 0 ? ProfilerStyles.ErrorColor : ProfilerStyles.SuccessColor);
            }
        }

        private void DrawStatItem(string label, string value, Color? color = null)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(120)))
            {
                EditorGUILayout.LabelField(label, EditorStyles.miniLabel);
                using (new ColorScope(color ?? Color.white))
                {
                    EditorGUILayout.LabelField(value, EditorStyles.boldLabel);
                }
            }
        }

        private void DrawTreeView()
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
            {
                // Search field
                var searchRect = EditorGUILayout.GetControlRect(false, GUILayout.ExpandWidth(true), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                _treeView.searchString = _searchField.OnGUI(searchRect, _treeView.searchString);

                // Tree view
                var treeRect = EditorGUILayout.GetControlRect(false, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                _treeView.OnGUI(treeRect);
            }
        }

        private void DrawTimelineView()
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
            {
                // 工具栏
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    _showAllSessions = GUILayout.Toggle(_showAllSessions, "Show All Sessions", EditorStyles.toolbarButton, GUILayout.Width(120));
                    if (EditorGUI.EndChangeCheck())
                    {
                        UpdateTimelineView();
                    }

                    GUILayout.FlexibleSpace();
                    GUILayout.Label("Scroll: Zoom | Middle Mouse: Pan | Double-click: Reset", EditorStyles.miniLabel);
                }

                // 时间线视图
                var timelineRect = EditorGUILayout.GetControlRect(false, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                _timelineView.OnGUI(timelineRect);
            }
        }

        private void UpdateTimelineView()
        {
            _timelineView.SetSessions(_showAllSessions ? ProfilerCore.Instance.GetAllSessions() : _selectedSessions);
        }

        private void DrawDetailPanel()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(300), GUILayout.ExpandHeight(true)))
            {
                EditorGUILayout.LabelField("Details", EditorStyles.boldLabel);

                var session = DetailSession;
                var record = _selectedRecord;
                if (session == null && record == null)
                {
                    EditorGUILayout.LabelField("Select an item to view details", EditorStyles.centeredGreyMiniLabel);
                    return;
                }

                _detailScrollPos = EditorGUILayout.BeginScrollView(_detailScrollPos);
                var path = record?.DisplayPath ?? session.RequestPath;
                var state = record == null ? session.State :
                    record.IsSuccess ? ProfilerSessionState.Succeeded : ProfilerSessionState.Failed;
                EditorGUILayout.LabelField("Name", PathUtils.GetFileName(path));
                EditorGUILayout.LabelField("Type", (record?.Type ?? AssetLoadEventType.Session).ToString());
                if (record != null) EditorGUILayout.LabelField("Source", record.Source.ToString());
                if (record == null)
                {
                    EditorGUILayout.LabelField("Duration", $"{session.TotalDuration:F2}ms");
                }
                else
                {
                    var interval = new ProfilerRecordInterval(record, session);
                    EditorGUILayout.LabelField(interval.DurationLabel, $"{interval.Duration:F2}ms");
                    if (interval.IsClipped) EditorGUILayout.LabelField("Full Operation", $"{record.Duration:F2}ms");
                }
                using (new ColorScope(ProfilerStyles.GetStateColor(state)))
                {
                    EditorGUILayout.LabelField("Status", state.ToString());
                }

                var size = record?.Size ?? session.TotalSize;
                if (size > 0) EditorGUILayout.LabelField("Size", LiteEditorUtils.GetSizeString(size));

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Path", EditorStyles.boldLabel);
                EditorGUILayout.SelectableLabel(path, EditorStyles.textField, GUILayout.Height(40));

                if (record?.Dependencies.Length > 0)
                {
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField($"Declared dependencies ({record.Dependencies.Length})", EditorStyles.boldLabel);
                    foreach (var dep in record.Dependencies)
                    {
                        EditorGUILayout.LabelField(PathUtils.GetFileName(dep), EditorStyles.miniLabel);
                    }
                }

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("IDs", EditorStyles.boldLabel);
                if (record != null) EditorGUILayout.LabelField("Record ID", record.RecordId.ToString());
                if (session != null) EditorGUILayout.LabelField("Session ID", session.SessionId.ToString());

                EditorGUILayout.EndScrollView();
            }
        }
    }
}
