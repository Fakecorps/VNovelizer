using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using VNovelizer.Core.Diagnostics;
using VNovelizer.Editor.RowPerformanceEditor;

namespace VNovelizer.Tests
{
    public class RowEditorTests
    {
        [Test]
        public void IndentToNextStopAndUndoPreservesCaret()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "  wait(1)" };
            buffer.Select(2, 2);
            buffer.Indent(false);
            Assert.AreEqual("    wait(1)", buffer.Text);
            Assert.AreEqual(4, buffer.Cursor);
            buffer.Undo();
            Assert.AreEqual(2, buffer.Cursor);
            buffer.Redo();
            buffer.Backspace();
            Assert.AreEqual("wait(1)", buffer.Text);
            buffer.Undo();
            Assert.AreEqual(4, buffer.Cursor);
        }

        [Test]
        public void BlockIndentExcludesTrailingLineAndPreservesReverseSelection()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "a\r\nb\r\nc" };
            buffer.Select(4, 0);
            buffer.Indent(false);
            Assert.AreEqual("    a\n    b\nc", buffer.Text);
            Assert.AreEqual(4, buffer.Cursor);
            buffer.Indent(true);
            Assert.AreEqual("a\nb\nc", buffer.Text);
            Assert.AreEqual(0, buffer.Cursor);
            Assert.AreEqual("a\nb\n", buffer.SelectedText);
            buffer.Undo();
            Assert.AreEqual("    a\n    b\nc", buffer.Text);
        }

        [Test]
        public void SingleLineSelectionIsIndentedWithoutDeletion()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "\talpha\n  beta" };
            buffer.Select(1, 6);
            buffer.Indent(true);
            Assert.AreEqual("alpha", buffer.SelectedText);
            buffer.Indent(false);
            Assert.AreEqual("    alpha\n  beta", buffer.Text);
            buffer.Undo();
            Assert.AreEqual("alpha\n  beta", buffer.Text);
        }

        [Test]
        public void EnterInGroupKeepsIndentAndHistory()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "    []" };
            buffer.Select(5, 5);
            buffer.InsertLineBreak();
            Assert.AreEqual("    [\n        \n    ]", buffer.Text);
            Assert.AreEqual(2, buffer.LineNumber);
            Assert.AreEqual(9, buffer.ColumnNumber);
            buffer.Undo();
            Assert.AreEqual("    []", buffer.Text);
        }

        [Test]
        public void MovingAndDuplicatingLinesPreservesUndoBoundaries()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "A\nB\nC" };
            buffer.Select(2, 2);
            buffer.MoveLines(1);
            Assert.AreEqual("A\nC\nB", buffer.Text);
            buffer.Duplicate();
            Assert.AreEqual("A\nC\nB\nB", buffer.Text);
            buffer.Undo();
            Assert.AreEqual("A\nC\nB", buffer.Text);
            buffer.Undo();
            Assert.AreEqual("A\nB\nC", buffer.Text);
            Assert.AreEqual(2, buffer.Cursor);
        }

        [Test]
        public void SearchWrapsAndReplacementIsOneUndo()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "one ONE" };
            Assert.IsTrue(buffer.FindPrevious("one"));
            Assert.AreEqual("ONE", buffer.SelectedText);
            Assert.IsTrue(buffer.FindNext("one"));
            Assert.AreEqual("one", buffer.SelectedText);
            Assert.AreEqual(2, buffer.ReplaceAll("one", "二"));
            Assert.AreEqual("二 二", buffer.Text);
            buffer.Undo();
            Assert.AreEqual("one ONE", buffer.Text);
        }

        [Test]
        public void ReplayRejectsMutationsAndAllowsCopySelection()
        {
            var buffer = new VnCodeEditorIMGUI { Text = "a" };
            buffer.ReplaceSelection("x");
            buffer.RuntimeReplayMode = true;
            buffer.Select(0, 1);
            buffer.Indent(false);
            buffer.InsertLineBreak();
            buffer.Backspace();
            buffer.ReplaceSelection("bad");
            buffer.Undo();
            Assert.AreEqual(0, buffer.ReplaceAll("x", "z"));
            Assert.AreEqual("xa", buffer.Text);
            Assert.AreEqual("x", buffer.SelectedText);
        }

        [Test]
        public void SplitRespectsQuotedMarkersAndInlineConfirm()
        {
            string entry = "showprompt(\"abc\n@Confirm:\nxyz\")";
            var a = new RowCommandText(entry + "&@Confirm:nextline()");
            var b = new RowCommandText(entry + "\n  @confirm:\r\nnextline()");
            Assert.AreEqual(entry, a.Entry);
            Assert.AreEqual(entry, b.Entry);
            Assert.AreEqual("nextline()", a.Confirm);
            Assert.AreEqual(a.Confirm, b.Confirm);
            Assert.True(a.TryParse(out _, out _, out _, out _));
            var duplicate = new RowCommandText("a()&@Confirm:b()&@Confirm:c()");
            Assert.False(duplicate.TryParse(out _, out _, out int at, out _));
            Assert.AreEqual(duplicate.DuplicateOffset, at);
            Assert.AreEqual(RowForm.Enhanced, RowPromotion.DetermineForm("wait(1)&@Confirm:wait(2) -> showbg()"));
        }

        [Test]
        public void PartialArgumentsCannotSilentlyTruncate()
        {
            foreach (string bad in new[] { "wait(", "wait(1))", "a() b()", "a()&@Confirm:wait(", "a(\"x)" })
                Assert.False(new RowCommandText(bad).TryParse(out _, out _, out _, out _), bad);
            Assert.True(new RowCommandText("showprompt(\"hi )\") -> wait(1)").TryParse(out _, out _, out _, out _));
        }

        [Test]
        public void NextLineMigrationReadsCommandsAndSkipsBranches()
        {
            Assert.True(NextLineMigrationWindow.TryAppendNextLine("@Confirm:showprompt(\"nextline\")", out string changed));
            Assert.AreEqual("@Confirm:showprompt(\"nextline\") -> nextline()", changed);
            Assert.False(NextLineMigrationWindow.TryAppendNextLine(changed, out _));
            Assert.False(NextLineMigrationWindow.TryAppendNextLine("@Confirm:jump(4)", out _));
        }

        [Test]
        public void RowIdsStayOrderedAndDistinct()
        {
            CollectionAssert.AreEqual(new[] { "B", "A", "a" },
                ParamCandidateProvider.CollectLineIds("ID,Text\n B ,\"line\nbreak\"\nA,x\nB,y\na,z"));
        }

        [Test]
        public void SameGraphDifferentTemplateStateSupportsUndo()
        {
            var undo = new GraphUndoStack();
            undo.Push(new GraphUndoStack.Snapshot { EntryGraphDump = "g", SyntheticTemplate = true });
            undo.Push(new GraphUndoStack.Snapshot { EntryGraphDump = "g", SyntheticTemplate = false });
            Assert.IsTrue(undo.Undo().SyntheticTemplate);
            Assert.IsFalse(undo.Redo().SyntheticTemplate);
        }

        [Test]
        public void SameIdAcrossScriptsHasIndependentHighlights()
        {
            VNRuntimeDebugState.ResetAll();
            try
            {
                VNRuntimeDebugState.BeginLine("a", "1", true);
                VNRuntimeDebugState.NodeCompleted(11, false);
                VNRuntimeDebugState.EndLine();
                VNRuntimeDebugState.BeginLine("b", "1", true);
                VNRuntimeDebugState.NodeCompleted(22, false);
                CollectionAssert.AreEquivalent(new[] { 11 }, VNRuntimeDebugState.GetLineState("a", "1").EntryExecuted);
                CollectionAssert.AreEquivalent(new[] { 22 }, VNRuntimeDebugState.GetLineState("1").EntryExecuted);
            }
            finally { VNRuntimeDebugState.ResetAll(); }
        }

        private static string Table(int width)
        {
            var values = Enumerable.Repeat("", width).ToArray();
            values[0] = "A";
            values[width - 6] = "\"台词\r\n\"\"第二行\"\"\"";
            values[width - 1] = "\"多行\n备注\"";
            return (width == 14 ? ScriptParser.WideHeader : ScriptParser.LegacyHeader) + "\r\n" + string.Join(",", values) + "\n\n";
        }

        [Test]
        public void LayoutChangesAndMixedWidthsCannotOverwriteBgm()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, Table(12));
                string header = new RowScriptDocument(path).Header;
                string wide = Table(14);
                File.WriteAllText(path, wide);
                var doc = new RowScriptDocument(path);
                Assert.Throws<InvalidDataException>(() => doc.ReplaceCommand(header, "A", "", "wait(1)"));
                Assert.AreEqual(wide, File.ReadAllText(path));
                File.WriteAllText(path, Table(12).Replace(header, doc.Header));
                Assert.Throws<InvalidDataException>(() => new RowScriptDocument(path));
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void PreserveBomLineBreaksQuotesAndConcurrentChanges()
        {
            string path = Path.GetTempFileName();
            try
            {
                foreach (int width in new[] { 12, 14 })
                {
                    var source = Table(width);
                    File.WriteAllText(path, source, new UTF8Encoding(true));
                    var doc = new RowScriptDocument(path);
                    Assert.True(doc.ReplaceCommand(doc.Header, "A", "", "wait(2)"));
                    doc.Commit();
                    Assert.AreEqual(source.Replace(",\"多行", "wait(2),\"多行"), File.ReadAllText(path));
                    CollectionAssert.AreEqual(new byte[] { 239, 187, 191 }, File.ReadAllBytes(path).Take(3));
                    var current = new RowScriptDocument(path);
                    Assert.Throws<InvalidDataException>(() => current.ReplaceCommand(doc.Header, "A", "", "wait(1)"));
                    File.AppendAllText(path, "\n");
                    Assert.Throws<IOException>(() => current.Commit());
                }
            }
            finally { File.Delete(path); }
        }
    }
}
