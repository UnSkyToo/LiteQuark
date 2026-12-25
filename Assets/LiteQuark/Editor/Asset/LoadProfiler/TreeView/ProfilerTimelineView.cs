using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using LiteQuark.Runtime;

namespace LiteQuark.Editor.LoadProfiler
{
    /// <summary>
    /// 时间线视图，以甘特图形式展示资源加载过程
    /// </summary>
    internal sealed class ProfilerTimelineView
    {
        public event Action<ProfilerRecord, ProfilerSession> OnRecordSelected;

        private const float RowHeight = 20f;
        private const float HeaderHeight = 30f;
        private const float LeftMargin = 150f;
        private const float MinBarWidth = 6f;
        private const float SessionHeaderHeight = 24f;

        private Vector2 _scrollPosition;
        private float _zoom = 1f;
        private float _panOffset;
        private long _selectedSessionId;
        private ProfilerRecord _selectedRecord;
        private ProfilerRecordInterval? _hoveredRow;

        // 多 Session 支持
        private bool _multiSessionMode;

        // 时间范围
        private long _timeRangeStart;
        private float _contentHeight;
        private long _duration;
        private float TimeRangeDuration => Math.Max(1, _duration);

        // 缓存的绘制数据
        private readonly List<ProfilerTimelineLayout> _sessionGroups = new();

        public void Clear()
        {
            _selectedRecord = null;
            _hoveredRow = null;
            SetSessions(Array.Empty<ProfilerSession>());
        }

        public void SetSessions(IReadOnlyList<ProfilerSession> sessions)
        {
            _sessionGroups.Clear();
            _multiSessionMode = sessions.Count > 1;

            _timeRangeStart = long.MaxValue;
            var timeEnd = long.MinValue;
            _contentHeight = 0f;
            foreach (var session in sessions)
            {
                if (session.Records.Count == 0) continue;
                var group = new ProfilerTimelineLayout(session);
                _sessionGroups.Add(group);
                _timeRangeStart = Math.Min(_timeRangeStart, session.RequestTimestamp);
                timeEnd = Math.Max(timeEnd, group.EndTimestamp);
                _contentHeight += group.Rows.Count * RowHeight + (_multiSessionMode ? SessionHeaderHeight : 0);
            }
            _duration = _sessionGroups.Count == 0 ? 0 : timeEnd - _timeRangeStart;
        }

        public void OnGUI(Rect rect)
        {
            if (_sessionGroups.Count == 0)
            {
                DrawEmptyMessage(rect);
                return;
            }

            // 处理输入
            HandleInput(rect);

            // 绘制背景
            EditorGUI.DrawRect(rect, ProfilerStyles.TimelineBackground);

            // 计算内容区域
            var headerRect = new Rect(rect.x, rect.y, rect.width - 16, HeaderHeight);
            var contentRect = new Rect(rect.x, rect.y + HeaderHeight, rect.width, rect.height - HeaderHeight);

            // 绘制时间轴刻度
            DrawTimeAxis(headerRect);

            var scrollViewRect = new Rect(0, 0, contentRect.width - 16, _contentHeight + RowHeight);

            _scrollPosition = GUI.BeginScrollView(contentRect, _scrollPosition, scrollViewRect);
            DrawRecordBars(scrollViewRect);
            GUI.EndScrollView();

            // 绘制悬停提示
            if (_hoveredRow is { } row)
            {
                DrawTooltip(rect, row);
            }
        }

        private void DrawEmptyMessage(Rect rect)
        {
            EditorGUI.DrawRect(rect, ProfilerStyles.TimelineBackground);
            GUI.Label(rect, "Select a session to view timeline", ProfilerStyles.NotPlayingStyle);
        }

        private void DrawTimeAxis(Rect rect)
        {
            // 绘制背景
            EditorGUI.DrawRect(rect, new Color(0.2f, 0.2f, 0.2f, 1f));

            // 计算可见时间范围
            var timelineWidth = rect.width - LeftMargin;
            var visibleDuration = TimeRangeDuration / _zoom;
            var visibleStart = _timeRangeStart + (long)(_panOffset * TimeRangeDuration);

            // 计算刻度间隔（自适应）
            var interval = CalculateTickInterval(visibleDuration, timelineWidth);

            // 绘制刻度线和标签
            var startTick = (long)Math.Ceiling((double)visibleStart / interval) * interval;

            for (var tick = startTick; tick < visibleStart + visibleDuration; tick += interval)
            {
                var x = TimeToX(tick, rect.x + LeftMargin, timelineWidth);
                if (x < rect.x + LeftMargin || x > rect.xMax) continue;

                // 绘制刻度线
                EditorGUI.DrawRect(new Rect(x, rect.y, 1, rect.height), ProfilerStyles.TimelineGridLine);

                // 绘制时间标签
                var timeLabel = FormatTime(tick - _timeRangeStart);
                var labelRect = new Rect(x - 20, rect.y + 5, 40, 20);
                GUI.Label(labelRect, timeLabel, EditorStyles.miniLabel);
            }

            // 绘制总时长标签
            var durationLabel = $"Total: {_duration}ms";
            GUI.Label(new Rect(rect.x + 5, rect.y + 5, 100, 20), durationLabel, EditorStyles.boldLabel);
        }

        private long CalculateTickInterval(float visibleDuration, float width)
        {
            // 目标：每 80-120 像素一个刻度
            var targetTickCount = width / 100f;
            var rawInterval = Math.Max(1f, visibleDuration / targetTickCount);

            // 取整到合适的值（1, 2, 5, 10, 20, 50, 100, ...）
            var magnitude = (long)Math.Pow(10, Math.Floor(Math.Log10(rawInterval)));
            var normalized = rawInterval / magnitude;

            long multiplier;
            if (normalized < 1.5) multiplier = 1;
            else if (normalized < 3.5) multiplier = 2;
            else if (normalized < 7.5) multiplier = 5;
            else multiplier = 10;

            return Math.Max(1, magnitude * multiplier);
        }

        private float TimeToX(long timestamp, float startX, float width)
        {
            var normalizedTime = (timestamp - _timeRangeStart - _panOffset * TimeRangeDuration) / TimeRangeDuration;
            return startX + normalizedTime * width * _zoom;
        }

        private string FormatTime(float ms)
        {
            if (ms < 1000) return $"{ms:F0}ms";
            return $"{ms / 1000:F1}s";
        }

        private void DrawRecordBars(Rect scrollViewRect)
        {
            var timelineWidth = scrollViewRect.width - LeftMargin;
            _hoveredRow = null;

            // 绘制左侧名称区域背景（防止缩放时条形图与名称重叠）
            EditorGUI.DrawRect(new Rect(0, 0, LeftMargin, scrollViewRect.height), ProfilerStyles.TimelineBackground);

            var y = 0f;
            foreach (var group in _sessionGroups)
            {
                if (_multiSessionMode)
                {
                    EditorGUI.DrawRect(new Rect(0, y, scrollViewRect.width, SessionHeaderHeight), new Color(0.25f, 0.25f, 0.3f, 1f));
                    var session = group.Session;
                    var name = PathUtils.GetFileName(session.RequestPath);
                    GUI.Label(new Rect(5, y + 4, LeftMargin - 10, 16), $"[{session.SessionId}] {name}", EditorStyles.boldLabel);
                    GUI.Label(new Rect(LeftMargin, y + 4, 200, 16), $"{session.State}  {group.EndTimestamp - session.RequestTimestamp:F1}ms", EditorStyles.miniLabel);
                    y += SessionHeaderHeight;
                }
                DrawGroupBars(group, scrollViewRect, timelineWidth, y);
                y += group.Rows.Count * RowHeight;
            }
            DrawGridLines(scrollViewRect, timelineWidth);
        }

        private void DrawGroupBars(ProfilerTimelineLayout group, Rect scrollViewRect, float timelineWidth, float baseY)
        {
            for (var i = 0; i < group.Rows.Count; i++)
            {
                var row = group.Rows[i];
                var record = row.Record;
                var selected = record == _selectedRecord && group.Session.SessionId == _selectedSessionId;
                var y = baseY + i * RowHeight + 2;

                // 计算条形位置
                var startX = TimeToX(row.StartTimestamp, LeftMargin, timelineWidth);
                var endX = TimeToX(row.EndTimestamp, LeftMargin, timelineWidth);
                if (startX > scrollViewRect.width || endX < LeftMargin) continue;

                // 同毫秒完成的操作用最小宽度表示，时间轴末端的标记也要可点击。
                startX = Mathf.Clamp(startX, LeftMargin, scrollViewRect.width - MinBarWidth);
                var barWidth = Mathf.Max(MinBarWidth, Mathf.Min(endX, scrollViewRect.width) - startX);
                var barRect = new Rect(startX, y, barWidth, RowHeight - 4);

                // 绘制条形
                var color = ProfilerStyles.GetLoadTypeColor(record.Type);
                if (!record.IsSuccess) color = ProfilerStyles.ErrorColor;
                if (selected) color = Color.Lerp(color, Color.white, 0.3f);

                EditorGUI.DrawRect(barRect, color);

                // 绘制边框（选中/悬停）
                var hovered = barRect.Contains(Event.current.mousePosition);
                if (hovered || selected)
                {
                    DrawRectOutline(barRect, Color.white);
                }

                var label = PathUtils.GetFileName(record.DisplayPath);
                if (barWidth > 30)
                {
                    GUI.Label(new Rect(barRect.x + 2, barRect.y, barRect.width - 4, barRect.height), label, EditorStyles.miniLabel);
                }
                GUI.Label(new Rect(5, y, LeftMargin - 10, RowHeight - 4), label, EditorStyles.miniLabel);
                if (hovered) _hoveredRow = row;

                // 检测点击
                if (Event.current.type == EventType.MouseDown && hovered)
                {
                    _selectedRecord = record;
                    _selectedSessionId = group.Session.SessionId;
                    OnRecordSelected?.Invoke(record, group.Session);
                    Event.current.Use();
                }
            }
        }

        private void DrawGridLines(Rect rect, float timelineWidth)
        {
            // 绘制垂直网格线（与时间轴刻度对齐）
            var visibleDuration = TimeRangeDuration / _zoom;
            var interval = CalculateTickInterval(visibleDuration, timelineWidth);
            var visibleStart = _timeRangeStart + (long)(_panOffset * TimeRangeDuration);
            var startTick = (long)Math.Ceiling((double)visibleStart / interval) * interval;

            for (var tick = startTick; tick < visibleStart + visibleDuration; tick += interval)
            {
                var x = TimeToX(tick, LeftMargin, timelineWidth);
                if (x < LeftMargin || x > rect.width) continue;

                EditorGUI.DrawRect(new Rect(x, 0, 1, rect.height), new Color(0.3f, 0.3f, 0.3f, 0.5f));
            }
        }

        private static void DrawRectOutline(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1, rect.y, 1, rect.height), color);
        }

        private static void DrawTooltip(Rect containerRect, ProfilerRecordInterval row)
        {
            var record = row.Record;
            var mousePos = Event.current.mousePosition;
            const float tooltipWidth = 220f;
            const float lineHeight = 18f;
            var tooltipHeight = (row.IsClipped ? 5 : 4) * lineHeight + 12;

            // 确保提示框在容器内
            var x = mousePos.x + 15;
            var y = mousePos.y + 15;
            if (x + tooltipWidth > containerRect.xMax) x = mousePos.x - tooltipWidth - 5;
            if (y + tooltipHeight > containerRect.yMax) y = mousePos.y - tooltipHeight - 5;

            var tooltipRect = new Rect(x, y, tooltipWidth, tooltipHeight);

            // 绘制背景
            EditorGUI.DrawRect(tooltipRect, new Color(0.1f, 0.1f, 0.1f, 0.95f));
            DrawRectOutline(tooltipRect, Color.gray);

            var line = new Rect(x + 5, y + 5, tooltipWidth - 10, lineHeight);
            GUI.Label(line, PathUtils.GetFileName(record.DisplayPath), EditorStyles.boldLabel);
            line.y += lineHeight;
            GUI.Label(line, $"Type: {record.Type}", EditorStyles.miniLabel);
            line.y += lineHeight;
            GUI.Label(line, $"{row.DurationLabel}: {row.Duration:F1}ms", EditorStyles.miniLabel);
            if (row.IsClipped)
            {
                line.y += lineHeight;
                GUI.Label(line, $"Full Operation: {record.Duration:F1}ms", EditorStyles.miniLabel);
            }
            line.y += lineHeight;
            GUI.Label(line, $"Source: {record.Source}", EditorStyles.miniLabel);
        }

        private void HandleInput(Rect rect)
        {
            var e = Event.current;

            // 滚轮缩放
            if (e.type == EventType.ScrollWheel && rect.Contains(e.mousePosition))
            {
                var zoomDelta = -e.delta.y * 0.1f;
                _zoom = Mathf.Clamp(_zoom + zoomDelta * _zoom, 0.1f, 10f);
                e.Use();
            }

            // 中键拖拽平移
            if (e.type == EventType.MouseDrag && e.button == 2 && rect.Contains(e.mousePosition))
            {
                var panDelta = -e.delta.x / (rect.width - LeftMargin) / _zoom;
                _panOffset = Mathf.Clamp(_panOffset + panDelta, 0f, 1f - 1f / _zoom);
                e.Use();
            }

            // 重置视图（双击）
            if (e.type == EventType.MouseDown && e.clickCount == 2 && rect.Contains(e.mousePosition))
            {
                _zoom = 1f;
                _panOffset = 0f;
                e.Use();
            }
        }
    }
}
