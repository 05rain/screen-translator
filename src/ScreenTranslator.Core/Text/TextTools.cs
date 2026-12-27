using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenTranslator.Core.Text
{
    public static class TextTools
    {
        private static readonly Regex LatinSentenceEnd = new Regex(@"(?<=[.!?…])\s+(?=[\p{Lu}\p{N}""'“‘(\[])", RegexOptions.Compiled);
        private static readonly Regex CjkSentenceEnd = new Regex(@"(?<=[。！？!?])", RegexOptions.Compiled);
        private static readonly Regex SpaceBetweenCjk = new Regex(@"(?<=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsCJKSymbolsandPunctuation}\uFF00-\uFFEF])\s+(?=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsCJKSymbolsandPunctuation}\uFF00-\uFFEF])", RegexOptions.Compiled);
        private static readonly Regex AsciiPunctAfterCjk = new Regex(@"(?<=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}])\s*([,?!:;])\s*", RegexOptions.Compiled);
        private const int MaxSentenceChars = 300;

        public static bool IsCjk(char c) =>
            (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xF900 && c <= 0xFAFF);

        public static bool IsHangul(char c) => (c >= 0xAC00 && c <= 0xD7AF) || (c >= 0x1100 && c <= 0x11FF) || (c >= 0x3130 && c <= 0x318F);

        public static bool IsKana(char c) => (c >= 0x3040 && c <= 0x30FF) || (c >= 0xFF66 && c <= 0xFF9F);

        /// <summary>
        /// Guesses the language of recognized screen text from its script: any kana means Japanese (Japanese UI
        /// mixes kana into almost every screen), otherwise ideographs mean Chinese, Hangul Korean, Latin English.
        /// Returns null when there is nothing to judge.
        /// </summary>
        public static string DetectLanguage(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int kana = 0, ideographs = 0, hangul = 0, latin = 0;
            foreach (var c in text)
            {
                if (IsKana(c)) kana++;
                else if (IsCjk(c)) ideographs++;
                else if (IsHangul(c)) hangul++;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) latin++;
            }
            if (kana >= 2 || (kana >= 1 && kana + ideographs >= latin)) return "ja";
            // A CJK character carries about as much as a short Latin word; ties go to the language worth translating.
            var words = latin / 3;
            if (Math.Max(ideographs, Math.Max(hangul, words)) == 0) return null;
            if (words >= ideographs && words >= hangul) return "en";
            return hangul > ideographs ? "ko" : "zh";
        }

        /// <summary>Windows OCR puts a space between every CJK character; remove those.</summary>
        public static string CleanOcrText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            return SpaceBetweenCjk.Replace(text.Trim(), string.Empty);
        }

        /// <summary>
        /// True when the text contains enough characters of the source script to be worth translating.
        /// Numbers, symbols, and text that is already in another script are left alone.
        /// </summary>
        public static bool ShouldTranslate(string text, string from)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            int count;
            switch (from)
            {
                case "zh": count = text.Count(c => c >= 0x4E00 && c <= 0x9FFF); return count >= 1;
                case "ja": count = text.Count(IsCjk); return count >= 1;
                case "ko": count = text.Count(IsHangul); return count >= 1;
                case "ru": count = text.Count(c => c >= 0x0400 && c <= 0x04FF); return count >= 2;
                default:
                    count = text.Count(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= 0xC0 && c <= 0x24F));
                    return count >= 2;
            }
        }

        public static List<string> SplitSentences(string text, bool cjk)
        {
            var parts = (cjk ? CjkSentenceEnd.Split(text) : LatinSentenceEnd.Split(text))
                .Select(p => p.Trim())
                .Where(p => p.Length > 0);
            var result = new List<string>();
            foreach (var part in parts)
            {
                if (part.Length <= MaxSentenceChars) { result.Add(part); continue; }
                result.AddRange(SplitLong(part, cjk));
            }
            return result;
        }

        private static IEnumerable<string> SplitLong(string text, bool cjk)
        {
            var remaining = text;
            while (remaining.Length > MaxSentenceChars)
            {
                var cut = remaining.LastIndexOfAny(cjk ? new[] { '，', '；', '、', ',' } : new[] { ';', ',', ':', ' ' }, MaxSentenceChars);
                if (cut < MaxSentenceChars / 3) cut = MaxSentenceChars;
                yield return remaining.Substring(0, cut + 1).Trim();
                remaining = remaining.Substring(cut + 1);
            }
            if (remaining.Trim().Length > 0) yield return remaining.Trim();
        }

        public static string JoinSentences(IEnumerable<string> sentences, bool targetWithoutSpaces) =>
            string.Join(targetWithoutSpaces ? string.Empty : " ", sentences.Where(s => !string.IsNullOrWhiteSpace(s)));

        /// <summary>Tidies model output for the target language (full-width punctuation and no stray spaces in Chinese).</summary>
        public static string PostProcess(string text, string to)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            text = text.Trim();
            if (to != "zh" && to != "ja") return text;
            text = AsciiPunctAfterCjk.Replace(text, m => ToFullWidth(m.Groups[1].Value[0]).ToString());
            text = SpaceBetweenCjk.Replace(text, string.Empty);
            return text;
        }

        private static char ToFullWidth(char c)
        {
            switch (c)
            {
                case ',': return '，';
                case '?': return '？';
                case '!': return '！';
                case ':': return '：';
                case ';': return '；';
                default: return c;
            }
        }

        private static readonly Regex StrayParenthesis = new Regex(@"\s*[\(（]\s*[A-Za-z]?\s*[\)）]", RegexOptions.Compiled);

        /// <summary>
        /// OPUS-MT often appends menu-accelerator style junk such as "( L)" to one-word inputs; drop it unless
        /// the source itself had parentheses.
        /// </summary>
        public static string RemoveArtifacts(string source, string translation)
        {
            if (string.IsNullOrEmpty(translation) || (source ?? string.Empty).IndexOfAny(new[] { '(', '（' }) >= 0) return translation;
            return StrayParenthesis.Replace(translation, string.Empty).Trim();
        }

        /// <summary>Joins OCR lines of one paragraph: spaces for Latin scripts, nothing for CJK, and repairs hyphenated line breaks.</summary>
        public static string JoinLines(IEnumerable<string> lines, bool withoutSpaces)
        {
            var sb = new StringBuilder();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (sb.Length == 0) { sb.Append(line); continue; }
                if (withoutSpaces) { sb.Append(line); continue; }
                if (sb.Length >= 2 && sb[sb.Length - 1] == '-' && char.IsLetter(sb[sb.Length - 2]) && char.IsLower(line[0]))
                {
                    sb.Length--;
                    sb.Append(line);
                    continue;
                }
                sb.Append(' ').Append(line);
            }
            return sb.ToString();
        }
    }
}
