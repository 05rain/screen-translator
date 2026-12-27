using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core.Translation;
using Xunit;

namespace ScreenTranslator.Core.Tests
{
    /// <summary>
    /// Runs against a downloaded en-zh model. Set ST_MODELS_DIR to a folder containing "en-zh"
    /// (download it with the app or ModelDownloader); without it these tests pass without checking anything.
    /// </summary>
    public class ModelTests
    {
        private static string ModelsRoot => Environment.GetEnvironmentVariable("ST_MODELS_DIR");

        private static bool HasModel(out string dir)
        {
            dir = ModelsRoot == null ? null : Path.Combine(ModelsRoot, "en-zh");
            return dir != null && File.Exists(Path.Combine(dir, "encoder.onnx"));
        }

        // Expected ids produced by the reference Python sentencepiece + transformers MarianTokenizer.
        [Theory]
        [InlineData("Hello world", new long[] { 5, 3828, 431, 0 })]
        [InlineData("Save changes before closing?", new long[] { 5, 18654, 1925, 438, 10297, 25, 0 })]
        [InlineData("The quick brown fox jumps over the lazy dog.", new long[] { 5, 26, 9122, 42380, 52548, 19685, 24, 287, 3, 53650, 9472, 6, 0 })]
        [InlineData("Don't show this again", new long[] { 5, 1303, 23, 60, 2446, 58, 1210, 0 })]
        [InlineData("Café  naïve — 3.5 GHz, 100%", new long[] { 5, 328, 8413, 1062, 30246, 32200, 411, 8, 920, 27854, 8, 32227, 3644, 2, 2520, 1003, 0 })]
        public void TokenizerMatchesReference(string text, long[] expected)
        {
            if (!HasModel(out var dir)) return;
            var tokenizer = new MarianTokenizer(dir, ">>cmn_Hans<<");
            Assert.Equal(expected, tokenizer.Encode(text));
        }

        /// <summary>Compares against a file of reference encodings ({text, ids} objects) when ST_MODELS_DIR has one.</summary>
        [Fact]
        public void TokenizerMatchesReferenceCorpus()
        {
            if (!HasModel(out var dir)) return;
            var casesPath = Path.Combine(ModelsRoot, "tokenizer-cases.json");
            if (!File.Exists(casesPath)) return;
            var tokenizer = new MarianTokenizer(dir, ">>cmn_Hans<<");
            var cases = (System.Collections.Generic.List<object>)Json.MiniJson.Parse(File.ReadAllText(casesPath));
            var mismatches = cases.Cast<System.Collections.Generic.Dictionary<string, object>>()
                .Select(c => (text: (string)c["text"], expected: ((System.Collections.Generic.List<object>)c["ids"]).Select(Convert.ToInt64).ToArray()))
                .Where(c => !c.expected.SequenceEqual(tokenizer.Encode(c.text)))
                .Select(c => $"{c.text} | expected {string.Join(",", c.expected)} | got {string.Join(",", tokenizer.Encode(c.text))}")
                .ToList();
            Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
        }

        [Fact]
        public void TranslatesEnglishToChinese()
        {
            if (!HasModel(out var dir)) return;
            using (var model = new MarianModel(dir, ">>cmn_Hans<<"))
            {
                var result = model.Translate(new[] { "Settings", "Click here to download the latest version of the software." });
                Assert.Equal("设置", result[0]);
                Assert.Equal("点击这里下载软件的最新版本 。", result[1]);
            }
        }

        [Fact]
        public async Task OfflineTranslatorSplitsSentencesAndPostProcesses()
        {
            if (!HasModel(out _)) return;
            using (var translator = new OfflineTranslator(ModelsRoot))
            {
                var result = await translator.TranslateAsync(new[] { "Save changes before closing? Click here to download the latest version of the software." }, "en", "zh", CancellationToken.None);
                Assert.Equal("关闭前保存更改吗？点击这里下载软件的最新版本。", result.Single());
            }
        }
    }
}
