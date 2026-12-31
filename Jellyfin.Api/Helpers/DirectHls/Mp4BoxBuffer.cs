using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Jellyfin.Api.Helpers.DirectHls;

/// <summary>
/// A growing byte buffer that writes big-endian MP4 boxes and fills in their sizes when they close.
/// </summary>
internal sealed class Mp4BoxBuffer
{
    private readonly Stack<int> _open = new();
    private byte[] _data;
    private int _length;

    /// <summary>
    /// Initializes a new instance of the <see cref="Mp4BoxBuffer"/> class.
    /// </summary>
    /// <param name="capacity">The size to start at.</param>
    public Mp4BoxBuffer(int capacity)
    {
        _data = new byte[Math.Max(64, capacity)];
    }

    /// <summary>Gets how many bytes have been written.</summary>
    public int Length => _length;

    /// <summary>Opens a box.</summary>
    /// <param name="type">Its four-character type.</param>
    public void Begin(string type)
    {
        _open.Push(_length);
        WriteUInt32(0);
        WriteType(type);
    }

    /// <summary>Opens a full box: a box with a version and flags.</summary>
    /// <param name="type">Its four-character type.</param>
    /// <param name="version">Its version.</param>
    /// <param name="flags">Its flags, 24 bits.</param>
    public void BeginFull(string type, byte version, uint flags)
    {
        Begin(type);
        WriteUInt32(((uint)version << 24) | (flags & 0xFFFFFF));
    }

    /// <summary>Closes the box opened last, writing its size.</summary>
    public void End()
    {
        var start = _open.Pop();
        BinaryPrimitives.WriteUInt32BigEndian(_data.AsSpan(start), (uint)(_length - start));
    }

    /// <summary>Writes a four-character type.</summary>
    /// <param name="type">The type.</param>
    public void WriteType(string type)
    {
        if (type.Length != 4)
        {
            throw new ArgumentException("a box type is four characters", nameof(type));
        }

        Encoding.ASCII.GetBytes(type, Take(4));
    }

    /// <summary>Writes a 16-bit value.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16BigEndian(Take(2), value);

    /// <summary>Writes a 32-bit value.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32BigEndian(Take(4), value);

    /// <summary>Writes a signed 32-bit value.</summary>
    /// <param name="value">The value.</param>
    public void WriteInt32(int value) => BinaryPrimitives.WriteInt32BigEndian(Take(4), value);

    /// <summary>Writes a 64-bit value.</summary>
    /// <param name="value">The value.</param>
    public void WriteUInt64(ulong value) => BinaryPrimitives.WriteUInt64BigEndian(Take(8), value);

    /// <summary>Writes a signed 64-bit value.</summary>
    /// <param name="value">The value.</param>
    public void WriteInt64(long value) => BinaryPrimitives.WriteInt64BigEndian(Take(8), value);

    /// <summary>Writes bytes as they are.</summary>
    /// <param name="bytes">The bytes.</param>
    public void WriteBytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Take(bytes.Length));

    /// <summary>Writes zero bytes.</summary>
    /// <param name="count">How many.</param>
    public void WriteZeros(int count) => Take(count).Clear();

    /// <summary>Overwrites a signed 32-bit value already written.</summary>
    /// <param name="at">Where it was written.</param>
    /// <param name="value">The value.</param>
    public void PatchInt32(int at, int value) => BinaryPrimitives.WriteInt32BigEndian(_data.AsSpan(at, 4), value);

    /// <summary>Gets what has been written.</summary>
    /// <returns>A copy of the bytes.</returns>
    public byte[] ToArray() => _data.AsSpan(0, _length).ToArray();

    private Span<byte> Take(int count)
    {
        if (_length + count > _data.Length)
        {
            Array.Resize(ref _data, Math.Max(_data.Length * 2, _length + count));
        }

        var span = _data.AsSpan(_length, count);
        _length += count;
        return span;
    }
}
