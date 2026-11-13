using Avalonia;

namespace NeoXtractor.Gui.Settings;

/// <summary>
/// Turns the stored <c>graphics.backend</c> preference into Avalonia platform
/// options. The numeric values are the ones the Python build wrote, so an
/// existing settings.json keeps its meaning.
/// </summary>
public static class GraphicsBackend
{
    // Values carried over from the Python settings file.
    public const int Auto = 0;
    public const int OpenGl = 1;
    public const int Vulkan = 2;
    public const int Metal = 3;
    public const int Direct3D11 = 4;
    public const int Direct3D12 = 5;

    /// <summary>
    /// Applies the preference before the windowing system initialises. Every
    /// platform gets an ordered fallback list: the requested backend first, then
    /// the platform default, then software, so a driver that cannot honour the
    /// request still leaves a usable window.
    /// </summary>
    public static AppBuilder Apply(AppBuilder builder, int backend)
    {
        if (OperatingSystem.IsWindows())
        {
            var modes = backend switch
            {
                OpenGl => new[] { Win32RenderingMode.Wgl, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
                Vulkan => new[] { Win32RenderingMode.Vulkan, Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
                // ANGLE is the only Direct3D path in Avalonia; it runs on D3D11 and
                // has no D3D12 variant, so both stored values resolve to it.
                Direct3D11 or Direct3D12 => new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
                _ => new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
            };
            return builder.With(new Win32PlatformOptions { RenderingMode = modes });
        }

        if (OperatingSystem.IsLinux())
        {
            var modes = backend switch
            {
                OpenGl => new[] { X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software },
                Vulkan => new[] { X11RenderingMode.Vulkan, X11RenderingMode.Glx, X11RenderingMode.Software },
                _ => new[] { X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software },
            };
            return builder.With(new X11PlatformOptions { RenderingMode = modes });
        }

        if (OperatingSystem.IsMacOS())
        {
            var modes = backend switch
            {
                OpenGl => new[] { AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software },
                _ => new[] { AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software },
            };
            return builder.With(new AvaloniaNativePlatformOptions { RenderingMode = modes });
        }

        return builder;
    }

    /// <summary>
    /// Backends the settings window offers on the current platform. A backend the
    /// platform build does not ship is not listed, because selecting it would only
    /// fall through to the default and look like a setting that does nothing.
    /// </summary>
    public static IReadOnlyList<(int Value, string Name)> Available()
    {
        if (OperatingSystem.IsWindows())
        {
            return
            [
                (Auto, "Auto"),
                (Direct3D11, "Direct3D 11 (ANGLE)"),
                (OpenGl, "OpenGL"),
                (Vulkan, "Vulkan"),
            ];
        }

        if (OperatingSystem.IsLinux())
        {
            return [(Auto, "Auto"), (OpenGl, "OpenGL"), (Vulkan, "Vulkan")];
        }

        if (OperatingSystem.IsMacOS())
        {
            return [(Auto, "Auto"), (Metal, "Metal")];
        }

        return [(Auto, "Auto")];
    }
}
