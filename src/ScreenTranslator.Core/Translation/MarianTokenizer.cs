using System;
using System.Collections.Generic;
using System.IO;
using ScreenTranslator.Core.Json;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>Matches transformers' MarianTokenizer: SentencePiece pieces mapped through the shared vocab.json.</summary>
    public sealed class MarianTokenizer
    {
        private readonly SentencePiece _source;
        private readonly Dictionary<string, int> _vocab;
        private readonly string[] _pieces;
        private readonly int? _prefixId;

        public MarianTokenizer(string modelDir, string targetPrefix)
        {
            _source = SentencePiece.Load(Path.Combine(modelDir, "source.spm"));
            var json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(modelDir, "vocab.json")));
            _vocab = new Dictionary<string, int>(json.Count, StringComparer.Ordinal);
            var max = 0;
            foreach (var kv in json)
            {
                var id = Convert.ToInt32(kv.Value);
                _vocab[kv.Key] = id;
                if (id > max) max = id;
            }
            _pieces = new string[max + 1];
            foreach (var kv in _vocab) _pieces[kv.Value] = kv.Key;

            EosId = Lookup("</s>", 0);
            UnkId = Lookup("<unk>", 1);
            PadId = Lookup("<pad>", max);
            if (!string.IsNullOrEmpty(targetPrefix) && _vocab.TryGetValue(targetPrefix, out var prefixId)) _prefixId = prefixId;
        }

        public int EosId { get; }
        public int UnkId { get; }
        public int PadId { get; }
        public int VocabSize => _pieces.Length;

        private int Lookup(string token, int fallback) => _vocab.TryGetValue(token, out var id) ? id : fallback;

        public List<long> Encode(string text, int maxTokens = 256)
        {
            var ids = new List<long>();
            if (_prefixId.HasValue) ids.Add(_prefixId.Value);
            foreach (var piece in _source.Encode(text))
            {
                if (ids.Count >= maxTokens - 1) break;
                ids.Add(_vocab.TryGetValue(piece, out var id) ? id : UnkId);
            }
            ids.Add(EosId);
            return ids;
        }

        public string Decode(IEnumerable<long> ids)
        {
            var pieces = new List<string>();
            foreach (var id in ids)
            {
                if (id == EosId || id == PadId || id == UnkId || id < 0 || id >= _pieces.Length) continue;
                var piece = _pieces[id];
                if (piece == null || (piece.StartsWith(">>", StringComparison.Ordinal) && piece.EndsWith("<<", StringComparison.Ordinal))) continue;
                pieces.Add(piece);
            }
            return SentencePiece.DecodePieces(pieces).Trim();
        }
    }
}
