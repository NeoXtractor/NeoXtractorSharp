using System.Buffers.Binary;
using Fmod5Sharp;
using Fmod5Sharp.FmodTypes;

namespace NeoXtractor.Core.Audio.Fmod;

internal sealed class Fsb5Bank : IAudioBank
{
    private readonly FmodSoundBank _bank;

    public Fsb5Bank(byte[] data)
    {
        ValidateLayout(data);
        _bank = FsbLoader.LoadFsbFromByteArray(data);
        Tracks = _bank.Samples.Select((sample, index) =>
        {
            var ordinal = FormattableString.Invariant($"{index + 1:D4}");
            var name = sample.Name?.Trim();
            var stem = string.IsNullOrEmpty(name) ? ordinal : $"{ordinal}_{SafeFileStem(name)}";
            return new AudioBankTrack(string.IsNullOrEmpty(name) ? ordinal : $"{ordinal}  {name}", stem);
        }).ToArray();
    }

    public IReadOnlyList<AudioBankTrack> Tracks { get; }

    public AudioClip ReadTrack(int index)
    {
        var sample = _bank.Samples[index];
        if (!sample.RebuildAsStandardFileFormat(out var data, out var extension))
        {
            throw new NotSupportedException($"FSB5 track {index + 1} uses unsupported codec {_bank.Header.AudioType}.");
        }

        return new AudioClip(data, extension);
    }

    private static string SafeFileStem(string name)
    {
        const string invalid = "<>:\"/\\|?*";
        var safe = new string(name.Take(100).Select(character =>
            char.IsControl(character) || invalid.Contains(character) ? '_' : character).ToArray());
        return safe.TrimEnd(' ', '.');
    }

    // Validate ranges before the managed decoder allocates its sample buffers.
    private static void ValidateLayout(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x3C)
        {
            throw new InvalidDataException("Truncated FSB5 header.");
        }

        var version = ReadUInt32(data, 4);
        var headerSize = version switch
        {
            0 => 0x40,
            1 => 0x3C,
            _ => throw new InvalidDataException($"Unsupported FSB5 header version {version}."),
        };
        var count = ReadUInt32(data, 8);
        var headerEnd = headerSize + (long)ReadUInt32(data, 12);
        var namesSize = (long)ReadUInt32(data, 16);
        var dataSize = (long)ReadUInt32(data, 20);
        if (headerEnd + namesSize + dataSize > data.Length || count * 8L > headerEnd - headerSize ||
            (namesSize != 0 && count * 4L > namesSize))
        {
            throw new InvalidDataException("Invalid FSB5 section lengths.");
        }

        var offset = headerSize;
        long previous = -1;
        for (var index = 0; index < count; index++)
        {
            if (headerEnd - offset < 8)
            {
                throw new InvalidDataException("Truncated FSB5 sample header.");
            }
            var header = BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
            offset += 8;
            var sampleOffset = (long)((header >> 7) & 0x07FFFFFF) << 5;
            if (sampleOffset < previous || sampleOffset > dataSize)
            {
                throw new InvalidDataException("Invalid FSB5 sample offset.");
            }
            previous = sampleOffset;
            while ((header & 1) != 0)
            {
                if (headerEnd - offset < 4)
                {
                    throw new InvalidDataException("Truncated FSB5 sample metadata.");
                }
                header = ReadUInt32(data, offset);
                var length = (int)((header >> 1) & 0xFFFFFF);
                offset += 4;
                if (length > headerEnd - offset)
                {
                    throw new InvalidDataException("Invalid FSB5 sample metadata length.");
                }
                offset += length;
            }
        }

        if (namesSize == 0)
        {
            return;
        }

        var names = data.Slice((int)headerEnd, (int)namesSize);
        var lastTerminator = names.LastIndexOf((byte)0);
        for (var index = 0; index < count; index++)
        {
            var nameOffset = ReadUInt32(names, index * 4);
            if (nameOffset < count * 4L || nameOffset > lastTerminator)
            {
                throw new InvalidDataException("Invalid FSB5 track name offset.");
            }
        }
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
