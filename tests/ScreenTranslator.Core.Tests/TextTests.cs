using System.Collections.Generic;
using System.Linq;
using ScreenTranslator.Core.Json;
using ScreenTranslator.Core.Text;
using ScreenTranslator.Core.Translation;
using Xunit;

namespace ScreenTranslator.Core.Tests
{
    public class TextTests
    {
        private static OcrLineBox Line(double x, double y, double h, params string[] words)
        {
            var boxes = new List<OcrWordBox>();
            foreach (var w in words)
            {
                var width = w.Length * h * 0.5;
                boxes.Add(new OcrWordBox(w, new Box(x, y, width, h)));
                x += width + h * 0.3;
            }
            return new OcrLineBox(boxes);
        }

        [Theory]
        [InlineData("設定を保存しました。", "ja")]
        [InlineData("HPが回復した", "ja")]
        [InlineData("ゲームを始める Start Options Exit Settings", "ja")]
        [InlineData("设置已保存", "zh")]
        [InlineData("Save changes before closing?", "en")]
        [InlineData("Level 12 HP 300 設定", "en")]
        [InlineData("설정을 저장했습니다", "ko")]
        [InlineData("12:30 OK", null)]
        [InlineData("", null)]
        public void DetectsLanguageFromScript(string text, string expected)
        {
            Assert.Equal(expected, TextTools.DetectLanguage(text));
        }

        [Fact]
        public void AutoSourceIsNotATarget()
        {
            Assert.True(Languages.Get("auto").IsAuto);
            Assert.Equal(Languages.Auto, Languages.Sources[0]);
            Assert.DoesNotContain(Languages.All, l => l.IsAuto);
        }

        [Fact]
        public void JapaneseToChineseGoesThroughEnglish()
        {
            var route = ModelCatalog.Route("ja", "zh");
            Assert.Equal(new[] { "ja-en", "en-zh" }, route.Select(m => m.Id));
        }

        [Fact]
        public void WrappedParagraphLinesAreMerged()
        {
            var lines = new[]
            {
                Line(10, 10, 20, "This", "is", "a", "long", "paragraph", "that"),
                Line(10, 34, 20, "wraps", "onto", "a", "second", "line."),
            };
            var blocks = TextLayout.BuildBlocks(lines, false);
            Assert.Single(blocks);
            Assert.Equal("This is a long paragraph that wraps onto a second line.", blocks[0].Text);
        }

        [Fact]
        public void ShortListItemsStaySeparate()
        {
            var lines = new[]
            {
                Line(10, 10, 20, "Settings"),
                Line(10, 34, 20, "Privacy"),
                Line(10, 58, 20, "About", "this", "app"),
            };
            var blocks = TextLayout.BuildBlocks(lines, false);
            Assert.Equal(new[] { "Settings", "Privacy", "About this app" }, blocks.Select(b => b.Text));
        }

        [Fact]
        public void WideGapsSplitALine()
        {
            var words = new List<OcrWordBox>
            {
                new OcrWordBox("File", new Box(0, 0, 40, 20)),
                new OcrWordBox("Edit", new Box(80, 0, 40, 20)),
                new OcrWordBox("View", new Box(160, 0, 40, 20)),
            };
            var blocks = TextLayout.BuildBlocks(new[] { new OcrLineBox(words) }, false);
            Assert.Equal(new[] { "File", "Edit", "View" }, blocks.Select(b => b.Text));
        }

        [Fact]
        public void OcrSpacesBetweenChineseCharactersAreRemoved()
        {
            Assert.Equal("文件夹设置 Windows 系统", TextTools.CleanOcrText("文 件 夹 设 置 Windows 系 统"));
        }

        [Fact]
        public void ChinesePostProcessingUsesFullWidthPunctuation()
        {
            Assert.Equal("关闭前保存更改吗？", TextTools.PostProcess("关闭前保存更改吗 ?", "zh"));
        }

        [Theory]
        [InlineData("Cancel", "取消( L)", "取消")]
        [InlineData("File", "文件( I)", "文件")]
        [InlineData("Open (recommended)", "打开(推荐)", "打开(推荐)")]
        public void TranslationArtifactsAreRemoved(string source, string translation, string expected)
        {
            Assert.Equal(expected, TextTools.RemoveArtifacts(source, translation));
        }

        [Theory]
        [InlineData("Hello world", "en", true)]
        [InlineData("100% 3.5", "en", false)]
        [InlineData("设置", "en", false)]
        [InlineData("设置", "zh", true)]
        [InlineData("こんにちは", "ja", true)]
        [InlineData("안녕하세요", "ko", true)]
        public void ShouldTranslateChecksSourceScript(string text, string from, bool expected)
        {
            Assert.Equal(expected, TextTools.ShouldTranslate(text, from));
        }

        [Fact]
        public void SentencesAreSplit()
        {
            Assert.Equal(new[] { "Hello there.", "How are you?", "Fine" }, TextTools.SplitSentences("Hello there. How are you? Fine", false));
            Assert.Equal(new[] { "你好。", "再见！" }, TextTools.SplitSentences("你好。再见！", true));
        }

        [Fact]
        public void JsonRoundTrips()
        {
            var json = MiniJson.Serialize(new List<object> { "a\"b", "换行\n", 1.5, true, null });
            var parsed = (List<object>)MiniJson.Parse(json);
            Assert.Equal("a\"b", parsed[0]);
            Assert.Equal("换行\n", parsed[1]);
            Assert.Equal(1.5, parsed[2]);
            Assert.Equal(true, parsed[3]);
            Assert.Null(parsed[4]);
        }

        [Fact]
        public void LlmResponseIsParsed()
        {
            var body = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"```json\\n[\\\"文件\\\", \\\"编辑\\\"]\\n```\"}}]}";
            var result = OpenAiTranslator.ParseResponse(body, new[] { "File", "Edit" });
            Assert.Equal(new[] { "文件", "编辑" }, result);
        }

        [Fact]
        public void LlmResponseWithMissingItemsFallsBackToOriginal()
        {
            var body = "{\"choices\":[{\"message\":{\"content\":\"[\\\"文件\\\"]\"}}]}";
            var result = OpenAiTranslator.ParseResponse(body, new[] { "File", "Edit" });
            Assert.Equal(new[] { "文件", "Edit" }, result);
        }

        [Fact]
        public void RepetitionIsTrimmed()
        {
            var tokens = new List<long> { 1, 2, 3, 3 };
            Assert.True(MarianModel.TrimRepetition(tokens, 3));
            Assert.Equal(new List<long> { 1, 2, 3 }, tokens);

            var ok = new List<long> { 1, 2, 3 };
            Assert.False(MarianModel.TrimRepetition(ok, 4));
            Assert.Equal(new List<long> { 1, 2, 3 }, ok);
        }

        [Fact]
        public void RoutesPivotThroughEnglish()
        {
            Assert.Equal(new[] { "ja-en", "en-zh" }, ModelCatalog.Route("ja", "zh").Select(m => m.Id));
            Assert.Equal(new[] { "en-zh" }, ModelCatalog.Route("en", "zh").Select(m => m.Id));
            Assert.Null(ModelCatalog.Route("zh", "ja"));
        }

        [Fact]
        public void CacheEvictsLeastRecentlyUsed()
        {
            var cache = new TranslationCache(2);
            cache.Set("a", "1");
            cache.Set("b", "2");
            Assert.True(cache.TryGet("a", out _));
            cache.Set("c", "3");
            Assert.False(cache.TryGet("b", out _));
            Assert.True(cache.TryGet("a", out _));
        }
    }
}
