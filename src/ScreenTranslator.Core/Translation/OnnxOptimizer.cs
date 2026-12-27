using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>
    /// Rewrites the output projection (lm_head) of the downloaded decoder so it runs as an integer MatMul.
    ///
    /// The published quantized exports compute it as MatMul(x, DequantizeLinear(Transpose(W_uint8))), which makes
    /// ONNX Runtime materialize a float copy of the 65k×512 vocabulary matrix (~133 MB) in every If branch, or
    /// re-create it on every decoding step when constant folding is off. As
    /// DynamicQuantizeLinear(x) → MatMulInteger(x_q, Wᵀ_uint8) → Cast → Mul(scale_x · scale_w)
    /// the weight stays 8-bit, the decoder needs roughly half the memory and decoding is several times faster.
    /// </summary>
    public static class OnnxOptimizer
    {
        private const string MarkerFile = "decoder.optimized";

        // ONNX protobuf field numbers.
        private const int ModelGraph = 7;
        private const int GraphNode = 1, GraphInitializer = 5;
        private const int NodeInput = 1, NodeOutput = 2, NodeName = 3, NodeOpType = 4, NodeAttribute = 5;
        private const int AttrName = 1, AttrInt = 3, AttrGraph = 6, AttrType = 20;
        private const int TensorDims = 1, TensorDataType = 2, TensorName = 8, TensorRawData = 9;
        private const int AttrTypeInt = 2, OnnxFloat = 1, OnnxUint8 = 2, OnnxInt8 = 3;

        public static bool IsOptimized(string modelDir) => File.Exists(Path.Combine(modelDir, MarkerFile));

        public static void ResetMarker(string modelDir)
        {
            var marker = Path.Combine(modelDir, MarkerFile);
            if (File.Exists(marker)) File.Delete(marker);
        }

        /// <summary>Patches decoder.onnx in place once; later calls return immediately.</summary>
        public static void EnsureOptimized(string modelDir)
        {
            if (IsOptimized(modelDir)) return;
            var path = Path.Combine(modelDir, "decoder.onnx");
            var bytes = File.ReadAllBytes(path);
            var patched = Optimize(bytes, out var rewrites);
            if (rewrites > 0)
            {
                var temp = path + ".tmp";
                File.WriteAllBytes(temp, patched);
                File.Delete(path);
                File.Move(temp, path);
            }
            File.WriteAllText(Path.Combine(modelDir, MarkerFile), rewrites.ToString());
        }

        public static byte[] Optimize(byte[] model, out int rewrites)
        {
            var root = ProtoMessage.Parse(new ArraySegment<byte>(model));
            var mainGraph = root.First(ModelGraph).AsMessage();
            var transposed = new Dictionary<string, string>();
            rewrites = 0;
            RewriteGraph(mainGraph, mainGraph, transposed, ref rewrites);
            if (rewrites == 0) return model;

            using (var ms = new MemoryStream((int)Math.Min(int.MaxValue, root.Size())))
            {
                root.WriteTo(ms);
                return ms.ToArray();
            }
        }

        private static void RewriteGraph(ProtoMessage graph, ProtoMessage mainGraph, Dictionary<string, string> transposed, ref int rewrites)
        {
            var nodes = graph.All(GraphNode).ToList();
            foreach (var node in nodes)
            {
                foreach (var attr in node.AsMessage().All(NodeAttribute))
                {
                    var sub = attr.AsMessage().First(AttrGraph);
                    if (sub != null) RewriteGraph(sub.AsMessage(), mainGraph, transposed, ref rewrites);
                }
            }

            var producers = new Dictionary<string, ProtoField>();
            var consumers = new Dictionary<string, int>();
            foreach (var node in nodes)
            {
                var msg = node.AsMessage();
                foreach (var output in msg.GetStrings(NodeOutput)) producers[output] = node;
                foreach (var input in msg.GetStrings(NodeInput)) consumers[input] = consumers.TryGetValue(input, out var c) ? c + 1 : 1;
            }

            foreach (var matmul in nodes)
            {
                var mm = matmul.AsMessage();
                if (mm.GetString(NodeOpType) != "MatMul") continue;
                var mmInputs = mm.GetStrings(NodeInput);
                if (mmInputs.Count != 2 || !producers.TryGetValue(mmInputs[1], out var dqField)) continue;
                var dq = dqField.AsMessage();
                if (dq.GetString(NodeOpType) != "DequantizeLinear") continue;
                var dqInputs = dq.GetStrings(NodeInput);
                if (dqInputs.Count != 3 || !producers.TryGetValue(dqInputs[0], out var trField)) continue;
                var tr = trField.AsMessage();
                if (tr.GetString(NodeOpType) != "Transpose") continue;
                if (consumers[mmInputs[1]] != 1 || consumers[dqInputs[0]] != 1) continue;

                var weightName = tr.GetStrings(NodeInput)[0];
                if (!transposed.TryGetValue(weightName, out var weightT))
                {
                    weightT = AddTransposedInitializer(mainGraph, weightName);
                    if (weightT == null) continue;
                    transposed[weightName] = weightT;
                }

                var x = mmInputs[0];
                var output = mm.GetStrings(NodeOutput)[0];
                var p = (mm.GetString(NodeName) ?? "lm_head") + "_st_int";
                var replacement = new[]
                {
                    Node("DynamicQuantizeLinear", p + "_dql", new[] { x }, new[] { p + "_xq", p + "_xs", p + "_xzp" }),
                    Node("MatMulInteger", p + "_mmi", new[] { p + "_xq", weightT, p + "_xzp", dqInputs[2] }, new[] { p + "_acc" }),
                    Node("Cast", p + "_cast", new[] { p + "_acc" }, new[] { p + "_accf" }, IntAttr("to", OnnxFloat)),
                    Node("Mul", p + "_scale", new[] { p + "_xs", dqInputs[1] }, new[] { p + "_s" }),
                    Node("Mul", p + "_mul", new[] { p + "_accf", p + "_s" }, new[] { output }),
                };

                var index = graph.Fields.IndexOf(matmul);
                graph.Fields.RemoveAt(index);
                graph.Fields.InsertRange(index, replacement);
                graph.Fields.Remove(dqField);
                graph.Fields.Remove(trField);
                rewrites++;
            }
        }

        private static string AddTransposedInitializer(ProtoMessage mainGraph, string name)
        {
            var init = mainGraph.All(GraphInitializer).Select(f => f.AsMessage()).FirstOrDefault(t => t.GetString(TensorName) == name);
            if (init == null) return null;
            var dataType = (int)(init.First(TensorDataType)?.Varint ?? 0);
            var raw = init.First(TensorRawData);
            var dims = ReadDims(init);
            if ((dataType != OnnxUint8 && dataType != OnnxInt8) || raw == null || dims.Count != 2) return null;

            var rows = (int)dims[0];
            var cols = (int)dims[1];
            var src = raw.Bytes;
            if (src.Count != rows * cols) return null;
            var dst = new byte[src.Count];
            for (var r = 0; r < rows; r++)
            {
                var rowOffset = src.Offset + r * cols;
                for (var c = 0; c < cols; c++) dst[c * rows + r] = src.Array[rowOffset + c];
            }

            var newName = name + "_t_st";
            var tensor = new ProtoMessage();
            tensor.Fields.Add(ProtoField.Int(TensorDims, cols));
            tensor.Fields.Add(ProtoField.Int(TensorDims, rows));
            tensor.Fields.Add(ProtoField.Int(TensorDataType, dataType));
            tensor.Fields.Add(ProtoField.String(TensorName, newName));
            tensor.Fields.Add(ProtoField.Raw(TensorRawData, dst));
            mainGraph.Fields.Add(ProtoField.Sub(GraphInitializer, tensor));
            return newName;
        }

        private static List<long> ReadDims(ProtoMessage tensor)
        {
            var dims = new List<long>();
            foreach (var f in tensor.All(TensorDims))
            {
                if (f.Wire == 0)
                {
                    dims.Add((long)f.Varint);
                    continue;
                }
                // Packed repeated int64.
                var buf = f.Bytes.Array;
                var pos = f.Bytes.Offset;
                var end = pos + f.Bytes.Count;
                while (pos < end)
                {
                    ulong v = 0;
                    var shift = 0;
                    byte b;
                    do
                    {
                        b = buf[pos++];
                        v |= (ulong)(b & 0x7F) << shift;
                        shift += 7;
                    } while ((b & 0x80) != 0);
                    dims.Add((long)v);
                }
            }
            return dims;
        }

        private static ProtoField Node(string op, string name, string[] inputs, string[] outputs, ProtoMessage attribute = null)
        {
            var node = new ProtoMessage();
            foreach (var i in inputs) node.Fields.Add(ProtoField.String(NodeInput, i));
            foreach (var o in outputs) node.Fields.Add(ProtoField.String(NodeOutput, o));
            node.Fields.Add(ProtoField.String(NodeName, name));
            node.Fields.Add(ProtoField.String(NodeOpType, op));
            if (attribute != null) node.Fields.Add(ProtoField.Sub(NodeAttribute, attribute));
            return ProtoField.Sub(GraphNode, node);
        }

        private static ProtoMessage IntAttr(string name, long value)
        {
            var attr = new ProtoMessage();
            attr.Fields.Add(ProtoField.String(AttrName, name));
            attr.Fields.Add(ProtoField.Int(AttrInt, value));
            attr.Fields.Add(ProtoField.Int(AttrType, AttrTypeInt));
            return attr;
        }
    }
}
