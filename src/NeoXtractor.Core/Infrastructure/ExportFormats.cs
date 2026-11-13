using NeoXtractor.Core.Audio.Wwise;
using NeoXtractor.Core.Video.NewBasis;

namespace NeoXtractor.Core.Infrastructure;

/// <summary>Format conversions selected for ordinary archive extraction.</summary>
public static class ExportFormats
{
    public static byte[] WwiseOgg(byte[] data) => Wem.ToOgg(data);

    public static byte[] NbsVideo(byte[] data, string format)
    {
        var video = Nbs.Parse(data);
        return format switch
        {
            "mkv" => Nbs.ToMkv(video),
            "ivf" => Nbs.ToIvf(video),
            _ => throw new ArgumentException($"Unsupported NBS export format: {format}", nameof(format)),
        };
    }
}
