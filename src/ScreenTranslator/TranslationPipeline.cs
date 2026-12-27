using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core;
using ScreenTranslator.Core.Text;
using ScreenTranslator.Core.Translation;
using ScreenTranslator.Ocr;
using Windows.Media.Ocr;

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

    /// <summary>Screen pixels → OCR lines → paragraphs → translations, with the engine chosen in settings.</summary>
    internal sealed class TranslationPipeline : IDisposable
    {
        private readonly OpenAiTranslator _llm = new OpenAiTranslator();
        private readonly TranslationService _service;
        private OcrEngine _ocr;
        private string _ocrLanguage;

        public TranslationPipeline(AppSettings settings)
        {
            Offline = new OfflineTranslator(AppSettings.ModelsDirectory);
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
            if (_ocrLanguage != settings.SourceLanguage)
            {
                _ocr = null;
                _ocrLanguage = null;
            }
        }

        public ReadinessIssue CheckReady()
        {
            if (!WindowsOcr.IsInstalled(Source))
                return new ReadinessIssue(IssueKind.OcrMissing, WindowsOcr.MissingMessage(Source));

            if (Settings.UseLlm)
            {
                if (string.IsNullOrWhiteSpace(Settings.LlmBaseUrl))
                    return new ReadinessIssue(IssueKind.LlmNotConfigured, "请先在设置中填写大模型 API 地址。");
                var isLocal = Settings.LlmBaseUrl.Contains("localhost") || Settings.LlmBaseUrl.Contains("127.0.0.1");
                if (!isLocal && string.IsNullOrWhiteSpace(Settings.LlmApiKey))
                    return new ReadinessIssue(IssueKind.LlmNotConfigured, "请先在设置中填写大模型 API Key。");
                return null;
            }

            var missing = Offline.MissingModels(Source.Code, Target.Code);
            if (missing == null)
                return new ReadinessIssue(IssueKind.UnsupportedOffline, $"离线引擎暂不支持 {Source.DisplayName} → {Target.DisplayName}。请在设置中改用大模型 API，或调整翻译方向。");
            if (missing.Count > 0)
                return new ReadinessIssue(IssueKind.ModelsMissing, "需要先下载离线翻译模型：" + string.Join("、", missing) + "。", missing);
            return null;
        }

        public async Task<List<TextBlock>> RecognizeAsync(Bitmap bitmap)
        {
            if (_ocr == null || _ocrLanguage != Source.Code)
            {
                _ocr = WindowsOcr.CreateEngine(Source) ?? throw new InvalidOperationException(WindowsOcr.MissingMessage(Source));
                _ocrLanguage = Source.Code;
            }
            var lines = await WindowsOcr.RecognizeAsync(_ocr, bitmap);
            return TextLayout.BuildBlocks(lines, Source.WrittenWithoutSpaces);
        }

        public Task TranslateAsync(IReadOnlyList<TextBlock> blocks, CancellationToken cancellationToken) =>
            _service.TranslateBlocksAsync(blocks, Source.Code, Target.Code, cancellationToken);

        public void Dispose()
        {
            Offline.Dispose();
            _llm.Dispose();
        }
    }
}
