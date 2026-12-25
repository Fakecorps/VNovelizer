using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VNovelizer.Editor.RowPerformanceEditor;

namespace VNovelizer.Tests
{
    public class RowEditorInputTests
    {
        private sealed class Host : EditorWindow { }

        [Test]
        public void ProjectConfigHasSerializableScriptReferenceForPlayModeReload()
        {
            var config = ScriptableObject.CreateInstance<VNProjectConfig>();
            try
            {
                var script = MonoScript.FromScriptableObject(config);
                Assert.IsNotNull(script);
                Assert.AreEqual(typeof(VNProjectConfig), script.GetClass());
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long id));
                Assert.IsNotEmpty(guid);
                Assert.AreNotEqual(0L, id);
            }
            finally { Object.DestroyImmediate(config); }
        }

        [Test]
        public void TabStaysInCodeAndNeverIndentsFromSearch()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Window dispatch needs a graphics device. Run EditMode without -nographics.");
            var window = ScriptableObject.CreateInstance<Host>();
            try
            {
                window.Show();
                var root = new VisualElement();
                window.rootVisualElement.Add(root);
                var panel = new TextChainEditor(root);
                int commits = 0;
                panel.OnCommit += parts => { commits++; return true; };
                panel.SetTexts("wait(1)", "nextline()", true);
                string before = panel.GetFullText();
                var code = root.Q<IMGUIContainer>("vn-command-code");
                panel.FocusCode();
                Tab(code, false);
                Assert.AreEqual("    " + before, panel.GetFullText());
                Assert.AreSame(code, code.panel.focusController.focusedElement);
                Tab(code, true);
                Assert.AreEqual(before, panel.GetFullText());
                panel.Flush();
                Assert.AreEqual(1, commits);

                var search = new TextField();
                root.Add(search);
                search.Focus();
                Tab(search, false);
                Assert.AreEqual(before, panel.GetFullText());
                panel.SetRuntimeReplayMode(true);
                panel.FocusCode();
                Tab(code, false);
                Assert.AreEqual(before, panel.GetFullText());
            }
            finally { window.Close(); }
        }

        private static void Tab(VisualElement target, bool shift)
        {
            var source = new Event { type = EventType.KeyDown, keyCode = KeyCode.Tab, character = '\t', shift = shift };
            using (var key = KeyDownEvent.GetPooled(source))
            {
                key.target = target;
                target.SendEvent(key);
            }
        }
    }
}
