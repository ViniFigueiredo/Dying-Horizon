using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace DyingHorizon.Shared.Protocol
{
    // Little-endian binary reader. TryRead* methods return false on truncated input instead of throwing.
    public struct PacketReader
    {
        private readonly ReadOnlyMemory<byte> _memory;
        private int _position;

        public PacketReader(ReadOnlyMemory<byte> data)
        {
            _memory = data;
            _position = 0;
        }

        public PacketReader(byte[] data)
            : this(data != null ? new ReadOnlyMemory<byte>(data) : ReadOnlyMemory<byte>.Empty)
        {
        }

        public PacketReader(byte[] data, int offset, int count)
            : this(data != null ? new ReadOnlyMemory<byte>(data, offset, count) : ReadOnlyMemory<byte>.Empty)
        {
        }

        public int Position => _position;
        public int Length => _memory.Length;
        public int Remaining => _memory.Length - _position;

        public bool TryReadByte(out byte value)
        {
            if (Remaining < 1)
            {
                value = 0;
                return false;
            }

            value = _memory.Span[_position++];
            return true;
        }

        public bool TryReadSByte(out sbyte value)
        {
            if (!TryReadByte(out byte b))
            {
                value = 0;
                return false;
            }

            value = unchecked((sbyte)b);
            return true;
        }

        public bool TryReadUInt16(out ushort value)
        {
            if (Remaining < 2)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadUInt16LittleEndian(_memory.Span.Slice(_position, 2));
            _position += 2;
            return true;
        }

        public bool TryReadInt16(out short value)
        {
            if (Remaining < 2)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadInt16LittleEndian(_memory.Span.Slice(_position, 2));
            _position += 2;
            return true;
        }

        public bool TryReadUInt32(out uint value)
        {
            if (Remaining < 4)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadUInt32LittleEndian(_memory.Span.Slice(_position, 4));
            _position += 4;
            return true;
        }

        public bool TryReadInt32(out int value)
        {
            if (Remaining < 4)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadInt32LittleEndian(_memory.Span.Slice(_position, 4));
            _position += 4;
            return true;
        }

        public bool TryReadInt64(out long value)
        {
            if (Remaining < 8)
            {
                value = 0;
                return false;
            }

            value = BinaryPrimitives.ReadInt64LittleEndian(_memory.Span.Slice(_position, 8));
            _position += 8;
            return true;
        }

        public bool TryReadSingle(out float value)
        {
            if (Remaining < 4)
            {
                value = 0f;
                return false;
            }

            int bits = BinaryPrimitives.ReadInt32LittleEndian(_memory.Span.Slice(_position, 4));
            _position += 4;
            value = BitConverter.Int32BitsToSingle(bits);
            return true;
        }

        public bool TryReadFiniteSingle(out float value)
        {
            if (!TryReadSingle(out value))
            {
                return false;
            }

            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                value = 0f;
                return false;
            }

            return true;
        }

        public bool TryReadUtf8BytePrefixed(int maxBytes, out string value)
        {
            value = string.Empty;
            if (!TryReadByte(out byte len))
            {
                return false;
            }

            if (len > maxBytes || Remaining < len)
            {
                return false;
            }

            if (len == 0)
            {
                return true;
            }

            value = Encoding.UTF8.GetString(_memory.Span.Slice(_position, len));
            _position += len;
            return true;
        }

        public bool TryReadUtf8UInt16Prefixed(int maxBytes, out string value)
        {
            value = string.Empty;
            if (!TryReadUInt16(out ushort len))
            {
                return false;
            }

            if (len > maxBytes || Remaining < len)
            {
                return false;
            }

            if (len == 0)
            {
                return true;
            }

            value = Encoding.UTF8.GetString(_memory.Span.Slice(_position, len));
            _position += len;
            return true;
        }

        public byte ReadByte()
        {
            if (!TryReadByte(out byte v)) throw new EndOfStreamException("Unexpected end of packet reading byte.");
            return v;
        }

        public ushort ReadUInt16()
        {
            if (!TryReadUInt16(out ushort v)) throw new EndOfStreamException("Unexpected end of packet reading uint16.");
            return v;
        }

        public uint ReadUInt32()
        {
            if (!TryReadUInt32(out uint v)) throw new EndOfStreamException("Unexpected end of packet reading uint32.");
            return v;
        }

        public int ReadInt32()
        {
            if (!TryReadInt32(out int v)) throw new EndOfStreamException("Unexpected end of packet reading int32.");
            return v;
        }

        public long ReadInt64()
        {
            if (!TryReadInt64(out long v)) throw new EndOfStreamException("Unexpected end of packet reading int64.");
            return v;
        }

        public float ReadSingle()
        {
            if (!TryReadSingle(out float v)) throw new EndOfStreamException("Unexpected end of packet reading float.");
            return v;
        }
    }
}
