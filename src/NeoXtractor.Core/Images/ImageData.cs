namespace NeoXtractor.Core.Images;

/// <summary>
/// Decoded RGBA image. Pure data returned by the kernel — the GUI/CLI decide
/// how to display or encode it (replaces PIL Image in core/images.py).
/// </summary>
public sealed class ImageData
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>RGBA8888, row-major, top-left origin.</summary>
    public byte[] Rgba { get; }

    public ImageData(int width, int height, byte[] rgba)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Invalid image size {width}x{height}");
        }
        if (rgba.Length < width * height * 4)
        {
            throw new ArgumentException(
                $"RGBA buffer too small: need {width * height * 4}, got {rgba.Length}", nameof(rgba));
        }
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    /// <summary>Create from BGRA8888 bytes (what texture2ddecoder emits).</summary>
    public static ImageData FromBgra(int width, int height, byte[] bgra)
    {
        var count = width * height * 4;
        if (bgra.Length < count)
        {
            throw new ArgumentException($"BGRA buffer too small: need {count}, got {bgra.Length}", nameof(bgra));
        }
        var rgba = new byte[count];
        for (var i = 0; i < count; i += 4)
        {
            rgba[i] = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i];
            rgba[i + 3] = bgra[i + 3];
        }
        return new ImageData(width, height, rgba);
    }

    /// <summary>Create from RGB888 / BGR888 bytes.</summary>
    public static ImageData FromRgb(int width, int height, byte[] rgb, bool bgr = false)
    {
        var count = width * height;
        if (rgb.Length < count * 3)
        {
            throw new ArgumentException($"RGB buffer too small: need {count * 3}, got {rgb.Length}", nameof(rgb));
        }
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            rgba[i * 4] = rgb[i * 3 + (bgr ? 2 : 0)];
            rgba[i * 4 + 1] = rgb[i * 3 + 1];
            rgba[i * 4 + 2] = rgb[i * 3 + (bgr ? 0 : 2)];
            rgba[i * 4 + 3] = 255;
        }
        return new ImageData(width, height, rgba);
    }

    public byte[] ToPngBytes() => PngEncoder.Encode(this);
}
