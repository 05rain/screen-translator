using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core.Json;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>Translation through any OpenAI-compatible chat completions API (DeepSeek, Qwen, OpenAI, a local Ollama...).</summary>
    public sealed class OpenAiTranslator : ITranslator, IDisposable
    {
        private const int MaxItemsPerRequest = 40;
        private readonly HttpClient _http;

        public OpenAiTranslator(HttpMessageHandler handler = null)
        {
            _http = handler == null ? new HttpClient() : new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(60);
        }

        public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
        public string ApiKey { get; set; }
        public string Model { get; set; } = "deepseek-chat";

        public string Id => "llm:" + BaseUrl + ":" + Model;

        public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string from, string to, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(BaseUrl)) throw new TranslationException("请在设置中填写大模型 API 地址。");
            var results = new List<string>(texts.Count);
            for (var start = 0; start < texts.Count; start += MaxItemsPerRequest)
            {
                var chunk = texts.Skip(start).Take(MaxItemsPerRequest).ToList();
                results.AddRange(await TranslateChunkAsync(chunk, from, to, cancellationToken).ConfigureAwait(false));
            }
            return results;
        }

        internal static string BuildSystemPrompt(string from, string to) =>
            $"You are a professional software UI and document translator. Translate every string of the JSON array the user sends from {Languages.Get(from).EnglishName} into {Languages.Get(to).EnglishName}. " +
            "The strings are text recognized from a screenshot, so they may contain OCR mistakes; translate the intended meaning. " +
            "Keep product names, code, file paths, numbers and URLs unchanged. Keep translations concise like UI text. " +
            "Reply with only a JSON array of translated strings, with exactly the same number of items in the same order, and nothing else.";

        private async Task<IReadOnlyList<string>> TranslateChunkAsync(List<string> chunk, string from, string to, CancellationToken cancellationToken)
        {
            var body = new Dictionary<string, object>
            {
                ["model"] = Model,
                ["temperature"] = 0,
                ["messages"] = new List<object>
                {
                    new Dictionary<string, object> { ["role"] = "system", ["content"] = BuildSystemPrompt(from, to) },
                    new Dictionary<string, object> { ["role"] = "user", ["content"] = MiniJson.Serialize(chunk) },
                },
            };

            using (var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl.TrimEnd('/') + "/chat/completions"))
            {
                request.Content = new StringContent(MiniJson.Serialize(body), Encoding.UTF8, "application/json");
                if (!string.IsNullOrWhiteSpace(ApiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey.Trim());

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    throw new TranslationException("无法连接大模型 API：" + ex.Message, ex);
                }
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TranslationException("大模型 API 请求超时。", ex);
                }

                using (response)
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        var hint = (int)response.StatusCode == 401 ? "（API Key 无效）" : string.Empty;
                        throw new TranslationException($"大模型 API 返回错误 {(int)response.StatusCode}{hint}：{Truncate(ExtractError(text), 200)}");
                    }
                    return ParseResponse(text, chunk);
                }
            }
        }

        internal static IReadOnlyList<string> ParseResponse(string responseJson, IReadOnlyList<string> originals)
        {
            string content;
            try
            {
                var root = (Dictionary<string, object>)MiniJson.Parse(responseJson);
                var choice = (Dictionary<string, object>)((List<object>)root["choices"])[0];
                content = (string)((Dictionary<string, object>)choice["message"])["content"];
            }
            catch (Exception ex)
            {
                throw new TranslationException("大模型 API 返回了无法识别的内容。", ex);
            }

            var items = ExtractArray(content);
            if (items == null)
            {
                // A single item sometimes comes back as plain text instead of an array.
                if (originals.Count == 1) return new[] { content.Trim().Trim('"') };
                throw new TranslationException("大模型没有按要求返回 JSON 数组，请重试或更换模型。");
            }
            var result = new List<string>(originals.Count);
            for (var i = 0; i < originals.Count; i++)
                result.Add(i < items.Count && items[i] != null ? Convert.ToString(items[i]) : originals[i]);
            return result;
        }

        private static List<object> ExtractArray(string content)
        {
            if (string.IsNullOrEmpty(content)) return null;
            var start = content.IndexOf('[');
            var end = content.LastIndexOf(']');
            if (start < 0 || end <= start) return null;
            try
            {
                return MiniJson.Parse(content.Substring(start, end - start + 1)) as List<object>;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static string ExtractError(string body)
        {
            try
            {
                if (MiniJson.Parse(body) is Dictionary<string, object> root && root.TryGetValue("error", out var err))
                {
                    if (err is Dictionary<string, object> e && e.TryGetValue("message", out var msg)) return Convert.ToString(msg);
                    return Convert.ToString(err);
                }
            }
            catch (FormatException)
            {
            }
            return body;
        }

        private static string Truncate(string s, int max) => s == null || s.Length <= max ? s : s.Substring(0, max) + "…";

        public void Dispose() => _http.Dispose();
    }
}
