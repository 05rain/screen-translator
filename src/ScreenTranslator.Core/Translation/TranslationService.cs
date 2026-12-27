using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core.Text;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>Filters, de-duplicates and caches text before handing it to the active engine.</summary>
    public sealed class TranslationService
    {
        private readonly TranslationCache _cache = new TranslationCache();

        public TranslationService(ITranslator engine)
        {
            Engine = engine;
        }

        public ITranslator Engine { get; set; }

        public void ClearCache() => _cache.Clear();

        public async Task TranslateBlocksAsync(IReadOnlyList<TextBlock> blocks, string from, string to, CancellationToken cancellationToken)
        {
            var texts = blocks.Select(b => b.Text).ToList();
            var translated = await TranslateAsync(texts, from, to, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < blocks.Count; i++) blocks[i].Translation = translated[i];
        }

        /// <summary>Returns one entry per input; null where the text did not need translating.</summary>
        public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string from, string to, CancellationToken cancellationToken)
        {
            var engine = Engine;
            var results = new string[texts.Count];
            var pending = new List<string>();
            for (var i = 0; i < texts.Count; i++)
            {
                var text = texts[i];
                if (from == to || !TextTools.ShouldTranslate(text, from)) continue;
                if (_cache.TryGet(TranslationCache.Key(engine.Id, from, to, text), out var cached)) results[i] = cached;
                else if (!pending.Contains(text)) pending.Add(text);
            }

            if (pending.Count > 0)
            {
                var output = await engine.TranslateAsync(pending, from, to, cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < pending.Count; i++)
                    _cache.Set(TranslationCache.Key(engine.Id, from, to, pending[i]), output[i]);
                for (var i = 0; i < texts.Count; i++)
                {
                    if (results[i] != null) continue;
                    var idx = pending.IndexOf(texts[i]);
                    if (idx >= 0) results[i] = output[idx];
                }
            }
            return results;
        }
    }
}
