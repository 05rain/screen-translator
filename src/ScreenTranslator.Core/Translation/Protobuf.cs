using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ScreenTranslator.Core.Translation
{
    /// <summary>
    /// Lossless protobuf message tree: unknown fields are kept as raw bytes, and only the sub-messages that are
    /// explicitly parsed are re-encoded. Enough to edit ONNX graphs without an ONNX/protobuf dependency.
    /// </summary>
    internal sealed class ProtoField
    {
        public int Number;
        public int Wire;
        public ulong Varint;
        public ArraySegment<byte> Bytes;
        public ProtoMessage Message;

        public string AsString => Encoding.UTF8.GetString(Bytes.Array, Bytes.Offset, Bytes.Count);

        public ProtoMessage AsMessage()
        {
            if (Message == null) Message = ProtoMessage.Parse(Bytes);
            return Message;
        }

        public static ProtoField String(int number, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            return new ProtoField { Number = number, Wire = 2, Bytes = new ArraySegment<byte>(bytes) };
        }

        public static ProtoField Int(int number, long value) => new ProtoField { Number = number, Wire = 0, Varint = (ulong)value };

        public static ProtoField Raw(int number, byte[] value) => new ProtoField { Number = number, Wire = 2, Bytes = new ArraySegment<byte>(value) };

        public static ProtoField Sub(int number, ProtoMessage message) => new ProtoField { Number = number, Wire = 2, Message = message };
    }

    internal sealed class ProtoMessage
    {
        public List<ProtoField> Fields { get; } = new List<ProtoField>();

        public IEnumerable<ProtoField> All(int number) => Fields.Where(f => f.Number == number);

        public ProtoField First(int number) => Fields.FirstOrDefault(f => f.Number == number);

        public string GetString(int number) => First(number)?.AsString;

        public List<string> GetStrings(int number) => All(number).Select(f => f.AsString).ToList();

        public static ProtoMessage Parse(ArraySegment<byte> data)
        {
            var msg = new ProtoMessage();
            var buf = data.Array;
            var pos = data.Offset;
            var end = data.Offset + data.Count;
            while (pos < end)
            {
                var tag = ReadVarint(buf, ref pos);
                var field = new ProtoField { Number = (int)(tag >> 3), Wire = (int)(tag & 7) };
                switch (field.Wire)
                {
                    case 0:
                        field.Varint = ReadVarint(buf, ref pos);
                        break;
                    case 1:
                        field.Bytes = new ArraySegment<byte>(buf, pos, 8);
                        pos += 8;
                        break;
                    case 2:
                        var len = (int)ReadVarint(buf, ref pos);
                        field.Bytes = new ArraySegment<byte>(buf, pos, len);
                        pos += len;
                        break;
                    case 5:
                        field.Bytes = new ArraySegment<byte>(buf, pos, 4);
                        pos += 4;
                        break;
                    default:
                        throw new InvalidDataException("Unsupported protobuf wire type " + field.Wire);
                }
                msg.Fields.Add(field);
            }
            return msg;
        }

        public long Size()
        {
            long size = 0;
            foreach (var f in Fields)
            {
                size += VarintSize((ulong)((f.Number << 3) | f.Wire));
                switch (f.Wire)
                {
                    case 0: size += VarintSize(f.Varint); break;
                    case 2:
                        var len = f.Message != null ? f.Message.Size() : f.Bytes.Count;
                        size += VarintSize((ulong)len) + len;
                        break;
                    default: size += f.Bytes.Count; break;
                }
            }
            return size;
        }

        public void WriteTo(Stream stream)
        {
            foreach (var f in Fields)
            {
                WriteVarint(stream, (ulong)((f.Number << 3) | f.Wire));
                switch (f.Wire)
                {
                    case 0: WriteVarint(stream, f.Varint); break;
                    case 2:
                        if (f.Message != null)
                        {
                            WriteVarint(stream, (ulong)f.Message.Size());
                            f.Message.WriteTo(stream);
                        }
                        else
                        {
                            WriteVarint(stream, (ulong)f.Bytes.Count);
                            stream.Write(f.Bytes.Array, f.Bytes.Offset, f.Bytes.Count);
                        }
                        break;
                    default:
                        stream.Write(f.Bytes.Array, f.Bytes.Offset, f.Bytes.Count);
                        break;
                }
            }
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

        private static int VarintSize(ulong v)
        {
            var size = 1;
            while (v >= 0x80) { v >>= 7; size++; }
            return size;
        }

        private static void WriteVarint(Stream s, ulong v)
        {
            while (v >= 0x80)
            {
                s.WriteByte((byte)(v | 0x80));
                v >>= 7;
            }
            s.WriteByte((byte)v);
        }
    }
}
