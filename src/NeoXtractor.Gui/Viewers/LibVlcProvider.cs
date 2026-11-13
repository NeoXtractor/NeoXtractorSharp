using LibVLCSharp.Shared;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Gui.Viewers;

/// <summary>One process-wide LibVLC instance shared by audio and video viewers.</summary>
internal static class LibVlcProvider
{
    private static readonly Lazy<LibVLC?> Shared = new(() =>
    {
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            return new LibVLC();
        }
        catch (Exception exception)
        {
            // Windows and macOS ship LibVLC through NuGet; on Linux it comes from
            // the system, so a missing runtime must not take the viewer down.
            Log.Warning($"LibVLC unavailable: {exception.Message}");
            return null;
        }
    });

    /// <summary>Shared LibVLC instance, or null when the platform has no VLC runtime.</summary>
    public static LibVLC? Instance => Shared.Value;
}
