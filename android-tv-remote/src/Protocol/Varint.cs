using System;
using System.IO;

namespace AndroidTvRemote.Protocol
{
    // Standard protobuf-style base-128 varint, used both for the field tags
    // inside a message and for the length prefix that frames each message on
    // the wire (see ProtobufProtocol.data_received in the Python reference).
    public static class Varint
    {
        public static void Write(Stream stream, ulong value)
        {
            while (value > 0x7Fu)
            {
                stream.WriteByte((byte)((value & 0x7F) | 0x80));
                value >>= 7;
            }
            stream.WriteByte((byte)value);
        }

        public static void Write(Stream stream, int value) => Write(stream, (ulong)(uint)value);

        // Returns the value and advances offset past the varint.
        // Throws IndexOutOfRangeException if the buffer doesn't yet contain a
        // complete varint (caller should wait for more bytes, same as the
        // Python implementation's IndexError handling).
        public static ulong Read(byte[] buffer, ref int offset)
        {
            ulong result = 0;
            int shift = 0;
            while (true)
            {
                if (offset >= buffer.Length)
                    throw new IndexOutOfRangeException("Incomplete varint");
                byte b = buffer[offset++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return result;
                shift += 7;
                if (shift > 63)
                    throw new InvalidDataException("Varint too long");
            }
        }
    }
}
