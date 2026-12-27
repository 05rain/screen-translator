using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>
    /// Runs an OPUS-MT (Marian) ONNX export: one encoder pass, then batched greedy decoding with a KV cache
    /// through the merged decoder (use_cache_branch=false on the first step, true afterwards).
    /// </summary>
    public sealed class MarianModel : IDisposable
    {
        private const int MaxBatch = 16;

        private readonly InferenceSession _encoder;
        private readonly InferenceSession _decoder;
        private readonly MarianTokenizer _tokenizer;
        private readonly int _layers;
        private readonly int _heads;
        private readonly int _headDim;
        private readonly string[] _decoderOutputNames;
        private readonly object _gate = new object();
        // Kept for the model's lifetime: an inline `new RunOptions()` can be finalized while a Run is still using it.
        private readonly RunOptions _runOptions = new RunOptions();

        public MarianModel(string modelDir, string targetPrefix, int threads = 0)
        {
            _tokenizer = new MarianTokenizer(modelDir, targetPrefix);
            OnnxOptimizer.EnsureOptimized(modelDir);
            using (var options = CreateOptions(threads))
            {
                _encoder = new InferenceSession(Path.Combine(modelDir, "encoder.onnx"), options);
                _decoder = new InferenceSession(Path.Combine(modelDir, "decoder.onnx"), options);
            }

            _layers = _decoder.InputMetadata.Keys.Count(k => k.StartsWith("past_key_values.", StringComparison.Ordinal) && k.EndsWith(".decoder.key", StringComparison.Ordinal));
            var dims = _decoder.InputMetadata["past_key_values.0.decoder.key"].Dimensions;
            _heads = dims[1];
            _headDim = dims[3];
            _decoderOutputNames = _decoder.OutputMetadata.Keys.ToArray();
        }

        private static SessionOptions CreateOptions(int threads)
        {
            var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                // The arena keeps peak allocations around forever; disabling it keeps idle memory low.
                EnableCpuMemArena = false,
                // One thread by default: multi-threaded runs gave nondeterministic, sometimes garbled output under
                // Wine, and a single thread keeps CPU free for the game or app being translated. Costs ~0.3 s per screen.
                IntraOpNumThreads = threads > 0 ? threads : 1,
                InterOpNumThreads = 1,
            };
            // Prepacking keeps a second, re-laid-out copy of every quantized weight: ~2x faster MatMuls for
            // ~60 MB more memory. Memory matters more here, and decoding stays well under a second per screen.
            options.AddSessionConfigEntry("session.disable_prepacking", "1");
            return options;
        }

        public IReadOnlyList<string> Translate(IReadOnlyList<string> sentences)
        {
            var results = new string[sentences.Count];
            // Sorting by length keeps padding (wasted compute) low inside each batch.
            var order = Enumerable.Range(0, sentences.Count)
                .Select(i => (index: i, ids: _tokenizer.Encode(sentences[i])))
                .OrderBy(x => x.ids.Count)
                .ToList();

            lock (_gate)
            {
                for (var start = 0; start < order.Count; start += MaxBatch)
                {
                    var batch = order.Skip(start).Take(MaxBatch).ToList();
                    var outputs = Generate(batch.Select(b => b.ids).ToList());
                    for (var i = 0; i < batch.Count; i++) results[batch[i].index] = _tokenizer.Decode(outputs[i]);
                }
            }
            return results;
        }

        private List<List<long>> Generate(List<List<long>> inputs)
        {
            var batch = inputs.Count;
            var srcLen = inputs.Max(x => x.Count);
            var ids = new long[batch * srcLen];
            var mask = new long[batch * srcLen];
            for (var b = 0; b < batch; b++)
            {
                for (var t = 0; t < srcLen; t++)
                {
                    var has = t < inputs[b].Count;
                    ids[b * srcLen + t] = has ? inputs[b][t] : _tokenizer.PadId;
                    mask[b * srcLen + t] = has ? 1 : 0;
                }
            }

            var outputs = Enumerable.Range(0, batch).Select(_ => new List<long>()).ToList();
            var done = new bool[batch];
            var maxSteps = Math.Min(400, srcLen * 2 + 16);
            var pad = _tokenizer.PadId;
            var eos = _tokenizer.EosId;

            using (var idsValue = OrtValue.CreateTensorValueFromMemory(ids, new long[] { batch, srcLen }))
            using (var maskValue = OrtValue.CreateTensorValueFromMemory(mask, new long[] { batch, srcLen }))
            using (var encoderOut = _encoder.Run(_runOptions, new[] { "input_ids", "attention_mask" }, new[] { idsValue, maskValue }, new[] { "last_hidden_state" }))
            {
                var hidden = encoderOut[0];
                var emptyPast = new List<OrtValue>();
                IDisposableReadOnlyCollection<OrtValue> firstStep = null;
                IDisposableReadOnlyCollection<OrtValue> previous = null;
                var current = Enumerable.Repeat((long)pad, batch).ToArray();

                try
                {
                    for (var step = 0; step < maxSteps; step++)
                    {
                        var names = new List<string> { "encoder_attention_mask", "input_ids", "encoder_hidden_states" };
                        var values = new List<OrtValue> { maskValue, null, hidden };
                        using (var inputIds = OrtValue.CreateTensorValueFromMemory(current, new long[] { batch, 1 }))
                        using (var useCache = OrtValue.CreateTensorValueFromMemory(new[] { step > 0 }, new long[] { 1 }))
                        {
                            values[1] = inputIds;
                            for (var l = 0; l < _layers; l++)
                            {
                                foreach (var part in new[] { "decoder", "encoder" })
                                {
                                    foreach (var kv in new[] { "key", "value" })
                                    {
                                        names.Add($"past_key_values.{l}.{part}.{kv}");
                                        if (step == 0)
                                        {
                                            var empty = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance, TensorElementType.Float, new long[] { batch, _heads, 0, _headDim });
                                            emptyPast.Add(empty);
                                            values.Add(empty);
                                        }
                                        else
                                        {
                                            var source = part == "decoder" ? previous : firstStep;
                                            values.Add(source[Array.IndexOf(_decoderOutputNames, $"present.{l}.{part}.{kv}")]);
                                        }
                                    }
                                }
                            }
                            names.Add("use_cache_branch");
                            values.Add(useCache);

                            var result = _decoder.Run(_runOptions, names, values, _decoderOutputNames);
                            if (step == 0) firstStep = result;
                            else if (previous != firstStep) previous?.Dispose();
                            previous = result;
                        }

                        var logits = previous[0].GetTensorDataAsSpan<float>();
                        var vocab = logits.Length / batch;
                        var next = new long[batch];
                        for (var b = 0; b < batch; b++)
                        {
                            if (done[b]) { next[b] = pad; continue; }
                            var row = logits.Slice(b * vocab, vocab);
                            var bestId = 0;
                            var bestScore = float.NegativeInfinity;
                            for (var v = 0; v < row.Length; v++)
                            {
                                if (v == pad) continue;
                                if (row[v] > bestScore) { bestScore = row[v]; bestId = v; }
                            }
                            next[b] = bestId;
                            if (bestId == eos || TrimRepetition(outputs[b], bestId)) done[b] = true;
                            else outputs[b].Add(bestId);
                        }
                        if (done.All(d => d)) break;
                        current = next;
                    }
                }
                finally
                {
                    if (previous != firstStep) previous?.Dispose();
                    firstStep?.Dispose();
                    foreach (var v in emptyPast) v.Dispose();
                }
            }
            return outputs;
        }

        /// <summary>
        /// Greedy decoding of small models sometimes loops ("的的的的…"). When the sequence would end in the
        /// same 1–4 token n-gram repeated three times, drop the extra copies and finish the sequence.
        /// </summary>
        internal static bool TrimRepetition(List<long> tokens, long next)
        {
            tokens.Add(next);
            for (var n = 1; n <= 4; n++)
            {
                if (tokens.Count < n * 3) continue;
                var repeated = true;
                for (var i = 0; i < n && repeated; i++)
                {
                    var a = tokens[tokens.Count - 1 - i];
                    if (tokens[tokens.Count - 1 - i - n] != a || tokens[tokens.Count - 1 - i - 2 * n] != a) repeated = false;
                }
                if (repeated)
                {
                    tokens.RemoveRange(tokens.Count - 2 * n, 2 * n);
                    return true;
                }
            }
            tokens.RemoveAt(tokens.Count - 1);
            return false;
        }

        public void Dispose()
        {
            _encoder.Dispose();
            _decoder.Dispose();
            _runOptions.Dispose();
        }
    }
}
