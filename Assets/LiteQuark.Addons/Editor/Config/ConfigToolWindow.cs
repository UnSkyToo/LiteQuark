using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace LiteQuark.Editor
{
    internal sealed class ConfigToolWindow : EditorWindow
    {
        private ExportCache _cache;
        private Vector2 _scrollPos;
        private Vector2 _logScrollPos;
        private Vector2 _fileListScrollPos;
        private readonly List<string> _logs = new();
        private readonly List<ExcelFileInfo> _excelFiles = new();
        private bool _isExporting;

        [MenuItem("Lite/Config Tool")]
        private static void ShowWin()
        {
            var win = GetWindow<ConfigToolWindow>("Config Tool");
            win.minSize = new Vector2(800, 600);
            win.Show();
        }

        private void OnEnable()
        {
            _cache = new ExportCache();
            RefreshExcelFileList();
        }

        private void OnGUI()
        {
            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            DrawSettings();
            EditorGUILayout.Space(10);
            DrawExcelFileList();
            EditorGUILayout.Space(10);
            DrawActions();
            EditorGUILayout.Space(10);
            DrawLog();

            EditorGUILayout.EndScrollView();
        }

        private void DrawSettings()
        {
            EditorGUILayout.LabelField("Settings", EditorStyles.boldLabel);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                using (new EditorGUILayout.HorizontalScope())
                {
                    ConfigToolCache.ExcelFolder = EditorGUILayout.TextField("Excel Folder", ConfigToolCache.ExcelFolder);
                    if (GUILayout.Button("Browse", GUILayout.Width(60)))
                    {
                        var path = EditorUtility.OpenFolderPanel("Select Excel Folder", ConfigToolCache.ExcelFolder, "");
                        if (!string.IsNullOrEmpty(path))
                        {
                            ConfigToolCache.ExcelFolder = path;
                            GUI.changed = true;
                        }
                    }
                }
                if (EditorGUI.EndChangeCheck())
                {
                    RefreshExcelFileList();
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    ConfigToolCache.JsonOutputFolder = EditorGUILayout.TextField("JSON Output", ConfigToolCache.JsonOutputFolder);
                    if (GUILayout.Button("Browse", GUILayout.Width(60)))
                    {
                        var path = EditorUtility.OpenFolderPanel("Select JSON Output Folder", ConfigToolCache.JsonOutputFolder, "");
                        if (!string.IsNullOrEmpty(path))
                        {
                            ConfigToolCache.JsonOutputFolder = FileUtil.GetProjectRelativePath(path);
                            if (string.IsNullOrEmpty(ConfigToolCache.JsonOutputFolder))
                            {
                                ConfigToolCache.JsonOutputFolder = path;
                            }
                        }
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    ConfigToolCache.CodeOutputFolder = EditorGUILayout.TextField("Code Output", ConfigToolCache.CodeOutputFolder);
                    if (GUILayout.Button("Browse", GUILayout.Width(60)))
                    {
                        var path = EditorUtility.OpenFolderPanel("Select Code Output Folder", ConfigToolCache.CodeOutputFolder, "");
                        if (!string.IsNullOrEmpty(path))
                        {
                            ConfigToolCache.CodeOutputFolder = FileUtil.GetProjectRelativePath(path);
                            if (string.IsNullOrEmpty(ConfigToolCache.CodeOutputFolder))
                            {
                                ConfigToolCache.CodeOutputFolder = path;
                            }
                        }
                    }
                }

                ConfigToolCache.CodeNamespace = EditorGUILayout.TextField("Code Namespace", ConfigToolCache.CodeNamespace);
                ConfigToolCache.JsonBasePath = EditorGUILayout.TextField("JSON Base Path", ConfigToolCache.JsonBasePath);
            }
        }

        private void DrawExcelFileList()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"Excel Files ({GetSelectedCount()}/{_excelFiles.Count})", EditorStyles.boldLabel);

                if (GUILayout.Button("Select All", GUILayout.Width(70)))
                {
                    SetAllSelected(true);
                }
                if (GUILayout.Button("Deselect All", GUILayout.Width(80)))
                {
                    SetAllSelected(false);
                }
                if (GUILayout.Button("Invert", GUILayout.Width(50)))
                {
                    InvertSelection();
                }
                if (GUILayout.Button("Select Changed", GUILayout.Width(100)))
                {
                    SelectChanged();
                }
                if (GUILayout.Button("Refresh", GUILayout.Width(60)))
                {
                    RefreshExcelFileList();
                }
            }

            if (_excelFiles.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    string.IsNullOrEmpty(ConfigToolCache.ExcelFolder)
                        ? "Please set the Excel Folder path above."
                        : "No .xlsx / .xls files found in the specified folder.",
                    MessageType.Info);
                return;
            }

            _fileListScrollPos = EditorGUILayout.BeginScrollView(_fileListScrollPos, EditorStyles.helpBox, GUILayout.MinHeight(120), GUILayout.MaxHeight(250));

            foreach (var file in _excelFiles)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    // Checkbox
                    file.Selected = EditorGUILayout.Toggle(file.Selected, GUILayout.Width(18));

                    // Status icon
                    var statusColor = file.IsChanged ? Color.yellow : Color.green;
                    var prevColor = GUI.contentColor;
                    GUI.contentColor = statusColor;
                    EditorGUILayout.LabelField(file.IsChanged ? "*" : "=", GUILayout.Width(14));
                    GUI.contentColor = prevColor;

                    // File name
                    EditorGUILayout.LabelField(file.FileName, GUILayout.MinWidth(150));

                    // Sheet info
                    EditorGUILayout.LabelField(file.SheetInfo, EditorStyles.miniLabel, GUILayout.Width(200));

                    // Size
                    EditorGUILayout.LabelField(file.FileSize, EditorStyles.miniLabel, GUILayout.Width(70));
                }
            }

            EditorGUILayout.EndScrollView();

            EditorGUILayout.LabelField("* Changed   = Unchanged", EditorStyles.centeredGreyMiniLabel);
        }

        private void DrawActions()
        {
            EditorGUILayout.LabelField("Actions", EditorStyles.boldLabel);

            var selectedCount = GetSelectedCount();

            using (new EditorGUILayout.HorizontalScope())
            {
                GUI.enabled = !_isExporting && selectedCount > 0;

                if (GUILayout.Button($"Export Selected ({selectedCount})", GUILayout.Height(30)))
                {
                    ExportSelected(false);
                }

                if (GUILayout.Button($"Force Export Selected ({selectedCount})", GUILayout.Height(30)))
                {
                    ExportSelected(true);
                }

                GUI.enabled = true;

                if (GUILayout.Button("Clean", GUILayout.Height(30)))
                {
                    Clean();
                }
            }
        }

        private void DrawLog()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Log", EditorStyles.boldLabel);
                if (GUILayout.Button("Clear", GUILayout.Width(50)))
                {
                    _logs.Clear();
                }
            }

            _logScrollPos = EditorGUILayout.BeginScrollView(_logScrollPos, EditorStyles.helpBox, GUILayout.MinHeight(150));
            foreach (var log in _logs)
            {
                EditorGUILayout.LabelField(log, EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.EndScrollView();
        }

        #region Selection Helpers

        private int GetSelectedCount()
        {
            int count = 0;
            foreach (var file in _excelFiles)
            {
                if (file.Selected) count++;
            }
            return count;
        }

        private void SetAllSelected(bool selected)
        {
            foreach (var file in _excelFiles)
            {
                file.Selected = selected;
            }
        }

        private void InvertSelection()
        {
            foreach (var file in _excelFiles)
            {
                file.Selected = !file.Selected;
            }
        }

        private void SelectChanged()
        {
            foreach (var file in _excelFiles)
            {
                file.Selected = file.IsChanged;
            }
        }

        #endregion

        private void RefreshExcelFileList()
        {
            _excelFiles.Clear();

            var excelFolder = ConfigToolCache.ExcelFolder;
            if (string.IsNullOrEmpty(excelFolder) || !Directory.Exists(excelFolder))
            {
                return;
            }

            var files = new List<string>();
            files.AddRange(Directory.GetFiles(excelFolder, "*.xlsx", SearchOption.AllDirectories));
            files.AddRange(Directory.GetFiles(excelFolder, "*.xls", SearchOption.AllDirectories));
            files.RemoveAll(f => Path.GetFileName(f).StartsWith("~$"));
            files.Sort();

            foreach (var filePath in files)
            {
                var info = new ExcelFileInfo
                {
                    FullPath = filePath,
                    FileName = Path.GetFileName(filePath),
                    Selected = true,
                };

                try
                {
                    var fi = new FileInfo(filePath);
                    info.FileSize = FormatFileSize(fi.Length);
                }
                catch
                {
                    info.FileSize = "?";
                }

                try
                {
                    info.IsChanged = _cache.IsFileChanged(filePath);
                    using var dataSet = ExcelReader.ReadExcel(filePath);
                    var sheetNames = new List<string>();
                    foreach (DataTable table in dataSet.Tables)
                    {
                        if (!table.TableName.StartsWith("#"))
                        {
                            sheetNames.Add(table.TableName);
                        }
                    }
                    info.SheetInfo = $"{sheetNames.Count} sheet(s): {string.Join(", ", sheetNames)}";
                }
                catch
                {
                    info.IsChanged = true;
                    info.SheetInfo = "(failed to read)";
                }

                _excelFiles.Add(info);
            }
        }

        private void ExportSelected(bool forceAll)
        {
            _isExporting = true;
            _logs.Clear();

            try
            {
                var selectedCount = GetSelectedCount();
                if (selectedCount == 0)
                {
                    Log("No files selected.");
                    return;
                }

                Log($"Exporting {selectedCount} file(s)...");
                var registrations = new List<TableRegistrationInfo>();
                var success = true;
                foreach (var file in _excelFiles)
                {
                    // An unreadable workbook leaves its registrations unknown. Keep the last published list.
                    var rebuild = file.Selected && (forceAll || _cache.IsFileChanged(file.FullPath));
                    using var workbook = ExcelReader.ReadExcel(file.FullPath);
                    var exported = false;
                    try
                    {
                        exported = ProcessWorkbook(workbook, file, rebuild, registrations);
                    }
                    catch (Exception ex)
                    {
                        Log($"[Failed] {file.FileName}: {ex.Message}");
                        Debug.LogException(ex);
                    }

                    if (!exported)
                    {
                        _cache.RemoveHash(file.FullPath);
                        success = false;
                    }
                    else if (rebuild)
                    {
                        _cache.UpdateHash(file.FullPath);
                    }
                }

                var regPath = Path.Combine(ConfigToolCache.CodeOutputFolder, "ConfigSystemGenerated.cs");
                CodeGenerator.GenerateRegistration(registrations, regPath, ConfigToolCache.CodeNamespace, ConfigToolCache.JsonBasePath);
                Log($"Generated: ConfigSystemGenerated.cs ({registrations.Count} table(s))");

                _cache.Save();
                RefreshExcelFileList();
                AssetDatabase.Refresh();
                Log(success ? "Export completed." : "Export completed with errors.");
            }
            catch (Exception ex)
            {
                Log($"Export failed: {ex.Message}");
                Debug.LogException(ex);
            }
            finally
            {
                _isExporting = false;
            }
        }

        private bool ProcessWorkbook(DataSet workbook, ExcelFileInfo file, bool rebuild, List<TableRegistrationInfo> registrations)
        {
            var success = true;
            foreach (DataTable table in workbook.Tables)
            {
                if (table.TableName.StartsWith("#") || table.Rows.Count < 3)
                {
                    continue;
                }

                var pascalName = NameUtils.ToPascalCase(table.TableName);
                var jsonFileName = $"{table.TableName.ToLowerInvariant()}.json";
                var jsonPath = Path.Combine(ConfigToolCache.JsonOutputFolder, jsonFileName);
                var dataPath = Path.Combine(ConfigToolCache.CodeOutputFolder, "Data", $"{pascalName}Data.cs");

                if (rebuild || !File.Exists(dataPath) || !File.Exists(jsonPath))
                {
                    if (!file.Selected)
                    {
                        continue;
                    }
                    if (!ExportSheet(table, file.FullPath, jsonPath, dataPath))
                    {
                        success = false;
                        continue;
                    }
                }

                registrations.Add(new TableRegistrationInfo
                {
                    DataClassName = pascalName + "Data",
                    TableClassName = pascalName + "Table",
                    JsonFileName = jsonFileName,
                });
            }
            return success;
        }

        private bool ExportSheet(DataTable table, string excelFile, string jsonPath, string dataPath)
        {
            var (schema, rows) = SheetParser.Parse(table, excelFile);
            var errors = Validator.Validate(schema, rows);
            if (errors.Count > 0)
            {
                foreach (var error in errors)
                {
                    Log($"    Validation Error: {error}");
                }
                Log($"[Failed] {table.TableName} in {Path.GetFileName(excelFile)}");
                return false;
            }

            JsonExporter.Export(schema, rows, jsonPath);
            CodeGenerator.GenerateDataClass(schema, dataPath, ConfigToolCache.CodeNamespace);
            Log($"[Export] {table.TableName} -> {jsonPath}, {dataPath}");
            return true;
        }

        private void Clean()
        {
            _logs.Clear();

            _cache.Clear();
            _cache = new ExportCache();

            if (Directory.Exists(ConfigToolCache.JsonOutputFolder))
            {
                var jsonFiles = Directory.GetFiles(ConfigToolCache.JsonOutputFolder, "*.json");
                foreach (var file in jsonFiles)
                {
                    File.Delete(file);
                    Log($"Deleted: {file}");
                }
            }

            var dataDir = Path.Combine(ConfigToolCache.CodeOutputFolder, "Data");
            if (Directory.Exists(dataDir))
            {
                Directory.Delete(dataDir, true);
                Log($"Deleted: {dataDir}");
            }

            var regFile = Path.Combine(ConfigToolCache.CodeOutputFolder, "ConfigSystemGenerated.cs");
            if (File.Exists(regFile))
            {
                File.Delete(regFile);
                Log($"Deleted: {regFile}");
            }

            RefreshExcelFileList();
            AssetDatabase.Refresh();
            Log("Clean completed.");
        }

        private void Log(string message)
        {
            _logs.Add(message);
            Repaint();
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024f:F1} KB";
            return $"{bytes / (1024f * 1024f):F1} MB";
        }

        private class ExcelFileInfo
        {
            public string FullPath;
            public string FileName;
            public string SheetInfo;
            public string FileSize;
            public bool IsChanged;
            public bool Selected;
        }
    }
}
