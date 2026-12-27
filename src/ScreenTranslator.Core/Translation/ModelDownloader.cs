using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenTranslator.Core.Translation
{
    public enum DownloadSource
    {
        Auto,
        HuggingFace,
        HfMirror,
    }

    public sealed class DownloadProgress
    {
        public DownloadProgress(string model, string file, long received, long total)
        {
            Model = model;
            File = file;
            Received = received;
            Total = total;
        }

        public string Model { get; }
        public string File { get; }
        public long Received { get; }
        /// <summary>Total bytes of the whole model, or 0 while unknown.</summary>
        public long Total { get; }
    }

    public sealed class ModelDownloader : IDisposable
    {
        private const string HuggingFace = "https://huggingface.co";
        private const string HfMirror = "https://hf-mirror.com";
        private readonly HttpClient _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        public static IReadOnlyList<string> Hosts(DownloadSource source)
        {
            switch (source)
            {
                case DownloadSource.HuggingFace: return new[] { HuggingFace };
                case DownloadSource.HfMirror: return new[] { HfMirror };
                // huggingface.co is often unreachable from mainland China, so the mirror is tried as a fallback.
                default: return new[] { HuggingFace, HfMirror };
            }
        }

        public async Task DownloadAsync(ModelInfo model, string targetDir, DownloadSource source, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            Exception lastError = null;
            foreach (var host in Hosts(source))
            {
                try
                {
                    await DownloadFromAsync(host, model, targetDir, progress, cancellationToken).ConfigureAwait(false);
                    await Task.Run(() => OnnxOptimizer.EnsureOptimized(targetDir), cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }
            throw new TranslationException("模型下载失败：" + (lastError?.Message ?? "未知错误") + "。请检查网络，或在设置中切换下载源。", lastError);
        }

        private async Task DownloadFromAsync(string host, ModelInfo model, string targetDir, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(targetDir);
            var sizes = new long[ModelCatalog.Files.Count];
            var total = 0L;
            var done = 0L;

            // Fail fast on an unreachable host before committing to a ~100 MB transfer.
            using (var probe = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(probe.Token, cancellationToken))
            {
                for (var i = 0; i < ModelCatalog.Files.Count; i++)
                {
                    var url = $"{host}/{model.Repo}/resolve/main/{ModelCatalog.Files[i].remote}";
                    using (var head = new HttpRequestMessage(HttpMethod.Head, url))
                    using (var resp = await _http.SendAsync(head, linked.Token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        sizes[i] = resp.Content.Headers.ContentLength ?? 0;
                        total += sizes[i];
                    }
                }
            }

            for (var i = 0; i < ModelCatalog.Files.Count; i++)
            {
                var (remote, local) = ModelCatalog.Files[i];
                var path = Path.Combine(targetDir, local);
                // The optimized decoder no longer matches the remote size, so trust the marker for it.
                var alreadyOptimized = local == "decoder.onnx" && OnnxOptimizer.IsOptimized(targetDir);
                if (File.Exists(path) && sizes[i] > 0 && (alreadyOptimized || new FileInfo(path).Length == sizes[i]))
                {
                    done += sizes[i];
                    progress?.Report(new DownloadProgress(model.Id, local, done, total));
                    continue;
                }

                var temp = path + ".part";
                var url = $"{host}/{model.Repo}/resolve/main/{remote}";
                using (var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    using (var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        var buffer = new byte[81920];
                        int read;
                        var lastReport = DateTime.MinValue;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            await output.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                            done += read;
                            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 150)
                            {
                                lastReport = DateTime.UtcNow;
                                progress?.Report(new DownloadProgress(model.Id, local, done, total));
                            }
                        }
                    }
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
                if (local == "decoder.onnx") OnnxOptimizer.ResetMarker(targetDir);
                progress?.Report(new DownloadProgress(model.Id, local, done, total));
            }
        }

        public static void Delete(string targetDir)
        {
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        }

        public static long InstalledSize(string targetDir) =>
            Directory.Exists(targetDir) ? new DirectoryInfo(targetDir).GetFiles().Where(f => !f.Name.EndsWith(".part", StringComparison.Ordinal)).Sum(f => f.Length) : 0;

        public void Dispose() => _http.Dispose();
    }
}
