using System;
using System.IO;
using System.Text;

namespace AndroidTvRemote.Protocol
{
    // Minimal hand-rolled protobuf encoder. We only ever need wire type 0
    // (varint: bool/enum/int32/uint32) and wire type 2 (length-delimited:
    // string/bytes/embedded message), so a full protobuf library is not
    // worth bundling into a driver package for the handful of message
    // shapes defined in polo.proto / remotemessage.proto.
    public sealed class ProtoWriter
    {
        private readonly MemoryStream _stream = new MemoryStream();

        private void WriteTag(int fieldNumber, int wireType) =>
            Varint.Write(_stream, (uint)((fieldNumber << 3) | wireType));

        public ProtoWriter WriteVarint(int fieldNumber, ulong value)
        {
            WriteTag(fieldNumber, 0);
            Varint.Write(_stream, value);
            return this;
        }

        public ProtoWriter WriteBool(int fieldNumber, bool value) => WriteVarint(fieldNumber, value ? 1u : 0u);

        public ProtoWriter WriteInt32(int fieldNumber, int value) => WriteVarint(fieldNumber, (ulong)(uint)value);

        public ProtoWriter WriteEnum(int fieldNumber, int value) => WriteInt32(fieldNumber, value);

        public ProtoWriter WriteBytes(int fieldNumber, byte[] value)
        {
            WriteTag(fieldNumber, 2);
            Varint.Write(_stream, (ulong)value.Length);
            _stream.Write(value, 0, value.Length);
            return this;
        }

        public ProtoWriter WriteString(int fieldNumber, string value) =>
            WriteBytes(fieldNumber, Encoding.UTF8.GetBytes(value ?? string.Empty));

        // Embeds an already-serialized submessage (build it with a nested ProtoWriter first).
        public ProtoWriter WriteMessage(int fieldNumber, byte[] serializedSubmessage) =>
            WriteBytes(fieldNumber, serializedSubmessage);

        public ProtoWriter WriteMessage(int fieldNumber, ProtoWriter submessage) =>
            WriteMessage(fieldNumber, submessage.ToArray());

        public byte[] ToArray() => _stream.ToArray();

        public int Length => (int)_stream.Length;
    }
}
