using System.Collections.Generic;
using System.Linq;

namespace ScreenTranslator.Core.Translation
{
    public sealed class ModelInfo
    {
        public ModelInfo(string from, string to, string repo, string targetPrefix, int sizeMb)
        {
            From = from;
            To = to;
            Repo = repo;
            TargetPrefix = targetPrefix;
            SizeMb = sizeMb;
        }

        public string Id => From + "-" + To;
        public string From { get; }
        public string To { get; }
        /// <summary>Hugging Face repository holding the ONNX export.</summary>
        public string Repo { get; }
        /// <summary>Target-language token that multi-target OPUS-MT models require at the start of the input.</summary>
        public string TargetPrefix { get; }
        public int SizeMb { get; }

        public string DisplayName => $"{Languages.Get(From).DisplayName} → {Languages.Get(To).DisplayName}";

        public override string ToString() => DisplayName;
    }

    public static class ModelCatalog
    {
        /// <summary>Remote path in the repository → local file name.</summary>
        public static readonly IReadOnlyList<(string remote, string local)> Files = new[]
        {
            ("onnx/encoder_model_quantized.onnx", "encoder.onnx"),
            ("onnx/decoder_model_merged_quantized.onnx", "decoder.onnx"),
            ("source.spm", "source.spm"),
            ("target.spm", "target.spm"),
            ("vocab.json", "vocab.json"),
        };

        public static readonly IReadOnlyList<ModelInfo> All = new[]
        {
            new ModelInfo("en", "zh", "Xenova/opus-mt-en-zh", ">>cmn_Hans<<", 108),
            new ModelInfo("zh", "en", "Xenova/opus-mt-zh-en", null, 108),
            // FuguMT (Marian, CC BY-SA 4.0): clearly better than OPUS-MT ja-en on Japanese UI and game text.
            new ModelInfo("ja", "en", "Kadonox/fugumt-ja-en-onnx", null, 145),
            new ModelInfo("ko", "en", "Xenova/opus-mt-ko-en", null, 108),
            new ModelInfo("fr", "en", "Xenova/opus-mt-fr-en", null, 103),
            new ModelInfo("de", "en", "Xenova/opus-mt-de-en", null, 102),
            new ModelInfo("es", "en", "Xenova/opus-mt-es-en", null, 108),
            new ModelInfo("ru", "en", "Xenova/opus-mt-ru-en", null, 106),
        };

        public static ModelInfo Find(string from, string to) => All.FirstOrDefault(m => m.From == from && m.To == to);

        /// <summary>
        /// Models to chain for a language pair: a direct model when one exists, otherwise a pivot through English.
        /// Returns null when the pair cannot be translated offline.
        /// </summary>
        public static IReadOnlyList<ModelInfo> Route(string from, string to)
        {
            if (from == to) return new ModelInfo[0];
            var direct = Find(from, to);
            if (direct != null) return new[] { direct };
            var first = Find(from, "en");
            var second = Find("en", to);
            if (first != null && second != null) return new[] { first, second };
            return null;
        }
    }
}
