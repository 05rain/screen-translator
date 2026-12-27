using System;
using System.Collections.Generic;
using System.Linq;

namespace ScreenTranslator.Core
{
    public sealed class Language
    {
        public Language(string code, string displayName, string englishName, string ocrTag, bool noSpaces)
        {
            Code = code;
            DisplayName = displayName;
            EnglishName = englishName;
            OcrTag = ocrTag;
            WrittenWithoutSpaces = noSpaces;
        }

        /// <summary>Short code used in settings and model ids (en, zh, ja ...).</summary>
        public string Code { get; }
        public string DisplayName { get; }
        public string EnglishName { get; }
        /// <summary>BCP-47 prefix matched against the Windows OCR recognizer languages.</summary>
        public string OcrTag { get; }
        public bool WrittenWithoutSpaces { get; }

        public override string ToString() => DisplayName;
    }

    public static class Languages
    {
        public static readonly IReadOnlyList<Language> All = new[]
        {
            new Language("en", "英语", "English", "en", false),
            new Language("zh", "简体中文", "Simplified Chinese", "zh-Hans", true),
            new Language("ja", "日语", "Japanese", "ja", true),
            new Language("ko", "韩语", "Korean", "ko", false),
            new Language("fr", "法语", "French", "fr", false),
            new Language("de", "德语", "German", "de", false),
            new Language("es", "西班牙语", "Spanish", "es", false),
            new Language("ru", "俄语", "Russian", "ru", false),
        };

        public static Language Get(string code) =>
            All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) ?? All[0];
    }
}
