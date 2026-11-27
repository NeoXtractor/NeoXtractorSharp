using System.Buffers.Binary;

namespace NeoXtractor.Core.Audio.Wwise;

/// <summary>Packed Vorbis codebook library (CodebookLibrary.cs / Tremor lowmem).</summary>
public sealed class WemCodebookLibrary
{
    private byte[]? _codebookData;
    private uint[]? _codebookOffsets;
    private int _codebookCount;

    /// <summary>Port of CodebookLibrary.ILog: number of significant bits.</summary>
    public static int ILog(uint v)
    {
        var ret = 0;
        while (v != 0)
        {
            ret++;
            v >>= 1;
        }
        return ret;
    }

    /// <summary>Port of CodebookLibrary.BookMaptype1Quantvals.</summary>
    public static int BookMaptype1Quantvals(uint entries, uint dimensions)
    {
        var bits = ILog(entries);
        var vals = entries >> (int)(((bits - 1) * (dimensions - 1)) / dimensions);

        while (true)
        {
            ulong acc = 1;
            ulong acc1 = 1;
            for (var i = 0; i < dimensions; i++)
            {
                acc *= vals;
                acc1 *= vals + 1;
            }
            if (acc <= entries && acc1 > entries)
            {
                return (int)vals;
            }
            if (acc > entries)
            {
                vals--;
            }
            else
            {
                vals++;
            }
        }
    }

    public WemCodebookLibrary()
    {
    }

    /// <summary>Load a packed codebook library from raw bytes.</summary>
    public WemCodebookLibrary(byte[] data)
    {
        Load(data);
    }

    /// <summary>
    /// Load the library from <paramref name="filename"/> when given, otherwise
    /// fall back to the ww2ogg codebooks embedded in <see cref="WemCodebooksAoTuV"/>.
    /// </summary>
    public WemCodebookLibrary(string? filename)
    {
        if (string.IsNullOrEmpty(filename))
        {
            Load(WemCodebooksAoTuV.Data.ToArray());
            return;
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(filename);
        }
        catch (IOException exc)
        {
            throw new WemError($"Error opening {filename}: {exc.Message}", exc);
        }

        Load(data);
    }

    private void Load(byte[] data)
    {
        var fileSize = data.Length;
        if (fileSize < 8)
        {
            throw new ParseErrorStr("codebook library truncated");
        }

        var offsetOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(fileSize - 4, 4));
        if (offsetOffset > fileSize)
        {
            throw new ParseErrorStr("codebook library truncated");
        }
        _codebookCount = (int)((fileSize - offsetOffset) / 4);

        _codebookData = data[..(int)offsetOffset];
        _codebookOffsets = new uint[_codebookCount];
        for (var i = 0; i < _codebookCount; i++)
        {
            _codebookOffsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(
                data.AsSpan((int)offsetOffset + i * 4, 4));
        }
    }

    /// <summary>Port of CodebookLibrary.GetCodebook; returns (data, size).</summary>
    public (byte[] Data, int Size)? GetCodebook(int i)
    {
        if (_codebookData is null || _codebookOffsets is null)
        {
            throw new ParseErrorStr("codebook library not loaded");
        }
        if (i >= _codebookCount - 1 || i < 0)
        {
            return null;
        }
        var start = _codebookOffsets[i];
        var size = (int)(_codebookOffsets[i + 1] - start);
        return (_codebookData[(int)start..((int)start + size)], size);
    }

    /// <summary>Port of CodebookLibrary.Rebuild(int, BitWriter).</summary>
    public void Rebuild(int i, WemBitWriter bos)
    {
        var cb = GetCodebook(i);
        if (cb is null)
        {
            throw new InvalidId(i);
        }
        var (data, size) = cb.Value;
        var bis = new WemBitReader(new WemByteStream(data));
        RebuildStream(bis, size, bos);
    }

    /// <summary>Port of CodebookLibrary.Copy: copy a full inline codebook.</summary>
    public void Copy(WemBitReader bis, WemBitWriter bos)
    {
        var identifier = bis.Read(24);
        var dimensions = bis.Read(16);
        var entries = bis.Read(24);

        if (identifier != 0x564342)
        {
            throw new ParseErrorStr("invalid codebook identifier");
        }

        bos.Write(identifier, 24);
        bos.Write(dimensions, 16);
        bos.Write(entries, 24);

        var ordered = bis.Read(1);
        bos.Write(ordered, 1);
        if (ordered != 0)
        {
            var initialLength = bis.Read(5);
            bos.Write(initialLength, 5);

            uint currentEntry = 0;
            while (currentEntry < entries)
            {
                var numberBits = ILog(entries - currentEntry);
                var number = bis.Read(numberBits);
                bos.Write(number, numberBits);
                currentEntry += number;
            }
            if (currentEntry > entries)
            {
                throw new ParseErrorStr("current_entry out of range");
            }
        }
        else
        {
            var sparse = bis.Read(1);
            bos.Write(sparse, 1);

            for (uint i = 0; i < entries; i++)
            {
                var presentBool = true;
                if (sparse != 0)
                {
                    var present = bis.Read(1);
                    bos.Write(present, 1);
                    presentBool = present != 0;
                }
                if (presentBool)
                {
                    var codewordLength = bis.Read(5);
                    bos.Write(codewordLength, 5);
                }
            }
        }

        var lookupType = bis.Read(4);
        bos.Write(lookupType, 4);

        switch (lookupType)
        {
            case 0:
                break;
            case 1:
            {
                var minimum = bis.Read(32);
                var maximum = bis.Read(32);
                var valueLength = bis.Read(4);
                var sequenceFlag = bis.Read(1);
                bos.Write(minimum, 32);
                bos.Write(maximum, 32);
                bos.Write(valueLength, 4);
                bos.Write(sequenceFlag, 1);

                var quantvals = BookMaptype1Quantvals(entries, dimensions);
                for (var i = 0; i < quantvals; i++)
                {
                    var val = bis.Read((int)valueLength + 1);
                    bos.Write(val, (int)valueLength + 1);
                }
                break;
            }
            case 2:
                throw new ParseErrorStr("didn't expect lookup type 2");
            default:
                throw new ParseErrorStr("invalid lookup type");
        }
    }

    /// <summary>Port of CodebookLibrary.Rebuild(BitReader, ulong, BitWriter).</summary>
    public void RebuildStream(WemBitReader bis, int cbSize, WemBitWriter bos)
    {
        var dimensions = bis.Read(4);
        var entries = bis.Read(14);

        bos.Write(0x564342, 24);
        bos.Write(dimensions, 16);
        bos.Write(entries, 24);

        var ordered = bis.Read(1);
        bos.Write(ordered, 1);
        if (ordered != 0)
        {
            var initialLength = bis.Read(5);
            bos.Write(initialLength, 5);

            uint currentEntry = 0;
            while (currentEntry < entries)
            {
                var numberBits = ILog(entries - currentEntry);
                var number = bis.Read(numberBits);
                bos.Write(number, numberBits);
                currentEntry += number;
            }
            if (currentEntry > entries)
            {
                throw new ParseErrorStr("current_entry out of range");
            }
        }
        else
        {
            var codewordLengthLength = bis.Read(3);
            var sparse = bis.Read(1);

            if (codewordLengthLength == 0 || codewordLengthLength > 5)
            {
                throw new ParseErrorStr("nonsense codeword length");
            }

            bos.Write(sparse, 1);

            for (uint i = 0; i < entries; i++)
            {
                var presentBool = true;
                if (sparse != 0)
                {
                    var present = bis.Read(1);
                    bos.Write(present, 1);
                    presentBool = present != 0;
                }
                if (presentBool)
                {
                    var codewordLength = bis.Read((int)codewordLengthLength);
                    bos.Write(codewordLength, 5);
                }
            }
        }

        var lookupType = bis.Read(1);
        bos.Write(lookupType, 4);

        switch (lookupType)
        {
            case 0:
                break;
            case 1:
            {
                var minimum = bis.Read(32);
                var maximum = bis.Read(32);
                var valueLength = bis.Read(4);
                var sequenceFlag = bis.Read(1);
                bos.Write(minimum, 32);
                bos.Write(maximum, 32);
                bos.Write(valueLength, 4);
                bos.Write(sequenceFlag, 1);

                var quantvals = BookMaptype1Quantvals(entries, dimensions);
                for (var i = 0; i < quantvals; i++)
                {
                    var val = bis.Read((int)valueLength + 1);
                    bos.Write(val, (int)valueLength + 1);
                }
                break;
            }
            case 2:
                throw new ParseErrorStr("didn't expect lookup type 2");
            default:
                throw new ParseErrorStr("invalid lookup type");
        }

        // check that we used exactly all bytes
        if (cbSize != 0 && bis.TotalBitsRead / 8 + 1 != cbSize)
        {
            throw new SizeMismatch(cbSize, bis.TotalBitsRead / 8 + 1);
        }
    }
}
