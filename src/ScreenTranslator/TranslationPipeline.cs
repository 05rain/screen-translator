using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core;
using ScreenTranslator.Core.Text;
using ScreenTranslator.Core.Translation;
using ScreenTranslator.Ocr;

namespace ScreenTranslator
{
    internal enum IssueKind
    {
        OcrMissing,
        ModelsMissing,
        UnsupportedOffline,
        LlmNotConfigured,
    }

    internal sealed class ReadinessIssue
    {
        public ReadinessIssue(IssueKind kind, string message, IReadOnlyList<ModelInfo> models = null)
        {
            Kind = kind;
            Message = message;
            Models = models ?? new ModelInfo[0];
        }

        public IssueKind Kind { get; }
        public string Message { get; }
        public IReadOnlyList<ModelInfo> Models { get; }
    }

    internal sealed class Recognition
    {
        public Recognition(List<TextBlock> blocks, Language language)
        {
            Blocks = blocks;
            Language = language;
        }

        public List<TextBlock> Blocks { get; }
        /// <summary>Language the text was recognized as; differs from the setting in auto mode.</summary>
        public Language Language { get; }
    }

    /// <summary>Screen pixels → OCR lines → paragraphs → translations, with the engine chosen in settings.</summary>
    internal sealed class TranslationPipeline : IDisposable
    {
        private readonly OpenAiTranslator _llm = new OpenAiTranslator();
        private readonly TranslationService _service;

        public TranslationPipeline(AppSettings settings)
        {
            Offline = new OfflineTranslator(AppSettings.ModelsDirectory);
            // Hand the freed model pages back to Windows so the idle tray app shows its real footprint.
            Offline.ModelsUnloaded += (s, e) =>
            {
                using (var process = System.Diagnostics.Process.GetCurrentProcess())
                    Interop.NativeMethods.SetProcessWorkingSetSize(process.Handle, (IntPtr)(-1), (IntPtr)(-1));
            };
            _service = new TranslationService(Offline);
            Apply(settings);
        }

        public OfflineTranslator Offline { get; }
        public AppSettings Settings { get; private set; }

        public Language Source => Languages.Get(Settings.SourceLanguage);
        public Language Target => Languages.Get(Settings.TargetLanguage);

        public void Apply(AppSettings settings)
        {
            Settings = settings.Clone();
            _llm.BaseUrl = settings.LlmBaseUrl;
            _llm.Model = settings.LlmModel;
            _llm.ApiKey = settings.LlmApiKey;
            _service.Engine = settings.UseLlm ? (ITranslator)_llm : Offline;
        }

        /// <summary>
        /// Languages that captures can be recognized in: the chosen source, or in auto mode every candidate whose
        /// Windows OCR component is installed.
        /// </summary>
        public IReadOnlyList<Language> ActiveSources() =>
            Source.IsAuto ? Languages.AutoCandidates.Where(WindowsOcr.IsInstalled).ToList() : (IReadOnlyList<Language>)new[] { Source };

        /// <summary>Offline models the active sources need, or null when the chosen source cannot be translated offline.</summary>
        public List<ModelInfo> MissingModels()
        {
            var missing = new List<ModelInfo>();
            foreach (var source in ActiveSources().Where(s => s.Code != Target.Code))
            {
                var models = Offline.MissingModels(source.Code, Target.Code);
                if (models == null)
                {
                    if (Source.IsAuto) continue;
                    return null;
                }
                missing.AddRange(models.Where(m => !missing.Contains(m)));
            }
            return missing;
        }

        public ReadinessIssue CheckReady()
        {
            var sources = ActiveSources();
            if (sources.Count == 0 || !WindowsOcr.IsInstalled(sources[0]))
                return new ReadinessIssue(IssueKind.OcrMissing, WindowsOcr.MissingMessage(Source.IsAuto ? Languages.Get("en") : Source));

            if (Settings.UseLlm)
            {
                if (string.IsNullOrWhiteSpace(Settings.LlmBaseUrl))
                    return new ReadinessIssue(IssueKind.LlmNotConfigured, "请先在设置中填写大模型 API 地址。");
                var isLocal = Settings.LlmBaseUrl.Contains("localhost") || Settings.LlmBaseUrl.Contains("127.0.0.1");
                if (!isLocal && string.IsNullOrWhiteSpace(Settings.LlmApiKey))
                    return new ReadinessIssue(IssueKind.LlmNotConfigured, "请先在设置中填写大模型 API Key。");
                return null;
            }

            var missing = MissingModels();
            if (missing == null)
                return new ReadinessIssue(IssueKind.UnsupportedOffline, $"离线引擎暂不支持 {Source.DisplayName} → {Target.DisplayName}。请在设置中改用大模型 API，或调整翻译方向。");
            if (missing.Count > 0)
                return new ReadinessIssue(IssueKind.ModelsMissing, "需要先下载离线翻译模型：" + string.Join("、", missing) + "。", missing);
            return null;
        }

        public async Task<Recognition> RecognizeAsync(Bitmap bitmap)
        {
            var source = Source;
            if (source.IsAuto)
            {
                var japanese = Languages.Get("ja");
                var english = Languages.Get("en");
                var englishInstalled = WindowsOcr.IsInstalled(english);
                if (WindowsOcr.IsInstalled(japanese))
                {
                    // The Japanese recognizer also reads Latin text, so one pass tells which language the capture is in;
                    // English captures are read again with the English recognizer, which is more accurate for them.
                    var lines = await WindowsOcr.RecognizeAsync(japanese, bitmap);
                    var detected = TextTools.DetectLanguage(string.Concat(lines.SelectMany(l => l.Words).Select(w => w.Text)));
                    if (detected == "ja" || detected == "zh")
                        return new Recognition(TextLayout.BuildBlocks(lines, true), Languages.Get(detected));
                    if (!englishInstalled)
                        return new Recognition(TextLayout.BuildBlocks(lines, false), english);
                }
                source = english;
            }

            var result = await WindowsOcr.RecognizeAsync(source, bitmap);
            return new Recognition(TextLayout.BuildBlocks(result, source.WrittenWithoutSpaces), source);
        }

        public Task TranslateAsync(Recognition recognition, CancellationToken cancellationToken) =>
            recognition.Language.Code == Target.Code
                ? Task.CompletedTask
                : _service.TranslateBlocksAsync(recognition.Blocks, recognition.Language.Code, Target.Code, cancellationToken);

        public void Dispose()
        {
            Offline.Dispose();
            _llm.Dispose();
        }
    }
}
