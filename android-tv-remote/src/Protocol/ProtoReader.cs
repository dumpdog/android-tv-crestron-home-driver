using System;
using System.Collections.Generic;
using System.Text;

namespace AndroidTvRemote.Protocol
{
    // Parses a serialized message into a field-number -> raw-value(s) map.
    // Caller code (RemoteMessage/OuterMessage helpers) knows, from the
    // .proto field numbers, how to interpret each entry (varint vs bytes vs
    // nested message). This mirrors what a generated protobuf class does
    // internally, minus the code generation.
    public sealed class ProtoReader
    {
        // For wire type 0 the value is the raw varint (cast down as needed).
        // For wire type 2 the value is the raw byte[] (string/bytes/submessage).
        private readonly Dictionary<int, List<object>> _fields = new Dictionary<int, List<object>>();

        public static ProtoReader Parse(byte[] data)
        {
            var reader = new ProtoReader();
            int offset = 0;
            while (offset < data.Length)
            {
                ulong tag = Varint.Read(data, ref offset);
                int fieldNumber = (int)(tag >> 3);
                int wireType = (int)(tag & 0x7);
                object value;
                switch (wireType)
                {
                    case 0:
                        value = Varint.Read(data, ref offset);
                        break;
                    case 2:
                        int len = (int)Varint.Read(data, ref offset);
                        if (offset + len > data.Length)
                            throw new InvalidOperationException("Truncated length-delimited field");
                        var bytes = new byte[len];
                        Array.Copy(data, offset, bytes, 0, len);
                        offset += len;
                        value = bytes;
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported wire type {wireType} (field {fieldNumber})");
                }
                if (!reader._fields.TryGetValue(fieldNumber, out var list))
                {
                    list = new List<object>();
                    reader._fields[fieldNumber] = list;
                }
                list.Add(value);
            }
            return reader;
        }

        public bool Has(int fieldNumber) => _fields.ContainsKey(fieldNumber);

        public ulong GetVarint(int fieldNumber, ulong defaultValue = 0) =>
            Has(fieldNumber) ? (ulong)_fields[fieldNumber][0] : defaultValue;

        public int GetInt32(int fieldNumber, int defaultValue = 0) =>
            Has(fieldNumber) ? unchecked((int)(uint)GetVarint(fieldNumber)) : defaultValue;

        public bool GetBool(int fieldNumber, bool defaultValue = false) =>
            Has(fieldNumber) ? GetVarint(fieldNumber) != 0 : defaultValue;

        public byte[] GetBytes(int fieldNumber) =>
            Has(fieldNumber) ? (byte[])_fields[fieldNumber][0] : Array.Empty<byte>();

        public string GetString(int fieldNumber, string defaultValue = "") =>
            Has(fieldNumber) ? Encoding.UTF8.GetString(GetBytes(fieldNumber)) : defaultValue;

        public ProtoReader GetMessage(int fieldNumber) =>
            Has(fieldNumber) ? Parse(GetBytes(fieldNumber)) : Parse(Array.Empty<byte>());
    }
}
