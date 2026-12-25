using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace LiteQuark.Editor.BundleViewer
{
    internal sealed class BundleViewerWindow : EditorWindow
    {
        private TreeViewState _assetTreeState;
        private BundleViewerTreeView _bundleTreeView;
        private SearchField _searchField;

        private bool _combineMode = true;

        [MenuItem("Lite/Asset/Bundle Viewer")]
        private static void ShowWin()
        {
            var win = GetWindow<BundleViewerWindow>("Bundle Viewer");
            win.minSize = new Vector2(900, 600);
            win.Show();
        }

        private void OnEnable()
        {
            if (_assetTreeState == null)
            {
                _assetTreeState = new TreeViewState();
            }

            _bundleTreeView = new BundleViewerTreeView(_assetTreeState) { CombineMode = _combineMode };
            _searchField = new SearchField();
            EditorApplication.delayCall += Refresh;
        }

        private void OnDisable()
        {
            EditorApplication.delayCall -= Refresh;
            _assetTreeState = null;
        }

        private void Refresh()
        {
            _bundleTreeView.Refresh();
            Repaint();
        }

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Refresh", GUILayout.Width(72)))
                {
                    Refresh();
                }

                if (!_bundleTreeView.IsLoaded)
                {
                    return;
                }

                EditorGUI.BeginChangeCheck();
                _combineMode = EditorGUILayout.Toggle(new GUIContent("Combine Mode", "Displaying bundles that merge sub paths"), _combineMode, GUILayout.ExpandWidth(false));
                if (EditorGUI.EndChangeCheck())
                {
                    _bundleTreeView.CombineMode = _combineMode;
                    _bundleTreeView.Reload();
                }

                EditorGUILayout.LabelField("Refresh after source changes. Sizes use source files. Alt-click to locate in Project.");
            }

            var searchRect = EditorGUILayout.GetControlRect(false, GUILayout.ExpandWidth(true), GUILayout.Height(EditorGUIUtility.singleLineHeight));
            _bundleTreeView.searchString = _searchField.OnGUI(searchRect, _bundleTreeView.searchString);

            var treeRect = EditorGUILayout.GetControlRect(false, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            _bundleTreeView.OnGUI(treeRect);
        }
    }
}
