using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using VNovelizer.Editor.RowPerformanceEditor;

namespace VNovelizer.Tests
{
    public class WorkflowTests
    {
        private string folder, book, csv;
        private string Map => csv + ".cmdmap.json";

        [SetUp]
        public void SetUp()
        {
            string stem = "VNTest_" + Guid.NewGuid().ToString("N");
            folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), stem)).FullName;
            book = Path.Combine(folder, stem + ".xlsx");
            csv = Path.ChangeExtension(book, ".csv");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        private void WriteBook(string command, bool moved = false)
        {
            var header = ScriptParser.WideHeader.Split(',');
            if (moved) (header[10], header[12]) = (header[12], header[10]);
            var row = new string[header.Length];
            row[0] = "A";
            row[12] = command;
            VNovelizerSetup.WriteWorkbook(book, header, row);
        }

        [Test]
        public void HeaderMustIdentifyTheCommandAndAllLeadingColumns()
        {
            Assert.AreEqual(10, ScriptParser.CommandColumn(ScriptParser.LegacyHeader.Split(',')));
            Assert.AreEqual(12, ScriptParser.CommandColumn((ScriptParser.WideHeader + ",Review").Split(',')));
            foreach (string h in new[] { ScriptParser.WideHeader.Replace("BGM", "Command"),
                ScriptParser.WideHeader.Replace("Voice,Command", "Command,Voice"),
                ScriptParser.WideHeader + ",ID", "ID,Text" })
                Assert.Throws<InvalidDataException>(() => ScriptParser.CommandColumn(h.Split(',')));
        }

        [Test]
        public void MovedColumnCannotOverwriteExistingFiles()
        {
            WriteBook("wait(1)");
            ExcelToCsvConverter.ConvertFile(book, folder);
            WriteBook("wait(2)", true);
            var old = new[] { book, csv, Map }.Select(File.ReadAllBytes).ToList();
            Assert.Throws<InvalidDataException>(() => ExcelToCsvConverter.ConvertFile(book, folder));
            CollectionAssert.AreEqual(old[0], File.ReadAllBytes(book));
            CollectionAssert.AreEqual(old[1], File.ReadAllBytes(csv));
            CollectionAssert.AreEqual(old[2], File.ReadAllBytes(Map));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ConflictRemainsUntilReviewed(bool keepCsv)
        {
            WriteBook("wait(1)");
            ExcelToCsvConverter.ConvertFile(book, folder);
            File.WriteAllText(csv, File.ReadAllText(csv).Replace("wait(1)", "wait(2)"));
            WriteBook("wait(3)");
            var old = new[] { book, csv, Map }.Select(File.ReadAllBytes).ToList();
            for (int i = 0; i < 2; i++)
                Assert.Throws<ExcelToCsvConverter.Conflict>(() => ExcelToCsvConverter.ConvertFile(book, folder));
            ExcelToCsvConverter.ConvertChecked(book, folder, conflict => conflict.Excel, true);
            CollectionAssert.AreEqual(old[0], File.ReadAllBytes(book));
            CollectionAssert.AreEqual(old[1], File.ReadAllBytes(csv));
            CollectionAssert.AreEqual(old[2], File.ReadAllBytes(Map));
            ExcelToCsvConverter.ConvertChecked(book, folder, conflict =>
            {
                Assert.AreEqual("wait(1)", conflict.Baseline);
                return keepCsv ? conflict.Csv : conflict.Excel;
            }, false);
            string expected = keepCsv ? "wait(2)" : "wait(3)";
            Assert.AreEqual(expected, new ExcelToCsvConverter.Book(book).Rows[1][12]);
            Assert.AreEqual(expected, new RowScriptDocument(csv).Rows[0][12]);
            Assert.AreEqual(expected, ExcelToCsvConverter.LoadCommandSnapshot(Map)["A"]);
            Assert.AreEqual(3, Directory.GetFiles(folder, "*.bak~").Length);
        }

        [Test]
        public void MissingBaselineDoesNotAuthorizeConflictingWrites()
        {
            Assert.Throws<ExcelToCsvConverter.Conflict>(() => ExcelToCsvConverter.MergeCommand("A", "a", "b", null));
            Assert.AreEqual("b", ExcelToCsvConverter.MergeCommand("A", "", "b", ""));
            Assert.AreEqual("a", ExcelToCsvConverter.MergeCommand("A", "a", "", ""));
            Assert.AreEqual("", ExcelToCsvConverter.MergeCommand("A", "", "", null));
        }

        [Test]
        public void NestedWorkbookIsUniqueAndOfficeLocksAreIgnored()
        {
            var sub = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
            string nested = Path.Combine(sub, Path.GetFileName(book));
            File.WriteAllText(nested, "");
            File.WriteAllText(Path.Combine(folder, "~$ignored.xlsx"), "");
            Assert.AreEqual(nested, ScriptFiles.Books(folder).Single());
            File.WriteAllText(book, "");
            Assert.Throws<IOException>(() => ExcelToCsvConverter.FindUniqueWorkbook(folder, Path.GetFileNameWithoutExtension(book)));
        }

        [Test]
        public void TemplatePreservesCustomColumnsAndRejectsAmbiguousRows()
        {
            File.WriteAllText(csv, "ID,Text_Origin,en,Review\nA,你好,Hello,\"checked, ok\"\n");
            var entries = new Dictionary<string, string[]>();
            string[] header = null;
            VNTranslationTemplateGenerator.ReadOldTemplate(csv, "en", entries, ref header);
            Assert.AreEqual("checked, ok", entries["A"][3]);
            File.AppendAllText(csv, "A,你好,Hi,no\n");
            Assert.Throws<InvalidDataException>(() => VNTranslationTemplateGenerator.ReadOldTemplate(csv, "en", entries, ref header));
            Assert.AreEqual("Hello", entries["A"][2]);
        }

        [Test]
        public void CancellingSecondTranslationStopsAllSixTasks()
        {
            var seen = new List<int>();
            var batch = VNLocalizationWindow.RunBatch(6, i => i == 1, i => { seen.Add(i); return true; });
            CollectionAssert.AreEqual(new[] { 0 }, seen);
            Assert.AreEqual(1, batch.Created);
            Assert.AreEqual(5, batch.Remaining);
            Assert.IsEmpty(batch.Errors);
        }

        [Test]
        public void BatchSeparatesFailuresAndExistingTables()
        {
            var batch = VNLocalizationWindow.RunBatch(3, i => false, i =>
                i == 1 ? throw new IOException("locked") : i == 2);
            Assert.AreEqual(1, batch.Skipped);
            Assert.AreEqual(1, batch.Created);
            Assert.AreEqual("locked", batch.Errors[1]);
            Assert.Zero(batch.Remaining);
        }

        [Test]
        public void CsvChangedWhileReviewingIsNotReplaced()
        {
            WriteBook("wait(1)");
            ExcelToCsvConverter.ConvertFile(book, folder);
            var baseline = File.ReadAllBytes(Map);
            File.WriteAllText(csv, File.ReadAllText(csv).Replace("wait(1)", "wait(2)"));
            WriteBook("wait(3)");
            Assert.Throws<IOException>(() => ExcelToCsvConverter.ConvertChecked(book, folder, conflict =>
            {
                File.WriteAllText(csv, File.ReadAllText(csv).Replace("wait(2)", "wait(4)"));
                return conflict.Csv;
            }, false));
            Assert.AreEqual("wait(4)", new RowScriptDocument(csv).GetCommand("A"));
            Assert.AreEqual("wait(3)", new ExcelToCsvConverter.Book(book).Rows[1][12]);
            CollectionAssert.AreEqual(baseline, File.ReadAllBytes(Map));
        }

        [Test]
        public void UnconfirmedCsvRowCannotDisappearAfterExcelDeletion()
        {
            WriteBook("wait(1)");
            ExcelToCsvConverter.ConvertFile(book, folder);
            File.WriteAllText(csv, File.ReadAllText(csv).Replace("wait(1)", "wait(2)"));
            VNovelizerSetup.WriteWorkbook(book, ScriptParser.WideHeader.Split(','));
            Assert.Throws<InvalidDataException>(() => ExcelToCsvConverter.ConvertFile(book, folder));
            Assert.AreEqual("wait(2)", new RowScriptDocument(csv).GetCommand("A"));
        }

        [Test]
        public void RenameOnlyRewritesKeyPrefixAndPreservesMultilineReview()
        {
            File.WriteAllText(csv, "ID,Text_Origin,en,Review\nOld.A,Old,Hello,\"Old,\nnote\"\nOther.Old,Old,Bye,\n");
            var rows = ScriptParser.SplitCSVLines(ScriptFiles.RenameKeys(csv, "Old", "New"), out bool complete);
            Assert.True(complete);
            CollectionAssert.AreEqual(new[] { "New.A", "Old", "Hello", "Old,\nnote" }, ScriptParser.SplitCSV(rows[1]));
            Assert.AreEqual("Other.Old", ScriptParser.SplitCSV(rows[2])[0]);
            Assert.Throws<IOException>(() => ScriptFiles.NewName("../Story.xlsx", ".xlsx"));
        }

        [Test]
        public void LaunchRejectsMissingFilesBeforeEnteringPlay()
        {
            Assert.False(ScriptLaunch.Check(csv, "01", false, out string error));
            StringAssert.Contains("CSV", error);
        }

        [Test]
        public void TenThousandRowsUseScopedIdsAndQueueOneWrite()
        {
            // Keep persistentDataPath untouched, including when tests run inside an author's project.
            var data = new GlobalData();
            var manager = new GlobalDataManager();
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(GlobalDataManager).GetField("globalData", flags).SetValue(manager, data);
            typeof(GlobalDataManager).GetField("isInitialized", flags).SetValue(manager, true);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 10000; i++) manager.AddReadLineID("Book", i.ToString());
            manager.AddReadLineID("Book", "9999");
            timer.Stop();
            TestContext.WriteLine($"10k scoped rows in {timer.ElapsedMilliseconds} ms");
            Assert.AreEqual(10000, data.ReadScriptLines.Count);
            Assert.True(manager.IsLineRead("Book", "9999"));
            Assert.False(manager.IsLineRead("Other", "9999"));
            manager.AddReadLineID("9999");
            Assert.True(manager.IsLineRead("9999"));
            Assert.False(manager.IsLineRead("Other", "9999"));
            Assert.True((bool)typeof(GlobalDataManager).GetField("pendingWrite", flags).GetValue(manager));
        }
    }
}
