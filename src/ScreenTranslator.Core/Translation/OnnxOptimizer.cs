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
    ///
    /// Some exports (FuguMT) also keep the float vocabulary matrix for the first decoding step as
    /// MatMul(x, Transpose(W_float)); that step is pointed at the same 8-bit weight and the float copy is dropped.
    /// </summary>
    public static class OnnxOptimizer
    {
        private const string MarkerFile = "decoder.optimized";
        /// <summary>Bumped when a new rewrite is added so already patched models are patched again.</summary>
        private const string Version = "v2";

        // ONNX protobuf field numbers.
        private const int ModelGraph = 7;
        private const int GraphNode = 1, GraphInitializer = 5, GraphOutput = 12;
        private const int ValueInfoName = 1;
        private const int NodeInput = 1, NodeOutput = 2, NodeName = 3, NodeOpType = 4, NodeAttribute = 5;
        private const int AttrName = 1, AttrInt = 3, AttrGraph = 6, AttrType = 20;
        private const int TensorDims = 1, TensorDataType = 2, TensorName = 8, TensorRawData = 9;
        private const int AttrTypeInt = 2, OnnxFloat = 1, OnnxUint8 = 2, OnnxInt8 = 3;

        public static bool IsOptimized(string modelDir)
        {
            var marker = Path.Combine(modelDir, MarkerFile);
            return File.Exists(marker) && File.ReadAllText(marker).Trim() == Version;
        }

        /// <summary>True once decoder.onnx was patched by any version, i.e. it no longer matches the download.</summary>
        public static bool WasPatched(string modelDir) => File.Exists(Path.Combine(modelDir, MarkerFile));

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
            File.WriteAllText(Path.Combine(modelDir, MarkerFile), Version);
        }

        public static byte[] Optimize(byte[] model, out int rewrites)
        {
            var root = ProtoMessage.Parse(new ArraySegment<byte>(model));
            var mainGraph = root.First(ModelGraph).AsMessage();
            var transposed = new Dictionary<string, string>();
            var replacedFloats = new HashSet<string>();
            rewrites = 0;
            RewriteGraph(mainGraph, mainGraph, transposed, ref rewrites);
            RewriteFloatProjections(mainGraph, mainGraph, transposed, replacedFloats, ref rewrites);
            if (rewrites == 0) return model;
            RemoveUnusedInitializers(mainGraph, replacedFloats);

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

                var weightT = GetTransposed(mainGraph, tr.GetStrings(NodeInput)[0], transposed);
                if (weightT == null) continue;

                var index = graph.Fields.IndexOf(matmul);
                graph.Fields.RemoveAt(index);
                graph.Fields.InsertRange(index, IntegerMatMul(mm, mmInputs[0], weightT, dqInputs[1], dqInputs[2]));
                graph.Fields.Remove(dqField);
                graph.Fields.Remove(trField);
                rewrites++;
            }
        }

        /// <summary>MatMul(x, Transpose(W_float)) → integer MatMul on W's existing 8-bit copy (W_quantized).</summary>
        private static void RewriteFloatProjections(ProtoMessage graph, ProtoMessage mainGraph, Dictionary<string, string> transposed, HashSet<string> replacedFloats, ref int rewrites)
        {
            var nodes = graph.All(GraphNode).ToList();
            foreach (var node in nodes)
            {
                foreach (var attr in node.AsMessage().All(NodeAttribute))
                {
                    var sub = attr.AsMessage().First(AttrGraph);
                    if (sub != null) RewriteFloatProjections(sub.AsMessage(), mainGraph, transposed, replacedFloats, ref rewrites);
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
                if (mmInputs.Count != 2 || !producers.TryGetValue(mmInputs[1], out var trField)) continue;
                var tr = trField.AsMessage();
                if (tr.GetString(NodeOpType) != "Transpose" || consumers[mmInputs[1]] != 1) continue;

                var weight = tr.GetStrings(NodeInput)[0];
                var weightInit = FindInitializer(mainGraph, weight);
                if (weightInit == null || (int)(weightInit.First(TensorDataType)?.Varint ?? 0) != OnnxFloat) continue;
                string quantized = weight + "_quantized", scale = weight + "_scale", zeroPoint = weight + "_zero_point";
                if (FindInitializer(mainGraph, scale) == null || FindInitializer(mainGraph, zeroPoint) == null) continue;
                var weightT = GetTransposed(mainGraph, quantized, transposed);
                if (weightT == null) continue;

                var index = graph.Fields.IndexOf(matmul);
                graph.Fields.RemoveAt(index);
                graph.Fields.InsertRange(index, IntegerMatMul(mm, mmInputs[0], weightT, scale, zeroPoint));
                graph.Fields.Remove(trField);
                replacedFloats.Add(weight);
                rewrites++;
            }
        }

        private static ProtoField[] IntegerMatMul(ProtoMessage matmul, string x, string weightT, string weightScale, string weightZeroPoint)
        {
            var output = matmul.GetStrings(NodeOutput)[0];
            var p = (matmul.GetString(NodeName) ?? "lm_head") + "_st_int";
            return new[]
            {
                Node("DynamicQuantizeLinear", p + "_dql", new[] { x }, new[] { p + "_xq", p + "_xs", p + "_xzp" }),
                Node("MatMulInteger", p + "_mmi", new[] { p + "_xq", weightT, p + "_xzp", weightZeroPoint }, new[] { p + "_acc" }),
                Node("Cast", p + "_cast", new[] { p + "_acc" }, new[] { p + "_accf" }, IntAttr("to", OnnxFloat)),
                Node("Mul", p + "_scale", new[] { p + "_xs", weightScale }, new[] { p + "_s" }),
                Node("Mul", p + "_mul", new[] { p + "_accf", p + "_s" }, new[] { output }),
            };
        }

        private static void RemoveUnusedInitializers(ProtoMessage mainGraph, HashSet<string> candidates)
        {
            if (candidates.Count == 0) return;
            var used = new HashSet<string>();
            CollectInputs(mainGraph, used);
            foreach (var output in mainGraph.All(GraphOutput)) used.Add(output.AsMessage().GetString(ValueInfoName));
            mainGraph.Fields.RemoveAll(f => f.Number == GraphInitializer && candidates.Contains(f.AsMessage().GetString(TensorName)) && !used.Contains(f.AsMessage().GetString(TensorName)));
        }

        private static void CollectInputs(ProtoMessage graph, HashSet<string> used)
        {
            foreach (var node in graph.All(GraphNode))
            {
                var msg = node.AsMessage();
                foreach (var input in msg.GetStrings(NodeInput)) used.Add(input);
                foreach (var attr in msg.All(NodeAttribute))
                {
                    var sub = attr.AsMessage().First(AttrGraph);
                    if (sub != null) CollectInputs(sub.AsMessage(), used);
                }
            }
        }

        private static ProtoMessage FindInitializer(ProtoMessage mainGraph, string name) =>
            mainGraph.All(GraphInitializer).Select(f => f.AsMessage()).FirstOrDefault(t => t.GetString(TensorName) == name);

        /// <summary>Name of the transposed copy of an 8-bit initializer, creating it on first use.</summary>
        private static string GetTransposed(ProtoMessage mainGraph, string name, Dictionary<string, string> transposed)
        {
            if (transposed.TryGetValue(name, out var existing)) return existing;
            var newName = name + "_t_st";
            if (FindInitializer(mainGraph, newName) == null && AddTransposedInitializer(mainGraph, name, newName) == null) return null;
            transposed[name] = newName;
            return newName;
        }

        private static string AddTransposedInitializer(ProtoMessage mainGraph, string name, string newName)
        {
            var init = FindInitializer(mainGraph, name);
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
