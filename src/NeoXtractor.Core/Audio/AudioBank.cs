using NeoXtractor.Core.Audio.Fmod;
using NeoXtractor.Core.Audio.Wwise;

namespace NeoXtractor.Core.Audio;

public sealed record AudioBankTrack(string Name, string FileStem)
{
    public override string ToString() => Name;
}

public sealed record AudioClip(byte[] Data, string Extension)
{
    public static string PlayableWemFormat(string codec) => codec switch
    {
        "vorbis" => "ogg",
        "opus" => "opus",
        _ => "wav",
    };

    public AudioClip ConvertTo(string? target)
    {
        target = target?.TrimStart('.').ToLowerInvariant();
        if (target == "decoded")
        {
            target = Extension == "wem" ? PlayableWemFormat(Wem.Probe(Data).Codec) : Extension;
        }
        if (target is null || Extension == target)
        {
            return this;
        }

        if (Extension == "wem" && target is "ogg" or "opus" or "wav")
        {
            return new AudioClip(Wem.Convert(Data, target), target);
        }

        throw new NotSupportedException($"This track exports as .{Extension}. Conversion to .{target} is unavailable.");
    }
}

/// <summary>Lists and reads audio tracks from a sound bank.</summary>
public interface IAudioBank
{
    IReadOnlyList<AudioBankTrack> Tracks { get; }

    /// <summary>Reads one track using its zero-based position in the bank.</summary>
    AudioClip ReadTrack(int index);
}

public static class AudioBank
{
    public static bool IsBank(ReadOnlySpan<byte> data) =>
        data.StartsWith("BKHD"u8) || data.StartsWith("FSB5"u8);

    public static bool IsBankExtension(string extension) =>
        extension.Equals("bnk", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals("fsb", StringComparison.OrdinalIgnoreCase);

    public static IAudioBank Open(byte[] data)
    {
        if (data.AsSpan().StartsWith("FSB5"u8))
        {
            return new Fsb5Bank(data);
        }

        if (data.AsSpan().StartsWith("BKHD"u8))
        {
            return new WwiseBank(data);
        }

        throw new InvalidDataException("Unsupported audio bank. Expected Wwise BNK or FMOD FSB5.");
    }

    private sealed class WwiseBank : IAudioBank
    {
        private readonly List<(uint ShortId, byte[] Wem)> _media;

        public WwiseBank(byte[] data)
        {
            _media = BnkContainer.ExtractWemMedia(data);
            Tracks = _media.Select(media =>
            {
                var id = media.ShortId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return new AudioBankTrack(id, id);
            }).ToArray();
        }

        public IReadOnlyList<AudioBankTrack> Tracks { get; }

        public AudioClip ReadTrack(int index) => new(_media[index].Wem, "wem");
    }
}
