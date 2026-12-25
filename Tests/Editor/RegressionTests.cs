using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using VNovelizer.Core.Commands;
using VNovelizer.Core.Commands.Chain;
using VNovelizer.Core.Localization;

namespace VNovelizer.Tests
{
    public class RegressionTests
    {
        private static T Invoke<T>(Type owner, string method, params object[] arguments)
        {
            var target = owner.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Single(m => m.Name == method && m.GetParameters().Length == arguments.Length);
            return (T)target.Invoke(null, arguments);
        }

        private static string Csv(int width, string dialogue, string command)
        {
            var fields = Enumerable.Repeat("", width).ToArray();
            fields[0] = "7";
            fields[width - 6] = dialogue;
            fields[width - 5] = "Park";
            fields[width - 3] = "Voice1";
            fields[width - 2] = command;
            return (width == 14 ? ScriptParser.WideHeader : ScriptParser.LegacyHeader) + "\r\n" + string.Join(",", fields.Select(value =>
                Invoke<string>(typeof(ExcelToCsvConverter), "EscapeCsvCell", value)));
        }

        [TestCase("rain")]
        [TestCase("snow")]
        public void WeatherPrefabsIncludeSoftDotAssetsAsDependencies(string id)
        {
            const string folder = "VFX/Particles/";
            string root = VNAddressablesRegistrar.GetPackageDefaultAssetRoot() + "/";
            string prefab = folder + id + ".prefab";
            Assert.IsFalse(Invoke<bool>(typeof(VNAddressablesRegistrar), "IsBuiltinParticleDependency", prefab));
            var dependencies = UnityEditor.AssetDatabase.GetDependencies(root + prefab, true);
            foreach (var file in new[] { "VN_SoftDot.mat", "VN_SoftDot.png" })
            {
                Assert.IsTrue(Invoke<bool>(typeof(VNAddressablesRegistrar), "IsBuiltinParticleDependency", folder + file));
                CollectionAssert.Contains(dependencies, root + folder + file);
            }
        }

        [TestCase("choice{左, wait(1), 中间空链, , 右, jump(3)}")]
        [TestCase("choice{跳过, , 继续, wait(1)}")]
        [TestCase("choice{甲, , 乙, , 丙, }")]
        [TestCase("choice{进入, choice{\"左,边\", , 右, jump(3)}, 留下, }")]
        public void FormattedChoicesPreserveEmptyBranches(string input)
        {
            var original = ChainParser.Parse(input);
            Assert.IsEmpty(original.Errors, input);
            var formatted = ChainSerializer.SerializeFormatted(original.Root);
            var restored = ChainParser.Parse(formatted);
            Assert.IsEmpty(restored.Errors, formatted);
            Assert.IsTrue(ChainSerializer.AreStructurallyEqual(original.Root, restored.Root), formatted);
            Assert.AreEqual(formatted, ChainSerializer.SerializeFormatted(restored.Root));
        }

        [Test]
        public void DialogueAndCommandsRoundTripAcrossBothLayouts()
        {
            const string text = "A said \"one, two\"\r\nthen \"three\"";
            const string command = "showprompt(\"@Confirm: hello, world\")";
            foreach (var width in new[] { 12, 14 })
            {
                var row = ScriptParser.ParseFromText("A", Csv(width, text, command)).Lines.Single();
                Assert.AreEqual(text, row.Text);
                Assert.AreEqual("Park", row.Background);
                Assert.AreEqual("Voice1", row.Voice);
                Assert.AreEqual(command, row.Command);
                Assert.IsEmpty(row.ConfirmCommands);
            }
        }

        [Test]
        public void InvalidCsvCannotBeUsedForWriteBack()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                foreach (string malformed in new[] { Csv(14, "hello", "wait(1)") + ",extra",
                    Csv(12, "hello", "wait(1)") + "\"open" })
                {
                    File.WriteAllText(file, malformed);
                    var ex = Assert.Throws<TargetInvocationException>(() =>
                        Invoke<object>(typeof(ExcelToCsvConverter), "LoadCommandColumnFromCsv", file));
                    Assert.IsInstanceOf<InvalidDataException>(ex.InnerException);
                    Assert.AreEqual(malformed, File.ReadAllText(file));
                }
            }
            finally { File.Delete(file); }
        }

        [Test]
        public void ConflictingWorkbookPathsAreRejectedBeforeWriting()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string sub = Path.Combine(root, "B");
            Directory.CreateDirectory(sub);
            string first = Path.Combine(root, "Intro.xlsx");
            string second = Path.Combine(sub, "intro.xls");
            try
            {
                File.WriteAllText(first, "first");
                File.WriteAllText(second, "second");
                var exception = Assert.Throws<TargetInvocationException>(() =>
                    Invoke<string>(typeof(ExcelToCsvConverter), "FindUniqueWorkbook", root, "Intro"));
                Assert.IsInstanceOf<IOException>(exception.InnerException);
                StringAssert.Contains(first, exception.InnerException.Message);
                StringAssert.Contains(second, exception.InnerException.Message);
                Assert.AreEqual("first", File.ReadAllText(first));
                Assert.AreEqual("second", File.ReadAllText(second));
            }
            finally
            {
                File.Delete(first);
                File.Delete(second);
                Directory.Delete(sub);
                Directory.Delete(root);
            }
        }

        [Test]
        public void BothChoiceFormsStopPreviewButQuotedExamplesDoNot()
        {
            Assert.IsTrue(ChainParser.ContainsChoice("choice(Go|jump(2))"));
            Assert.IsTrue(ChainParser.ContainsChoice("wait(1)->choice{Go, jump(2)}"));
            Assert.IsFalse(ChainParser.ContainsChoice("showprompt(\"choice(go)\")"));
        }

        [Test]
        public void LegacyAmpersandsInsideArgumentsAreNotCommands()
        {
            var tokens = ChainLexer.Tokenize("setstringflag(msg,\"A&B\")&wait(1)");
            Assert.AreEqual(3, tokens.Count);
            Assert.AreEqual("setstringflag(msg,\"A&B\")", tokens[0].Text);
        }

        [Test]
        public void ConfirmAndEntryHaveDifferentKeys()
        {
            var entries = VNLocalizationScriptScanner.ScanScriptCsv("A",
                Csv(14, "", "showprompt(Enter)&@Confirm:showprompt(Exit)&showprompt(Again)"));
            CollectionAssert.AreEqual(new[] { "A.7.command.showprompt.0",
                "A.7.confirm.command.showprompt.0", "A.7.confirm.command.showprompt.1" },
                entries.Select(e => e.Key));
        }

        [Test]
        public void ConfirmationContextDoesNotLeakToNextLine()
        {
            try
            {
                VNCommandLocalizationContext.BeginLine("A", "7", true);
                Assert.IsTrue(VNCommandLocalizationContext.IsConfirm);
                VNCommandLocalizationContext.BeginLine("A", "8");
                Assert.IsFalse(VNCommandLocalizationContext.IsConfirm);
            }
            finally { VNCommandLocalizationContext.Clear(); }
        }

        [Test]
        public void SaveEnvelopeRoundTripsAndRejectsWrongKeyAndDamagedData()
        {
            const string json = "{\"LineID\":\"序章\"}";
            string key = new string('K', 32);
            string encoded = Invoke<string>(typeof(AESUtil), "Encrypt", json, key);
            Assert.AreNotEqual(encoded, Invoke<string>(typeof(AESUtil), "Encrypt", json, key));
            Assert.AreEqual(json, Invoke<string>(typeof(AESUtil), "Decrypt", encoded, key, "", false));
            Assert.IsNull(Invoke<string>(typeof(AESUtil), "Decrypt", encoded, new string('B', 32), "", false));
            Assert.IsNull(Invoke<string>(typeof(AESUtil), "Decrypt", encoded.Substring(0, encoded.Length - 5), key, "", true));
            string[] parts = encoded.Split(':');
            parts[2] = Convert.ToBase64String(new byte[16]);
            Assert.IsNull(Invoke<string>(typeof(AESUtil), "Decrypt", string.Join(":", parts), key, "", true));
            var ex = Assert.Throws<TargetInvocationException>(() =>
                Invoke<string>(typeof(AESUtil), "Encrypt", json, new string('字', 32)));
            Assert.IsInstanceOf<InvalidOperationException>(ex.InnerException);
        }

        [Test]
        public void UnauthenticatedLegacyFilesRequireMigrationMode()
        {
            string key = new string('K', 32);
            string iv = new string('I', 16);
            byte[] input = Encoding.UTF8.GetBytes("{}");
            using (var aes = Aes.Create())
            using (var enc = aes.CreateEncryptor(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(iv)))
            {
                string cipher = Convert.ToBase64String(enc.TransformFinalBlock(input, 0, input.Length));
                string withIV = Convert.ToBase64String(Encoding.UTF8.GetBytes(iv)) + ":" + cipher;
                foreach (string legacy in new[] { cipher, withIV })
                {
                    Assert.IsNull(Invoke<string>(typeof(AESUtil), "Decrypt", legacy, key, iv, false));
                    Assert.AreEqual("{}", Invoke<string>(typeof(AESUtil), "Decrypt", legacy, key, iv, true));
                }
            }
        }

        [Test]
        public void ReplacingSaveKeepsPreviousVersionAndCleansTemporaryFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "save.json");
            try
            {
                Invoke<object>(typeof(SaveManager), "WriteAtomic", path, "old");
                Invoke<object>(typeof(SaveManager), "WriteAtomic", path, "new");
                Assert.AreEqual("old", File.ReadAllText(path + ".bak"));
                Assert.AreEqual("new", File.ReadAllText(path));
                Assert.IsEmpty(Directory.GetFiles(dir, "*.tmp"));
            }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".bak");
                if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        }
    }
}
