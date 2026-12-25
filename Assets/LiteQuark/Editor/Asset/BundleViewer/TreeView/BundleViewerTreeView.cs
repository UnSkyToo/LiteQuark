using System.Collections.Generic;
using System.IO;
using System.Text;
using LiteQuark.Runtime;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LiteQuark.Editor.BundleViewer
{
    internal class BundleViewerTreeView : TreeView
    {
        public bool CombineMode { get; set; } = true;

        public bool IsLoaded => _bundles != null;

        private const string BundleType = "bundle";
        private const string MissingType = "Missing";

        private readonly Dictionary<int, BundleViewerTreeItem> _itemCacheMap = new();
        private int _idGenerator = 1;
        private int _sizeSortedAscendingType = 0;
        private BundleInfo[] _bundles;
        private IReadOnlyDictionary<string, string> _sourcePaths;

        public BundleViewerTreeView(TreeViewState state)
            : base(state, CreateHeader())
        {
            multiColumnHeader.sortingChanged += OnHeaderSortingChanged;
        }

        public void Refresh()
        {
            (_bundles, _sourcePaths) = ResCollector.Collect();
            Reload();
        }

        private static MultiColumnHeader CreateHeader()
        {
            var columns = new[]
            {
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Name"),
                    width = 200,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Type"),
                    width = 50,
                    canSort = false,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Estimated Size"),
                    width = 150,
                },
                new MultiColumnHeaderState.Column
                {
                    headerContent = new GUIContent("Path"),
                    width = 400,
                    canSort = false,
                },
            };

            var state = new MultiColumnHeaderState(columns);
            return new MultiColumnHeader(state);
        }

        protected override TreeViewItem BuildRoot()
        {
            var root = new TreeViewItem { id = 0, depth = -1, displayName = "Root" };
            _idGenerator = 1;
            _itemCacheMap.Clear();

            var items = CombineMode ? BuildWithCombineMode() : BuildWithNormalMode();
            BundleViewerUtils.SortTreeItemList(items, _sizeSortedAscendingType);

            SetupParentsAndChildrenFromDepths(root, items);

            return root;
        }

        private List<TreeViewItem> BuildWithNormalMode()
        {
            var items = new List<TreeViewItem>();

            foreach (var bundle in _bundles)
            {
                var bundleItem = CreateBundleItem(bundle.BundlePath, $"{Path.GetFileNameWithoutExtension(bundle.BundlePath)}({bundle.AssetList.Length})", 0);
                items.Add(bundleItem);
                _itemCacheMap.Add(bundleItem.id, bundleItem);

                AddAssets(bundleItem, bundle);
            }

            return items;
        }

        private List<TreeViewItem> BuildWithCombineMode()
        {
            var items = new List<TreeViewItem>();

            var treeDict = new Dictionary<string, BundleViewerTreeItem>();

            foreach (var bundle in _bundles)
            {
                var bundleItem = default(BundleViewerTreeItem);
                var subPaths = bundle.BundlePath.Split(PathUtils.DirectorySeparatorChar);
                var stepPath = new StringBuilder();

                for (var i = 0; i < subPaths.Length; ++i)
                {
                    stepPath.Append(subPaths[i]);
                    stepPath.Append(PathUtils.DirectorySeparatorChar);
                    var key = stepPath.ToString().TrimEnd(PathUtils.DirectorySeparatorChar);

                    if (!treeDict.TryGetValue(key, out var item))
                    {
                        item = CreateBundleItem(key, subPaths[i], i);
                        treeDict.Add(key, item);

                        if (bundleItem == null)
                        {
                            items.Add(item);
                        }
                        else
                        {
                            bundleItem.AddChild(item);
                        }
                        _itemCacheMap.Add(item.id, item);
                    }

                    bundleItem = item;
                }

                AddAssets(bundleItem, bundle);

                var cacheItem = bundleItem.parent as BundleViewerTreeItem;
                while (cacheItem != null)
                {
                    cacheItem.Size += bundleItem.Size;
                    cacheItem = cacheItem.parent as BundleViewerTreeItem;
                }
            }

            return items;
        }

        private void AddAssets(BundleViewerTreeItem bundleItem, BundleInfo bundle)
        {
            foreach (var assetPath in bundle.AssetList)
            {
                var assetItem = CreateAssetItem(assetPath, bundleItem.depth + 1);
                bundleItem.Size += assetItem.Size;
                bundleItem.AddChild(assetItem);
                _itemCacheMap.Add(assetItem.id, assetItem);
            }

            BundleViewerUtils.SortTreeItemList(bundleItem.children, _sizeSortedAscendingType);
        }

        private BundleViewerTreeItem CreateBundleItem(string bundlePath, string displayName, int depth)
        {
            var bundleItem = new BundleViewerTreeItem
            {
                id = _idGenerator++,
                displayName = displayName,
                depth = depth,
                TypeIcon = null,
                Type = BundleType,
                Size = 0,
                Path = bundlePath,
            };

            return bundleItem;
        }

        private BundleViewerTreeItem CreateAssetItem(string assetPath, int depth)
        {
            var assetFullPath = _sourcePaths[assetPath];
            var info = new FileInfo(assetFullPath);
            var exists = info.Exists;

            var assetItem = new BundleViewerTreeItem
            {
                id = _idGenerator++,
                displayName = Path.GetFileNameWithoutExtension(assetFullPath),
                depth = depth,
                TypeIcon = exists ? AssetDatabase.GetCachedIcon(assetFullPath) : null,
                Type = exists ? Path.GetExtension(assetPath).TrimStart('.') : MissingType,
                Size = exists ? info.Length : 0,
                Path = assetFullPath,
            };

            return assetItem;
        }

        protected override void RowGUI(RowGUIArgs args)
        {
            if (args.item is not BundleViewerTreeItem item)
            {
                return;
            }

            for (var i = 0; i < args.GetNumVisibleColumns(); ++i)
            {
                var rect = args.GetCellRect(i);
                var columnIndex = args.GetColumn(i);

                switch (columnIndex)
                {
                    case 0:
                        rect.xMin += GetContentIndent(item);
                        if (item.depth == 0)
                        {
                            EditorGUI.LabelField(rect, item.displayName);
                        }
                        else
                        {
                            EditorGUI.LabelField(rect, new GUIContent
                            {
                                text = item.displayName,
                                image = item.TypeIcon,
                            });
                        }

                        break;
                    case 1:
                        EditorGUI.LabelField(rect, item.Type);
                        break;
                    case 2:
                        EditorGUI.LabelField(rect, LiteEditorUtils.GetSizeString(item.Size));
                        break;
                    case 3:
                        EditorGUI.LabelField(rect, item.Path);
                        break;
                }
            }
        }

        private void OnHeaderSortingChanged(MultiColumnHeader header)
        {
            switch (header.sortedColumnIndex)
            {
                case 2: // size
                    _sizeSortedAscendingType = header.state.columns[2].sortedAscending ? 1 : -1;
                    Reload();
                    break;
            }
        }

        protected override void SelectionChanged(IList<int> selectedIds)
        {
            base.SelectionChanged(selectedIds);

            if (selectedIds.Count == 1 && Event.current.alt && _itemCacheMap.TryGetValue(selectedIds[0], out var item))
            {
                var targetPath = FindFirstAssetPath(item);
                if (!string.IsNullOrEmpty(targetPath))
                {
                    LiteEditorUtils.Ping(item.Type == BundleType ? PathUtils.GetParentPath(targetPath) : targetPath);
                }
            }
        }

        private static string FindFirstAssetPath(TreeViewItem item)
        {
            if (item is BundleViewerTreeItem assetItem &&
                assetItem.Type != BundleType)
            {
                return assetItem.Type == MissingType ? null : assetItem.Path;
            }

            if (item.children != null)
            {
                foreach (var child in item.children)
                {
                    var path = FindFirstAssetPath(child);
                    if (!string.IsNullOrEmpty(path))
                    {
                        return path;
                    }
                }
            }

            return null;
        }
    }
}
