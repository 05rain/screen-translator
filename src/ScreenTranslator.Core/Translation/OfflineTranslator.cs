using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core.Text;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>
    /// Offline translation with OPUS-MT models. Models are loaded on first use and unloaded after a period
    /// without requests, so the app idles at a few tens of MB.
    /// </summary>
    public sealed class OfflineTranslator : ITranslator, IDisposable
    {
        private readonly string _modelsRoot;
        private readonly Dictionary<string, MarianModel> _loaded = new Dictionary<string, MarianModel>();
        private readonly Dictionary<string, DateTime> _lastUsed = new Dictionary<string, DateTime>();
        private readonly object _gate = new object();
        private readonly Timer _idleTimer;
        private int _activeCalls;

        public OfflineTranslator(string modelsRoot)
        {
            _modelsRoot = modelsRoot;
            _idleTimer = new Timer(_ => UnloadIdle(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        }

        public string Id => "offline";

        /// <summary>How long a model may sit unused before it is unloaded to free memory.</summary>
        public TimeSpan IdleUnloadAfter { get; set; } = TimeSpan.FromMinutes(3);

        public int Threads { get; set; }

        public string ModelDirectory(ModelInfo model) => Path.Combine(_modelsRoot, model.Id);

        public bool IsInstalled(ModelInfo model) =>
            ModelCatalog.Files.All(f => File.Exists(Path.Combine(ModelDirectory(model), f.local)));

        /// <summary>Models of the route that still need downloading; null when the pair is not supported offline.</summary>
        public IReadOnlyList<ModelInfo> MissingModels(string from, string to)
        {
            var route = ModelCatalog.Route(from, to);
            return route?.Where(m => !IsInstalled(m)).ToList();
        }

        public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string from, string to, CancellationToken cancellationToken)
        {
            var route = ModelCatalog.Route(from, to);
            if (route == null)
                throw new TranslationException($"离线引擎暂不支持 {Languages.Get(from).DisplayName} → {Languages.Get(to).DisplayName}，请在设置中改用大模型 API。");
            var missing = route.Where(m => !IsInstalled(m)).ToList();
            if (missing.Count > 0)
                throw new TranslationException("离线翻译模型尚未下载：" + string.Join("、", missing.Select(m => m.DisplayName)) + "。请在设置中下载。");

            IReadOnlyList<string> current = texts;
            foreach (var model in route)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stageInput = current;
                current = await Task.Run(() => TranslateStage(model, stageInput), cancellationToken).ConfigureAwait(false);
            }
            return current.Select(t => TextTools.PostProcess(t, to)).ToList();
        }

        private IReadOnlyList<string> TranslateStage(ModelInfo info, IReadOnlyList<string> texts)
        {
            var sourceCjk = Languages.Get(info.From).WrittenWithoutSpaces;
            var targetCjk = Languages.Get(info.To).WrittenWithoutSpaces;

            // Translate sentence by sentence: OPUS-MT is trained on sentences and degrades on long paragraphs.
            var sentences = new List<string>();
            var spans = new List<(int start, int count)>();
            foreach (var text in texts)
            {
                var parts = TextTools.SplitSentences(text ?? string.Empty, sourceCjk);
                spans.Add((sentences.Count, parts.Count));
                sentences.AddRange(parts);
            }

            Interlocked.Increment(ref _activeCalls);
            try
            {
                var model = GetModel(info);
                var unique = sentences.Distinct().ToList();
                var translated = model.Translate(unique);
                var lookup = new Dictionary<string, string>();
                for (var i = 0; i < unique.Count; i++) lookup[unique[i]] = TextTools.RemoveArtifacts(unique[i], translated[i]);
                return spans.Select(s => TextTools.JoinSentences(sentences.Skip(s.start).Take(s.count).Select(x => lookup[x]), targetCjk)).ToList();
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
                lock (_gate) _lastUsed[info.Id] = DateTime.UtcNow;
            }
        }

        private MarianModel GetModel(ModelInfo info)
        {
            lock (_gate)
            {
                if (!_loaded.TryGetValue(info.Id, out var model))
                {
                    model = new MarianModel(ModelDirectory(info), info.TargetPrefix, Threads);
                    _loaded[info.Id] = model;
                }
                _lastUsed[info.Id] = DateTime.UtcNow;
                return model;
            }
        }

        /// <summary>Loads the models of a route ahead of time so the first translation is not delayed.</summary>
        public Task WarmUpAsync(string from, string to) => Task.Run(() =>
        {
            var route = ModelCatalog.Route(from, to);
            if (route == null) return;
            foreach (var m in route.Where(IsInstalled)) GetModel(m);
        });

        private void UnloadIdle()
        {
            if (Volatile.Read(ref _activeCalls) > 0) return;
            List<MarianModel> toDispose;
            lock (_gate)
            {
                var cutoff = DateTime.UtcNow - IdleUnloadAfter;
                var ids = _loaded.Keys.Where(id => _lastUsed.TryGetValue(id, out var t) && t < cutoff).ToList();
                toDispose = ids.Select(id => _loaded[id]).ToList();
                foreach (var id in ids) _loaded.Remove(id);
            }
            if (toDispose.Count == 0) return;
            foreach (var m in toDispose) m.Dispose();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            ModelsUnloaded?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Raised on a background thread after idle models were released.</summary>
        public event EventHandler ModelsUnloaded;

        public void UnloadAll()
        {
            List<MarianModel> all;
            lock (_gate)
            {
                all = _loaded.Values.ToList();
                _loaded.Clear();
            }
            foreach (var m in all) m.Dispose();
        }

        public void Dispose()
        {
            _idleTimer.Dispose();
            UnloadAll();
        }
    }
}
