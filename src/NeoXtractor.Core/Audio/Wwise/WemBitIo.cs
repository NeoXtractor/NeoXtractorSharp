namespace NeoXtractor.Core.Audio.Wwise;

/// <summary>Base class for all WEM conversion errors (core/wem/bitio.py WemError).</summary>
public class WemError : Exception
{
    public WemError(string message) : base(message)
    {
    }

    public WemError(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Port of Errors.cs ParseErrorStr.</summary>
public sealed class ParseErrorStr : WemError
{
    public ParseErrorStr(string message) : base("Parse error: " + message)
    {
    }
}

/// <summary>Port of Errors.cs SizeMismatch.</summary>
public sealed class SizeMismatch : WemError
{
    public SizeMismatch(long realSize, long readSize)
        : base($"Parse error: expected {realSize} bits, read {readSize}")
    {
    }
}

/// <summary>Port of Errors.cs InvalidId.</summary>
public sealed class InvalidId : WemError
{
    public int CodebookId { get; }

    public InvalidId(int codebookId)
        : base($"Parse error: invalid codebook id {codebookId}, try --inline-codebooks")
    {
        CodebookId = codebookId;
    }
}

/// <summary>
/// Ogg framing CRC (crc.c from Tremor lowmem): non-reflected polynomial
/// 0x04C11DB7 with zero init and xorout.
/// </summary>
public static class OggCrc
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var reg = i << 24;
            for (var k = 0; k < 8; k++)
            {
                reg = (reg & 0x80000000) != 0
                    ? (reg << 1) ^ 0x04C11DB7
                    : reg << 1;
            }
            table[i] = reg;
        }
        return table;
    }

    public static uint Crc32(ReadOnlySpan<byte> data, int length = -1)
    {
        if (length < 0)
        {
            length = data.Length;
        }
        uint reg = 0;
        for (var i = 0; i < length; i++)
        {
            reg = (reg << 8) ^ Table[((reg >> 24) & 0xFF) ^ data[i]];
        }
        return reg;
    }
}

/// <summary>Minimal seekable byte stream with endian-explicit integer reads (BinIo).</summary>
public sealed class WemByteStream
{
    private readonly byte[] _data;

    public WemByteStream(byte[] data) => _data = data;

    public int Position { get; private set; }
    public int Length => _data.Length;

    public void Seek(int offset) => Position = offset;

    public int ReadByte() => Position >= Length ? -1 : _data[Position++];

    public byte[] ReadExactly(int count)
    {
        var start = Position;
        var end = start + count;
        if (end > Length)
        {
            throw new ParseErrorStr("file truncated");
        }
        Position = end;
        return _data[start..end];
    }

    public byte[] ReadFourcc() => ReadExactly(4);

    public ushort Read16(bool littleEndian) =>
        littleEndian
            ? BitConverter.ToUInt16(ReadExactly(2))
            : BitConverter.ToUInt16(ReadExactly(2).Reverse().ToArray());

    public uint Read32(bool littleEndian) =>
        littleEndian
            ? BitConverter.ToUInt32(ReadExactly(4))
            : BitConverter.ToUInt32(ReadExactly(4).Reverse().ToArray());
}

public static class WemFourCc
{
    public static bool Equals(ReadOnlySpan<byte> buffer, string name) =>
        buffer.Length >= 4
        && buffer[0] == (byte)name[0] && buffer[1] == (byte)name[1]
        && buffer[2] == (byte)name[2] && buffer[3] == (byte)name[3];
}

/// <summary>Port of Bit_stream (ww2ogg BitReader): LSB-first output.</summary>
public sealed class WemBitReader
{
    private readonly WemByteStream _stream;
    private int _bitBuffer;
    private int _bitsLeft;

    public long TotalBitsRead { get; private set; }

    public WemBitReader(WemByteStream stream) => _stream = stream;

    public bool GetBit()
    {
        if (_bitsLeft == 0)
        {
            var c = _stream.ReadByte();
            if (c < 0)
            {
                throw new OutOfBitsException();
            }
            _bitBuffer = c;
            _bitsLeft = 8;
        }
        TotalBitsRead++;
        _bitsLeft--;
        return (_bitBuffer & (0x80 >> _bitsLeft)) != 0;
    }

    public uint Read(int bitSize)
    {
        if (bitSize > 32)
        {
            throw new ArgumentException("too many bits");
        }
        uint total = 0;
        for (var i = 0; i < bitSize; i++)
        {
            if (GetBit())
            {
                total |= 1u << i;
            }
        }
        return total;
    }

    public sealed class OutOfBitsException : Exception
    {
    }
}

/// <summary>
/// Port of Bit_oggstream (ww2ogg BitWriter): LSB-first bits, one packet per
/// Ogg page.
/// </summary>
public sealed class WemBitWriter
{
    private const int HeaderBytes = 27;
    private const int MaxSegments = 255;
    private const int SegmentSize = 255;
    private const int MaxPayload = SegmentSize * MaxSegments;

    private readonly MemoryStream _output;
    private int _bitBuffer;
    private int _bitsStored;
    private readonly MemoryStream _payload = new();
    private bool _first = true;
    private bool _continued;
    private ulong _granule;
    private uint _seqno;
    private readonly byte[] _page = new byte[HeaderBytes + MaxSegments + MaxPayload];

    public WemBitWriter(MemoryStream output) => _output = output;

    public void PutBit(bool bit)
    {
        if (bit)
        {
            _bitBuffer |= 1 << _bitsStored;
        }
        _bitsStored++;
        if (_bitsStored == 8)
        {
            FlushBits();
        }
    }

    public void Write(uint value, int n)
    {
        if (n > 32)
        {
            throw new ParseErrorStr("too many bits");
        }
        if (n > 0 && (value >> (n - 1)) > 1)
        {
            throw new ParseErrorStr("integer too big");
        }

        // Fast path for byte-aligned single bytes (used by packet copying).
        if (n == 8 && _bitsStored == 0)
        {
            if (_payload.Length == MaxPayload)
            {
                throw new ParseErrorStr("ran out of space in an Ogg packet");
            }
            _payload.WriteByte((byte)(value & 0xFF));
            return;
        }

        for (var i = 0; i < n; i++)
        {
            PutBit((value & (1u << i)) != 0);
        }
    }

    /// <summary>Write whole bytes at the current bit position.</summary>
    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        var count = data.Length;
        if (count == 0)
        {
            return;
        }
        if (_payload.Length + count > MaxPayload)
        {
            throw new ParseErrorStr("ran out of space in an Ogg packet");
        }

        if (_bitsStored == 0)
        {
            _payload.Write(data);
            return;
        }

        var bits = _bitsStored;
        var cur = _bitBuffer;
        foreach (var value in data)
        {
            _payload.WriteByte((byte)((cur | (value << bits)) & 0xFF));
            cur = (value >> (8 - bits)) & 0xFF;
        }
        _bitBuffer = cur;
    }

    public void FlushBits()
    {
        if (_bitsStored != 0)
        {
            if (_payload.Length == MaxPayload)
            {
                throw new ParseErrorStr("ran out of space in an Ogg packet");
            }
            _payload.WriteByte((byte)_bitBuffer);
            _bitsStored = 0;
            _bitBuffer = 0;
        }
    }

    public void SetGranule(ulong granule) => _granule = granule;

    public void FlushPage(bool nextContinued = false, bool last = false)
    {
        var payload = _payload;
        if (payload.Length != MaxPayload)
        {
            FlushBits();
        }
        if (payload.Length == 0)
        {
            return;
        }

        var payloadSize = (int)payload.Length;
        var segments = (payloadSize + SegmentSize) / SegmentSize; // round up
        if (segments == MaxSegments + 1)
        {
            segments = MaxSegments; // at max skip the final 0
        }

        var page = _page;
        page[0] = (byte)'O';
        page[1] = (byte)'g';
        page[2] = (byte)'g';
        page[3] = (byte)'S';
        page[4] = 0;
        page[5] = (byte)((_continued ? 1 : 0) | (_first ? 2 : 0) | (last ? 4 : 0));

        var granule = _granule;
        var low = (uint)(granule & 0xFFFFFFFF);
        uint high;
        if (granule == 0xFFFFFFFF)
        {
            high = 0xFFFFFFFF;
        }
        else if (granule > 0xFFFFFFFF)
        {
            high = (uint)(granule >> 32);
        }
        else
        {
            high = 0;
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(6, 4), low);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(10, 4), high);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14, 4), 1); // stream serial
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18, 4), _seqno);
        page[22] = 0;
        page[23] = 0;
        page[24] = 0;
        page[25] = 0;
        page[26] = (byte)segments;

        // lacing values
        var bytesLeft = payloadSize;
        var baseOffset = HeaderBytes;
        for (var i = 0; i < segments; i++)
        {
            if (bytesLeft >= SegmentSize)
            {
                bytesLeft -= SegmentSize;
                page[baseOffset + i] = SegmentSize;
            }
            else
            {
                page[baseOffset + i] = (byte)bytesLeft;
            }
        }
        baseOffset += segments;

        payload.Position = 0;
        payload.Read(page, baseOffset, payloadSize);

        var pageLength = HeaderBytes + segments + payloadSize;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            page.AsSpan(22, 4), OggCrc.Crc32(page, pageLength));

        _output.Write(page, 0, pageLength);

        _seqno++;
        _first = false;
        _continued = nextContinued;
        payload.SetLength(0);
    }

    public void Finish() => FlushPage();
}
