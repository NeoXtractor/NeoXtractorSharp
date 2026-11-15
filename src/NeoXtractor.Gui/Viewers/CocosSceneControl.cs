using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NeoXtractor.Core.Cocos;
using NeoXtractor.Core.Images;

namespace NeoXtractor.Gui.Viewers;

/// <summary>
/// Canvas that paints a parsed Cocos UI tree (port of PreviewScene in
/// gui/widgets/viewers/cocos_viewer/cocos_viewer.py). Drawing is read-only:
/// zoom/pan plus click-to-select, no inspector editing.
/// </summary>
internal sealed class CocosSceneControl : Control
{
    private const int MaxDepth = 200;

    private static readonly IBrush CanvasBackground = new SolidColorBrush(Color.Parse("#0f1720"));
    private static readonly IBrush PlaceholderBrush = new SolidColorBrush(Color.Parse("#ff00ff"), 0.45);
    private static readonly IPen RootPen = new Pen(new SolidColorBrush(Color.Parse("#22c55e")), 1.5, new DashStyle([4, 3], 0));
    private static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.Parse("#f59e0b")), 2.0, new DashStyle([4, 3], 0));
    private static readonly IBrush HintBrush = new SolidColorBrush(Color.Parse("#cbd5e1"));

    private readonly List<DrawItem> _items = [];
    private readonly Dictionary<(string Key, uint Tint), Bitmap> _bitmaps = [];
    private JsonObject? _root;
    private CocosResourceResolver? _resolver;
    private CocosAnimationOverrides? _overrides;
    private string? _selectedPath;
    private double _rootWidth = 1280.0;
    private double _rootHeight = 720.0;
    private double _zoom = 1.0;
    private Point _pan;
    private bool _needsFit;
    private bool _panning;
    private bool _leftPending;
    private Point _panStart;

    /// <summary>Left-button travel (px) that turns a click into a canvas pan.</summary>
    private const double LeftDragThreshold = 3.0;

    public CocosSceneControl()
    {
        ClipToBounds = true;
    }

    public event Action<string>? NodeSelected;

    public string? SelectedPath
    {
        get => _selectedPath;
        set
        {
            if (string.Equals(_selectedPath, value, StringComparison.Ordinal))
            {
                return;
            }

            _selectedPath = value;
            InvalidateVisual();
        }
    }

    public void SetDocument(
        JsonObject? root,
        double width,
        double height,
        CocosResourceResolver? resolver,
        CocosAnimationOverrides? overrides,
        string? selectedPath)
    {
        DisposeBitmaps();
        _root = root;
        _rootWidth = Math.Max(width, 1.0);
        _rootHeight = Math.Max(height, 1.0);
        _resolver = resolver;
        _overrides = overrides;
        _selectedPath = selectedPath;
        _needsFit = true;
        InvalidateVisual();
    }

    public void SetOverrides(CocosAnimationOverrides? overrides)
    {
        _overrides = overrides;
        InvalidateVisual();
    }

    public void DisposeBitmaps()
    {
        foreach (Bitmap bitmap in _bitmaps.Values)
        {
            bitmap.Dispose();
        }

        _bitmaps.Clear();
    }

    private void ComputeFit()
    {
        double viewWidth = Bounds.Width;
        double viewHeight = Bounds.Height;
        if (viewWidth <= 1.0 || viewHeight <= 1.0)
        {
            _needsFit = true;
            return;
        }

        double scale = Math.Min(
            (viewWidth - 32.0) / Math.Max(_rootWidth, 1.0),
            (viewHeight - 32.0) / Math.Max(_rootHeight, 1.0));
        _zoom = Math.Clamp(scale, 0.02, 40.0);
        _pan = new Point(
            (viewWidth - _rootWidth * _zoom) / 2.0,
            (viewHeight - _rootHeight * _zoom) / 2.0);
        _needsFit = false;
    }

    /// <summary>Re-fits the scene to the viewport; must be called outside the render pass.</summary>
    public void Fit()
    {
        ComputeFit();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(CanvasBackground, bounds);

        if (_root is null)
        {
            DrawHint(context, bounds, "No UI document loaded");
            return;
        }

        if (_needsFit && bounds.Width > 1.0 && bounds.Height > 1.0)
        {
            ComputeFit();
        }

        _items.Clear();
        var view = CocosAffine.Scale(_zoom, _zoom).Then(CocosAffine.Translate(_pan.X, _pan.Y));
        var rootToScene = CocosAffine.FlipY(_rootHeight).Then(view);

        context.DrawRectangle(
            null,
            RootPen,
            new Rect(_pan.X, _pan.Y, _rootWidth * _zoom, _rootHeight * _zoom));

        DrawNode(context, _root, CocosRuntime.RootPath(_root), rootToScene, 1.0, 0);
        DrawSelection(context);

        if (_items.Count == 0)
        {
            DrawHint(context, bounds, "Document contains no drawable nodes");
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_root is null)
        {
            return;
        }

        Point position = e.GetPosition(this);
        double oldZoom = _zoom;
        double factor = e.Delta.Y >= 0 ? 1.15 : 1.0 / 1.15;
        double newZoom = Math.Clamp(oldZoom * factor, 0.02, 40.0);
        if (Math.Abs(newZoom - oldZoom) < 1e-9)
        {
            return;
        }

        double sceneX = (position.X - _pan.X) / oldZoom;
        double sceneY = (position.Y - _pan.Y) / oldZoom;
        _pan = new Point(position.X - sceneX * newZoom, position.Y - sceneY * newZoom);
        _zoom = newZoom;
        _needsFit = false;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsMiddleButtonPressed || properties.IsRightButtonPressed)
        {
            _panning = true;
            _panStart = e.GetPosition(this);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (!properties.IsLeftButtonPressed)
        {
            return;
        }

        // Left button: a click selects, a drag pans. The mode is decided on the
        // first move past the threshold so a plain click still selects a node.
        _leftPending = true;
        _panStart = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point position = e.GetPosition(this);

        if (_leftPending && !_panning)
        {
            if (Math.Abs(position.X - _panStart.X) + Math.Abs(position.Y - _panStart.Y)
                <= LeftDragThreshold)
            {
                return;
            }
            _panning = true;
            _panStart = position;
        }

        if (!_panning)
        {
            return;
        }

        _pan = new Point(
            _pan.X + (position.X - _panStart.X),
            _pan.Y + (position.Y - _panStart.Y));
        _panStart = position;
        _needsFit = false;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panning)
        {
            _panning = false;
            _leftPending = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (!_leftPending)
        {
            return;
        }

        _leftPending = false;
        e.Pointer.Capture(null);
        string? hit = HitTest(e.GetPosition(this));
        if (hit is not null)
        {
            _selectedPath = hit;
            InvalidateVisual();
            NodeSelected?.Invoke(hit);
        }
        e.Handled = true;
    }

    private void DrawNode(
        DrawingContext context,
        JsonObject node,
        string path,
        CocosAffine parentToScene,
        double inheritedAlpha,
        int depth)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        JsonNode? visible = CocosRuntime.EffectiveProperty(node, _overrides, "VisibleForFrame");
        if (!CocosRuntime.Bool(visible, true))
        {
            return;
        }

        var details = node["details"] as JsonObject;
        JsonNode? resource = CocosRuntime.EffectiveProperty(node, _overrides, "FileData");
        CocosTexture? texture = _resolver?.LoadResource(resource);

        double sizeWidth = Math.Max(0.0, CocosRuntime.DictFloat(node["size"], "width"));
        double sizeHeight = Math.Max(0.0, CocosRuntime.DictFloat(node["size"], "height"));
        bool ignoreSize = CocosRuntime.Bool(node["ignoreSize"]);
        double baseWidth;
        double baseHeight;
        if (ignoreSize)
        {
            baseWidth = texture?.Image.Width ?? 0;
            baseHeight = texture?.Image.Height ?? 0;
        }
        else
        {
            baseWidth = sizeWidth > 0.0 ? sizeWidth : texture?.Image.Width ?? 0;
            baseHeight = sizeHeight > 0.0 ? sizeHeight : texture?.Image.Height ?? 0;
        }

        var color = CocosRuntime.EffectiveProperty(node, _overrides, "CColor") as JsonObject;
        double nodeAlpha = CocosRuntime.Number(CocosRuntime.EffectiveProperty(node, _overrides, "Alpha"), 255.0) / 255.0;
        double colorAlpha = color is null ? 1.0 : CocosRuntime.DictFloat(color, "a", 255.0) / 255.0;
        double alpha = inheritedAlpha * nodeAlpha * colorAlpha;
        if (alpha <= 0.0001)
        {
            return;
        }

        alpha = Math.Min(alpha, 1.0);

        var local = CocosRuntime.BuildLocalTransform(node, baseWidth, baseHeight);
        var nodeToScene = local.Then(parentToScene);
        var visual = CocosAffine.FlipY(baseHeight);

        bool flipX = CocosRuntime.Bool(node["flipX"]);
        bool flipY = CocosRuntime.Bool(node["flipY"]);
        if ((flipX || flipY) && baseWidth > 0.0 && baseHeight > 0.0)
        {
            var flip = CocosAffine.Translate(baseWidth / 2.0, baseHeight / 2.0)
                .Then(CocosAffine.Scale(flipX ? -1.0 : 1.0, flipY ? -1.0 : 1.0))
                .Then(CocosAffine.Translate(-baseWidth / 2.0, -baseHeight / 2.0));
            visual = flip.Then(visual);
        }

        var matrix = visual.Then(nodeToScene);
        bool hasRect = baseWidth > 0.0 && baseHeight > 0.0;
        if (hasRect)
        {
            _items.Add(new DrawItem(path, ToMatrix(matrix), baseWidth, baseHeight));
        }

        using (context.PushOpacity(alpha))
        {
            var fill = texture is null ? PanelFill(details) : null;
            if (fill is not null && hasRect)
            {
                using (context.PushTransform(ToMatrix(matrix)))
                {
                    context.FillRectangle(
                        new SolidColorBrush(Avalonia.Media.Color.FromArgb(fill.Value.A, fill.Value.R, fill.Value.G, fill.Value.B)),
                        new Rect(0.0, 0.0, baseWidth, baseHeight));
                }
            }

            bool clip = hasRect && IsClipContainer(node, details);
            if (clip)
            {
                var bounds = matrix.MapBounds(baseWidth, baseHeight);
                using (context.PushClip(new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height)))
                {
                    DrawContent(context, node, details, texture, resource, matrix, baseWidth, baseHeight, color);
                    DrawChildren(context, node, path, nodeToScene, alpha, depth);
                }
            }
            else
            {
                DrawContent(context, node, details, texture, resource, matrix, baseWidth, baseHeight, color);
                DrawChildren(context, node, path, nodeToScene, alpha, depth);
            }
        }
    }

    private void DrawChildren(
        DrawingContext context,
        JsonObject node,
        string path,
        CocosAffine nodeToScene,
        double alpha,
        int depth)
    {
        if (node["children"] is not JsonArray children)
        {
            return;
        }

        for (int index = 0; index < children.Count; index++)
        {
            if (children[index] is JsonObject child)
            {
                DrawNode(context, child, CocosRuntime.ChildPath(path, child, index), nodeToScene, alpha, depth + 1);
            }
        }
    }

    private void DrawContent(
        DrawingContext context,
        JsonObject node,
        JsonObject? details,
        CocosTexture? texture,
        JsonNode? resource,
        CocosAffine matrix,
        double baseWidth,
        double baseHeight,
        JsonObject? color)
    {
        bool hasRect = baseWidth > 0.0 && baseHeight > 0.0;
        if (texture is not null && hasRect)
        {
            Bitmap? bitmap = GetBitmap(texture, color);
            if (bitmap is not null)
            {
                using (context.PushTransform(ToMatrix(matrix)))
                {
                    context.DrawImage(
                        bitmap,
                        new Rect(0.0, 0.0, texture.Image.Width, texture.Image.Height),
                        new Rect(0.0, 0.0, baseWidth, baseHeight));
                }
            }
        }
        else if (hasRect && resource is not null)
        {
            using (context.PushTransform(ToMatrix(matrix)))
            {
                context.FillRectangle(PlaceholderBrush, new Rect(0.0, 0.0, baseWidth, baseHeight));
            }
        }

        if (details is null || CocosRuntime.Text(details["text"]) is not { Length: > 0 } text)
        {
            return;
        }

        // RichTextEx and other text widgets store no explicit size; derive one from the
        // node box so the string fills the same area the editor laid out.
        double fontSize = details["fontSize"] is null
            ? Math.Clamp(baseHeight * 0.72, 6.0, 400.0)
            : Math.Clamp(CocosRuntime.Number(details["fontSize"], 16.0), 6.0, 400.0);
        var textColor = details["textColor"] as JsonObject ?? color;
        var brush = new SolidColorBrush(ToColor(textColor, Avalonia.Media.Color.FromRgb(255, 255, 255)));
        TextAlignment alignment = CocosRuntime.Integer(details["horizontalAlignment"]) switch
        {
            1 => TextAlignment.Center,
            2 => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        var formatted = CreateText(text, fontSize, brush, alignment, baseWidth);
        if (baseHeight > 0.0 &&
            (formatted.Height > baseHeight + 1.0 || formatted.Width > baseWidth + 1.0))
        {
            // Simplification of _fit_text_item: scale the font down in one step.
            double scale = Math.Min(
                baseHeight / Math.Max(formatted.Height, 1.0),
                baseWidth > 0.0 ? baseWidth / Math.Max(formatted.Width, 1.0) : 1.0);
            if (scale < 1.0)
            {
                fontSize = Math.Max(6.0, fontSize * scale);
                formatted = CreateText(text, fontSize, brush, alignment, baseWidth);
            }
        }

        if (baseHeight > 0.0)
        {
            formatted.MaxTextHeight = baseHeight;
        }

        double offsetY = 0.0;
        if (baseHeight > 0.0)
        {
            offsetY = CocosRuntime.Integer(details["verticalAlignment"]) switch
            {
                1 => (baseHeight - formatted.Height) / 2.0,
                2 => baseHeight - formatted.Height,
                _ => 0.0,
            };
            offsetY = Math.Max(0.0, offsetY);
        }

        using (context.PushTransform(ToMatrix(matrix)))
        {
            context.DrawText(formatted, new Point(0.0, offsetY));
        }
    }

    private static FormattedText CreateText(
        string text,
        double fontSize,
        IBrush brush,
        TextAlignment alignment,
        double baseWidth)
    {
        // The bundled UI fonts are not installed, so fall back to a CJK-capable system
        // family whenever the string carries Chinese glyphs.
        Typeface typeface = HasCjk(text)
            ? new Typeface(new FontFamily("Microsoft YaHei"))
            : Typeface.Default;
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            brush)
        {
            TextAlignment = alignment,
        };
        if (baseWidth > 0.0)
        {
            formatted.MaxTextWidth = baseWidth;
        }

        return formatted;
    }

    private static bool HasCjk(string text)
    {
        foreach (char character in text)
        {
            if (character is >= '\u2e80' and <= '\u9fff')
            {
                return true;
            }
        }

        return false;
    }

    private void DrawSelection(DrawingContext context)
    {
        if (string.IsNullOrEmpty(_selectedPath))
        {
            return;
        }

        for (int index = _items.Count - 1; index >= 0; index--)
        {
            DrawItem item = _items[index];
            if (!string.Equals(item.Path, _selectedPath, StringComparison.Ordinal))
            {
                continue;
            }

            using (context.PushTransform(item.Matrix))
            {
                context.DrawRectangle(null, SelectionPen, new Rect(0.0, 0.0, item.Width, item.Height));
            }

            return;
        }
    }

    private static void DrawHint(DrawingContext context, Rect bounds, string message)
    {
        var formatted = new FormattedText(
            message,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            14.0,
            HintBrush);
        context.DrawText(
            formatted,
            new Point(
                Math.Max(8.0, (bounds.Width - formatted.Width) / 2.0),
                Math.Max(8.0, (bounds.Height - formatted.Height) / 2.0)));
    }

    private Bitmap? GetBitmap(CocosTexture texture, JsonObject? color)
    {
        uint tint = 0xFFFFFFu;
        ImageData image = texture.Image;
        if (color is not null)
        {
            int red = Math.Clamp(CocosRuntime.Integer(color["r"], 255), 0, 255);
            int green = Math.Clamp(CocosRuntime.Integer(color["g"], 255), 0, 255);
            int blue = Math.Clamp(CocosRuntime.Integer(color["b"], 255), 0, 255);
            tint = (uint)((red << 16) | (green << 8) | blue);
            if (tint != 0xFFFFFFu)
            {
                image = Tint(image, red, green, blue);
            }
        }

        var key = (texture.CacheKey, tint);
        if (_bitmaps.TryGetValue(key, out Bitmap? cached))
        {
            return cached;
        }

        Bitmap? bitmap;
        try
        {
            using var stream = new MemoryStream(image.ToPngBytes());
            bitmap = new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;
        }

        _bitmaps[key] = bitmap;
        return bitmap;
    }

    private static ImageData Tint(ImageData source, int red, int green, int blue)
    {
        var rgba = new byte[source.Rgba.Length];
        for (int index = 0; index + 3 < source.Rgba.Length; index += 4)
        {
            rgba[index] = (byte)(source.Rgba[index] * red / 255);
            rgba[index + 1] = (byte)(source.Rgba[index + 1] * green / 255);
            rgba[index + 2] = (byte)(source.Rgba[index + 2] * blue / 255);
            rgba[index + 3] = source.Rgba[index + 3];
        }

        return new ImageData(source.Width, source.Height, rgba);
    }

    private static Avalonia.Media.Color ToColor(JsonObject? color, Avalonia.Media.Color fallback)
    {
        if (color is null)
        {
            return fallback;
        }

        return Avalonia.Media.Color.FromArgb(
            (byte)Math.Clamp(CocosRuntime.Integer(color["a"], 255), 0, 255),
            (byte)Math.Clamp(CocosRuntime.Integer(color["r"], 255), 0, 255),
            (byte)Math.Clamp(CocosRuntime.Integer(color["g"], 255), 0, 255),
            (byte)Math.Clamp(CocosRuntime.Integer(color["b"], 255), 0, 255));
    }

    private static (byte R, byte G, byte B, byte A)? PanelFill(JsonObject? details)
    {
        if (details is null || details["backgroundColor"] is not JsonObject color)
        {
            return null;
        }

        if (CocosRuntime.Integer(details["colorType"]) == 0)
        {
            return null;
        }

        int alpha = CocosRuntime.Integer(details["backgroundColorOpacity"], CocosRuntime.Integer(color["a"]));
        if (alpha <= 0)
        {
            return null;
        }

        return (
            (byte)Math.Clamp(CocosRuntime.Integer(color["r"]), 0, 255),
            (byte)Math.Clamp(CocosRuntime.Integer(color["g"]), 0, 255),
            (byte)Math.Clamp(CocosRuntime.Integer(color["b"]), 0, 255),
            (byte)Math.Clamp(alpha, 0, 255));
    }

    private static bool IsClipContainer(JsonObject node, JsonObject? details)
    {
        string classname = CocosRuntime.NodeClass(node);
        if (classname is not ("ScrollView" or "ListView" or "PageView"))
        {
            return false;
        }

        return details is null || CocosRuntime.Bool(details["clipEnabled"], true);
    }

    private string? HitTest(Point position)
    {
        for (int index = _items.Count - 1; index >= 0; index--)
        {
            DrawItem item = _items[index];
            var inverse = FromMatrix(item.Matrix).Invert();
            var (x, y) = inverse.Map(position.X, position.Y);
            if (x >= 0.0 && y >= 0.0 && x <= item.Width && y <= item.Height)
            {
                return item.Path;
            }
        }

        return null;
    }

    private static Matrix ToMatrix(CocosAffine affine) =>
        new(affine.M11, affine.M12, affine.M21, affine.M22, affine.M31, affine.M32);

    private static CocosAffine FromMatrix(Matrix matrix) =>
        new(matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32);

    private sealed class DrawItem
    {
        public DrawItem(string path, Matrix matrix, double width, double height)
        {
            Path = path;
            Matrix = matrix;
            Width = width;
            Height = height;
        }

        public string Path { get; }

        public Matrix Matrix { get; }

        public double Width { get; }

        public double Height { get; }
    }
}
