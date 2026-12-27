using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using ScreenTranslator.Core.Text;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using CoreLanguage = ScreenTranslator.Core.Language;

namespace ScreenTranslator.Ocr
{
    /// <summary>
    /// Text recognition with the OCR engine built into Windows 10/11 (Windows.Media.Ocr): no extra download,
    /// fast, and light on memory. Each language needs its Windows OCR component installed.
    /// </summary>
    /// <remarks>
    /// WinRT types only appear inside methods that run after <see cref="IsSupported"/> succeeded and never in
    /// field types, so on systems without Windows.Media.Ocr the rest of the app still starts and explains why.
    /// </remarks>
    internal static class WindowsOcr
    {
        private static readonly Lazy<bool> Supported = new Lazy<bool>(Probe);
        private static readonly Dictionary<string, object> Engines = new Dictionary<string, object>();

        public static bool IsSupported => Supported.Value;

        private static bool Probe()
        {
            try
            {
                return ProbeCore() > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static uint ProbeCore() => OcrEngine.MaxImageDimension;

        public static IReadOnlyList<string> InstalledLanguageTags()
        {
            if (!IsSupported) return new string[0];
            try
            {
                return QueryLanguageTags();
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<string> QueryLanguageTags() =>
            OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

        public static bool IsInstalled(CoreLanguage language) => FindTag(language) != null;

        private static string FindTag(CoreLanguage language) =>
            InstalledLanguageTags().FirstOrDefault(t => t.Equals(language.OcrTag, StringComparison.OrdinalIgnoreCase)
                                                        || t.StartsWith(language.OcrTag + "-", StringComparison.OrdinalIgnoreCase));

        /// <summary>The capability name to pass to Add-WindowsCapability for a language.</summary>
        public static string CapabilityName(CoreLanguage language)
        {
            switch (language.Code)
            {
                case "zh": return "Language.OCR~~~zh-CN~0.0.1.0";
                case "ja": return "Language.OCR~~~ja-JP~0.0.1.0";
                case "ko": return "Language.OCR~~~ko-KR~0.0.1.0";
                case "fr": return "Language.OCR~~~fr-FR~0.0.1.0";
                case "de": return "Language.OCR~~~de-DE~0.0.1.0";
                case "es": return "Language.OCR~~~es-ES~0.0.1.0";
                case "ru": return "Language.OCR~~~ru-RU~0.0.1.0";
                default: return "Language.OCR~~~en-US~0.0.1.0";
            }
        }

        public static string InstallCommand(CoreLanguage language) =>
            $"Add-WindowsCapability -Online -Name \"{CapabilityName(language)}\"";

        public static string MissingMessage(CoreLanguage language) =>
            !IsSupported
                ? "当前系统不支持 Windows 内置文字识别（需要 Windows 10 1903 或更高版本，或 Windows 11）。"
                : $"Windows 未安装「{language.DisplayName}」文字识别组件。请在 设置 → 时间和语言 → 语言和区域 中添加{language.DisplayName}，" +
                  $"或以管理员身份在 PowerShell 中运行：{InstallCommand(language)}";

        /// <summary>Recognizes text in the bitmap and returns lines with word boxes in bitmap pixel coordinates.</summary>
        public static Task<List<OcrLineBox>> RecognizeAsync(CoreLanguage language, Bitmap source)
        {
            var tag = IsSupported ? FindTag(language) : null;
            if (tag == null) throw new InvalidOperationException(MissingMessage(language));
            return RecognizeCoreAsync(tag, source);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task<List<OcrLineBox>> RecognizeCoreAsync(string tag, Bitmap source)
        {
            OcrEngine engine;
            lock (Engines)
            {
                if (!Engines.TryGetValue(tag, out var cached) || !(cached is OcrEngine existing))
                {
                    existing = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(tag))
                               ?? throw new InvalidOperationException("无法创建 Windows 文字识别引擎。");
                    Engines[tag] = existing;
                }
                engine = existing;
            }

            var scale = ChooseScale(source.Width, source.Height);
            using (var prepared = scale == 1.0 ? null : Resize(source, scale))
            {
                var bmp = prepared ?? source;
                using (var softwareBitmap = ToSoftwareBitmap(bmp))
                {
                    var result = await engine.RecognizeAsync(softwareBitmap);
                    var lines = new List<OcrLineBox>();
                    foreach (var line in result.Lines)
                    {
                        var words = line.Words
                            .Select(w => new OcrWordBox(w.Text, new Box(w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height).Scale(1.0 / scale)))
                            .ToList();
                        if (words.Count > 0) lines.Add(new OcrLineBox(words));
                    }
                    return lines;
                }
            }
        }

        /// <summary>Windows OCR is noticeably more accurate on small UI text when the image is enlarged.</summary>
        private static double ChooseScale(int width, int height)
        {
            var max = (double)OcrEngine.MaxImageDimension;
            var scale = width * height < 1_500_000 ? 2.0 : 1.0;
            scale = Math.Min(scale, max / Math.Max(width, height));
            return scale;
        }

        private static Bitmap Resize(Bitmap source, double scale)
        {
            var w = Math.Max(1, (int)Math.Round(source.Width * scale));
            var h = Math.Max(1, (int)Math.Round(source.Height * scale));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, w, h));
            }
            return bmp;
        }

        private static SoftwareBitmap ToSoftwareBitmap(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var bytes = new byte[data.Stride * bmp.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                var softwareBitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, bmp.Width, bmp.Height, BitmapAlphaMode.Premultiplied);
                softwareBitmap.CopyFromBuffer(bytes.AsBuffer());
                return softwareBitmap;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
    }
}
