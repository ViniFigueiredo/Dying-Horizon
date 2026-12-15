using System;
using System.Buffers.Binary;
using System.Text;

namespace DyingHorizon.Shared.Protocol
{
    public sealed class PacketWriter
    {
        private byte[] _buffer;
        private int _position;

        public PacketWriter(int initialCapacity = 512)
        {
            if (initialCapacity < 16) initialCapacity = 16;
            _buffer = new byte[initialCapacity];
            _position = 0;
        }

        public int Length => _position;

        public void Reset()
        {
            _position = 0;
        }

        public ReadOnlySpan<byte> AsSpan() => new ReadOnlySpan<byte>(_buffer, 0, _position);

        public ReadOnlyMemory<byte> AsMemory() => new ReadOnlyMemory<byte>(_buffer, 0, _position);

        public byte[] ToArray()
        {
            byte[] copy = new byte[_position];
            Buffer.BlockCopy(_buffer, 0, copy, 0, _position);
            return copy;
        }

        public void WriteByte(byte value)
        {
            EnsureCapacity(1);
            _buffer[_position++] = value;
        }

        public void WriteSByte(sbyte value)
        {
            EnsureCapacity(1);
            _buffer[_position++] = unchecked((byte)value);
        }

        public void WriteUInt16(ushort value)
        {
            EnsureCapacity(2);
            BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_position, 2), value);
            _position += 2;
        }

        public void WriteInt16(short value)
        {
            EnsureCapacity(2);
            BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_position, 2), value);
            _position += 2;
        }

        public void WriteUInt32(uint value)
        {
            EnsureCapacity(4);
            BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_position, 4), value);
            _position += 4;
        }

        public void WriteInt32(int value)
        {
            EnsureCapacity(4);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_position, 4), value);
            _position += 4;
        }

        public void WriteInt64(long value)
        {
            EnsureCapacity(8);
            BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_position, 8), value);
            _position += 8;
        }

        public void WriteSingle(float value)
        {
            EnsureCapacity(4);
            int bits = BitConverter.SingleToInt32Bits(value);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_position, 4), bits);
            _position += 4;
        }

        public void WriteBytes(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0)
            {
                return;
            }

            EnsureCapacity(data.Length);
            data.CopyTo(_buffer.AsSpan(_position, data.Length));
            _position += data.Length;
        }

        public void WriteUtf8BytePrefixed(string text, int maxBytes)
        {
            if (maxBytes > 255) maxBytes = 255;
            if (string.IsNullOrEmpty(text) || maxBytes <= 0)
            {
                WriteByte(0);
                return;
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            int len = utf8.Length <= maxBytes ? utf8.Length : TrimUtf8ToMaxBytes(utf8, maxBytes);
            WriteByte((byte)len);
            WriteBytes(utf8.AsSpan(0, len));
        }

        public void WriteUtf8UInt16Prefixed(string text, int maxBytes)
        {
            if (maxBytes > ushort.MaxValue) maxBytes = ushort.MaxValue;
            if (string.IsNullOrEmpty(text) || maxBytes <= 0)
            {
                WriteUInt16(0);
                return;
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            int len = utf8.Length <= maxBytes ? utf8.Length : TrimUtf8ToMaxBytes(utf8, maxBytes);
            WriteUInt16((ushort)len);
            WriteBytes(utf8.AsSpan(0, len));
        }

        private static int TrimUtf8ToMaxBytes(byte[] utf8, int maxBytes)
        {
            int len = maxBytes;
            // Avoid splitting a multi-byte UTF-8 sequence in half.
            while (len > 0 && (utf8[len] & 0xC0) == 0x80)
            {
                len--;
            }

            return len;
        }

        private void EnsureCapacity(int additional)
        {
            int required = _position + additional;
            if (required <= _buffer.Length)
            {
                return;
            }

            int newSize = _buffer.Length * 2;
            while (newSize < required)
            {
                newSize *= 2;
            }

            Array.Resize(ref _buffer, newSize);
        }
    }
}
