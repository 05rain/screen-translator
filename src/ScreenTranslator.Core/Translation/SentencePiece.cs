using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>
    /// Minimal SentencePiece unigram encoder (the model type used by OPUS-MT / Marian).
    /// Reads the .spm protobuf directly and approximates the nmt_nfkc normalizer with NFKC.
    /// </summary>
    public sealed class SentencePiece
    {
        public const char SpaceSymbol = '\u2581';
        private const float UnknownPenalty = 10f;

        private readonly Dictionary<string, float> _scores = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly int _maxPieceLength;
        private readonly float _unknownScore;

        private SentencePiece(IEnumerable<(string piece, float score, int type)> pieces)
        {
            var minScore = float.MaxValue;
            foreach (var (piece, score, type) in pieces)
            {
                // 1 = NORMAL, 4 = USER_DEFINED; control/unknown/unused pieces never match input text.
                if (type != 1 && type != 4) continue;
                _scores[piece] = score;
                if (piece.Length > _maxPieceLength) _maxPieceLength = piece.Length;
                if (score < minScore) minScore = score;
            }
            _unknownScore = (minScore == float.MaxValue ? 0 : minScore) - UnknownPenalty;
        }

        public int PieceCount => _scores.Count;

        public static SentencePiece Load(string path)
        {
            using (var fs = File.OpenRead(path)) return Load(fs);
        }

        public static SentencePiece Load(Stream stream)
        {
            var ms = new MemoryStream();
            stream.CopyTo(ms);
            return new SentencePiece(ReadPieces(ms.ToArray()));
        }

        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var nfkc = text.Normalize(NormalizationForm.FormKC);
            var sb = new StringBuilder(nfkc.Length);
            var lastWasSpace = true;
            foreach (var c in nfkc)
            {
                if (char.IsWhiteSpace(c) || c == '\u200B')
                {
                    if (!lastWasSpace) sb.Append(' ');
                    lastWasSpace = true;
                    continue;
                }
                if (char.IsControl(c) || c == '\uFEFF') continue;
                sb.Append(c);
                lastWasSpace = false;
            }
            while (sb.Length > 0 && sb[sb.Length - 1] == ' ') sb.Length--;
            return sb.ToString();
        }

        public List<string> Encode(string text)
        {
            var normalized = Normalize(text);
            var result = new List<string>();
            if (normalized.Length == 0) return result;

            var s = SpaceSymbol + normalized.Replace(' ', SpaceSymbol);
            var n = s.Length;
            var best = new float[n + 1];
            var backLen = new int[n + 1];
            var backUnknown = new bool[n + 1];
            for (var i = 1; i <= n; i++) best[i] = float.NegativeInfinity;

            for (var start = 0; start < n; start++)
            {
                if (float.IsNegativeInfinity(best[start])) continue;
                // Never split a surrogate pair.
                if (char.IsLowSurrogate(s[start])) continue;

                var charLen = char.IsHighSurrogate(s[start]) && start + 1 < n ? 2 : 1;
                var hasSingle = false;
                var maxLen = Math.Min(_maxPieceLength, n - start);
                for (var len = 1; len <= maxLen; len++)
                {
                    var end = start + len;
                    if (end < n && char.IsLowSurrogate(s[end])) continue;
                    if (!_scores.TryGetValue(s.Substring(start, len), out var score)) continue;
                    if (len == charLen) hasSingle = true;
                    var candidate = best[start] + score;
                    if (candidate > best[end])
                    {
                        best[end] = candidate;
                        backLen[end] = len;
                        backUnknown[end] = false;
                    }
                }

                if (!hasSingle)
                {
                    var end = start + charLen;
                    var candidate = best[start] + _unknownScore;
                    if (candidate > best[end])
                    {
                        best[end] = candidate;
                        backLen[end] = charLen;
                        backUnknown[end] = true;
                    }
                }
            }

            var pieces = new List<(string piece, bool unknown)>();
            for (var pos = n; pos > 0; pos -= backLen[pos])
                pieces.Add((s.Substring(pos - backLen[pos], backLen[pos]), backUnknown[pos]));
            pieces.Reverse();

            // SentencePiece merges consecutive unknown pieces into a single token.
            var previousUnknown = false;
            foreach (var (piece, unknown) in pieces)
            {
                if (unknown && previousUnknown)
                    result[result.Count - 1] += piece;
                else
                    result.Add(piece);
                previousUnknown = unknown;
            }
            return result;
        }

        public static string DecodePieces(IEnumerable<string> pieces)
        {
            var sb = new StringBuilder();
            foreach (var p in pieces) sb.Append(p);
            var text = sb.ToString().Replace(SpaceSymbol, ' ');
            return text.StartsWith(" ", StringComparison.Ordinal) ? text.Substring(1) : text;
        }

        private static IEnumerable<(string, float, int)> ReadPieces(byte[] data)
        {
            var pos = 0;
            while (pos < data.Length)
            {
                var tag = ReadVarint(data, ref pos);
                var field = (int)(tag >> 3);
                var wire = (int)(tag & 7);
                if (field == 1 && wire == 2)
                {
                    var len = (int)ReadVarint(data, ref pos);
                    yield return ReadPiece(data, pos, len);
                    pos += len;
                }
                else
                {
                    SkipField(data, ref pos, wire);
                }
            }
        }

        private static (string, float, int) ReadPiece(byte[] data, int start, int length)
        {
            string piece = null;
            float score = 0;
            var type = 1;
            var pos = start;
            var end = start + length;
            while (pos < end)
            {
                var tag = ReadVarint(data, ref pos);
                var field = (int)(tag >> 3);
                var wire = (int)(tag & 7);
                if (field == 1 && wire == 2)
                {
                    var len = (int)ReadVarint(data, ref pos);
                    piece = Encoding.UTF8.GetString(data, pos, len);
                    pos += len;
                }
                else if (field == 2 && wire == 5)
                {
                    score = BitConverter.ToSingle(data, pos);
                    pos += 4;
                }
                else if (field == 3 && wire == 0)
                {
                    type = (int)ReadVarint(data, ref pos);
                }
                else
                {
                    SkipField(data, ref pos, wire);
                }
            }
            return (piece ?? string.Empty, score, type);
        }

        private static ulong ReadVarint(byte[] data, ref int pos)
        {
            ulong result = 0;
            var shift = 0;
            while (true)
            {
                var b = data[pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
        }

        private static void SkipField(byte[] data, ref int pos, int wire)
        {
            switch (wire)
            {
                case 0: ReadVarint(data, ref pos); break;
                case 1: pos += 8; break;
                case 2:
                    var length = (int)ReadVarint(data, ref pos);
                    pos += length;
                    break;
                case 5: pos += 4; break;
                default: throw new InvalidDataException("Unsupported protobuf wire type " + wire);
            }
        }
    }
}
