using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Images;
using NeoXtractor.Core.Npk;
using NeoXtractor.Gui.Theme;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Texture preview (gui/widgets/viewers/texture_viewer.py).</summary>
public sealed class TextureViewer : ViewerBase
{
    private readonly TextBlock _message = new()
    {
        Text = "No image loaded",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _size = new();
    private readonly TextBlock _renderedSize = new();
    private readonly CheckBox _flip = new() { Content = "Flip Vertically" };
    private readonly CheckBox _channelR = new() { Content = "R", IsChecked = true };
    private readonly CheckBox _channelG = new() { Content = "G", IsChecked = true };
    private readonly CheckBox _channelB = new() { Content = "B", IsChecked = true };
    private readonly CheckBox _channelA = new() { Content = "A", IsChecked = true };
    // Formats handled by the kernel decoder. Everything else the viewer accepts
    // (png/jpg/...) is a standard image and goes through Avalonia's decoder,
    // mirroring Qt's QImage.fromData branch in texture_viewer.py.
    private static readonly HashSet<string> KernelExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "dds", "psd", "pvr", "ktx", "ktx_low", "astc", "cbk",
    };

    private ImageData? _texture;
    private Bitmap? _bitmap;
    private int _loadGeneration;

    public TextureViewer()
    {
        _image.IsVisible = false;
        _size.IsVisible = false;
        _renderedSize.IsVisible = false;

        _flip.IsCheckedChanged += (_, _) => ApplyModifiers();
        foreach (var channel in new[] { _channelR, _channelG, _channelB, _channelA })
        {
            channel.IsCheckedChanged += (_, _) => ApplyModifiers();
        }

        var sizes = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 10,
        };
        sizes.Children.Add(_size);
        sizes.Children.Add(_renderedSize);

        var channels = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
        };
        channels.Children.Add(_channelR);
        channels.Children.Add(_channelG);
        channels.Children.Add(_channelB);
        channels.Children.Add(_channelA);

        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto") };
        var viewport = new Grid();
        viewport.Children.Add(_message);
        viewport.Children.Add(_image);
        layout.Children.Add(viewport);
        Grid.SetRow(sizes, 1);
        layout.Children.Add(sizes);
        Grid.SetRow(_flip, 2);
        layout.Children.Add(_flip);
        Grid.SetRow(channels, 3);
        layout.Children.Add(channels);
        Content = layout;
    }

    public override string ViewerName => "Texture Viewer";

    public override IReadOnlySet<string> AcceptedExtensions { get; } = new HashSet<string>
    {
        "png", "jpg", "jpeg", "bmp", "gif", "tga", "tiff", "webp",
        "dds", "pvr", "ktx", "ktx_low", "astc", "cbk",
    };

    public override void SetFile(ArchiveEntry entry)
    {
        _loadGeneration++;
        var extension = ValidateExtension(entry);
        _message.Text = "Loading image...";
        _message.IsVisible = true;
        try
        {
            _texture = ConvertEntry(entry.Data, extension);
        }
        catch (Exception exception)
        {
            ShowLoadError(exception);
            return;
        }

        ShowLoaded();
        ApplyModifiers();
    }

    public override async Task SetFileAsync(ArchiveEntry entry)
    {
        var generation = ++_loadGeneration;
        var extension = ValidateExtension(entry);
        _message.Text = "Loading image...";
        _message.IsVisible = true;
        ImageData texture;
        try
        {
            texture = await Task.Run(() => ConvertEntry(entry.Data, extension));
        }
        catch (Exception exception)
        {
            if (generation == _loadGeneration)
            {
                ShowLoadError(exception);
            }
            return;
        }

        if (generation != _loadGeneration)
        {
            return;
        }
        _texture = texture;
        ShowLoaded();
        await ApplyModifiersAsync();
    }

    private string ValidateExtension(ArchiveEntry entry)
    {
        var extension = entry.Extension.ToLowerInvariant();
        if (!AcceptedExtensions.Contains(extension))
        {
            throw new NotSupportedException($"Unsupported image format: {entry.Extension}");
        }
        return extension;
    }

    private void ShowLoadError(Exception exception)
    {
        _message.Text = $"Failed to load image: {exception.Message}";
        _message.IsVisible = true;
        _image.IsVisible = false;
    }

    private void ShowLoaded()
    {
        _message.IsVisible = false;
        _image.IsVisible = true;
        _size.IsVisible = true;
        _renderedSize.IsVisible = false;
        _size.Text = $"Size: {_texture!.Width} x {_texture.Height}";
    }

    public override void UnloadFile()
    {
        _loadGeneration++;
        _texture = null;
        _bitmap?.Dispose();
        _bitmap = null;
        _image.Source = null;
        _image.IsVisible = false;
        _message.Text = "No image loaded";
        _message.IsVisible = true;
        _size.IsVisible = false;
        _renderedSize.IsVisible = false;
    }

    private static ImageData ConvertEntry(byte[] data, string extension)
    {
        var kernel = KernelExtensions.Contains(extension) ||
                     (data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual("CompBlks"u8));
        return kernel ? TextureConverter.Convert(data, extension) : DecodeStandardImage(data);
    }

    /// <summary>
    /// Decodes standard images (PNG/JPEG/GIF/BMP/WebP) with Avalonia's reader
    /// into the same RGBA buffer the kernel decoders produce, so the channel
    /// and flip modifiers keep working. Same pixel path as CocosViewer.DecodePng.
    /// </summary>
    private static ImageData DecodeStandardImage(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var bitmap = new Bitmap(stream);
        var size = bitmap.PixelSize;
        var width = size.Width;
        var height = size.Height;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("Image has no pixels");
        }

        using var target = new WriteableBitmap(size, new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer framebuffer = target.Lock();
        bitmap.CopyPixels(framebuffer);

        var bytesPerRow = width * 4;
        if (framebuffer.RowBytes < bytesPerRow)
        {
            throw new InvalidDataException("Image buffer stride is too small");
        }

        var bgra = new byte[bytesPerRow * height];
        var row = new byte[framebuffer.RowBytes];
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(IntPtr.Add(framebuffer.Address, y * framebuffer.RowBytes), row, 0, row.Length);
            Buffer.BlockCopy(row, 0, bgra, y * bytesPerRow, bytesPerRow);
        }

        return ImageData.FromBgra(width, height, bgra);
    }

    private void ApplyModifiers()
    {
        if (_texture is null)
        {
            return;
        }
        ShowBitmap(RenderModifiers(_texture, CaptureModifiers()));
    }

    private async Task ApplyModifiersAsync()
    {
        if (_texture is not { } texture)
        {
            return;
        }

        var generation = _loadGeneration;
        var modifiers = CaptureModifiers();
        var png = await Task.Run(() => RenderModifiers(texture, modifiers));
        if (generation == _loadGeneration && modifiers == CaptureModifiers())
        {
            ShowBitmap(png);
        }
    }

    private (bool ShowAlpha, double R, double G, double B) CaptureModifiers() =>
        (_channelA.IsChecked == true,
         _channelR.IsChecked == true ? 1.0 : 0.0,
         _channelG.IsChecked == true ? 1.0 : 0.0,
         _channelB.IsChecked == true ? 1.0 : 0.0);

    /// <summary>
    /// Channel filtering and PNG encoding for the current texture. The check
    /// states arrive as plain values so this stays safe to run on a worker.
    /// </summary>
    private static byte[] RenderModifiers(
        ImageData texture, (bool ShowAlpha, double R, double G, double B) modifiers)
    {
        // Same semantics as core image modifiers: unchecking a colour channel
        // zeroes it, while unchecking alpha forces full opacity (the alpha
        // channel is ignored rather than made transparent).
        var rgba = new byte[texture.Rgba.Length];
        Array.Copy(texture.Rgba, rgba, rgba.Length);
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            rgba[i] = (byte)(rgba[i] * modifiers.R);
            rgba[i + 1] = (byte)(rgba[i + 1] * modifiers.G);
            rgba[i + 2] = (byte)(rgba[i + 2] * modifiers.B);
            rgba[i + 3] = modifiers.ShowAlpha ? rgba[i + 3] : (byte)255;
        }

        return new ImageData(texture.Width, texture.Height, rgba).ToPngBytes();
    }

    private void ShowBitmap(byte[] png)
    {
        using var stream = new MemoryStream(png);
        _bitmap?.Dispose();
        _bitmap = new Bitmap(stream);
        _image.Source = _bitmap;
        _image.RenderTransform = _flip.IsChecked == true
            ? TransformOperations.Parse("scale(1, -1)")
            : TransformOperations.Identity;
    }
}
