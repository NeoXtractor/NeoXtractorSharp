using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using NeoXtractor.Gui.Theme;
using NeoXtractor.Gui.Views;

namespace NeoXtractor.Gui.Viewers;

/// <summary>Address radix used by the hex grid gutter.</summary>
public enum HexAddressBase
{
    Hexadecimal,
    Decimal,
    Octal,
}

/// <summary>
/// Virtualised hex grid with byte-granular selection, ported from
/// gui/widgets/viewers/hex_viewer/hex_area.py.
///
/// The Python implementation paints rows, address gutter, hex cells and the
/// ASCII column by hand; this port keeps the same layout rules so both viewers
/// look alike, but only renders the rows inside the viewport. Scrolling is
/// driven by the scroll bars owned by <see cref="HexViewer"/>, which keeps the
/// rendered surface small even for multi-megabyte entries.
/// </summary>
public sealed class HexCanvas : Control
{
    private const double Size = 12;
    private const double Padding = 6;
    private const int WheelRows = 3;

    private static readonly Typeface Mono = new(new FontFamily("Space Mono,Consolas,monospace"));

    private byte[] _data = [];
    private int _bytesPerLine = 16;
    private int _bytesPerGroup = 8;
    private bool _showAscii = true;
    private HexAddressBase _addressBase = HexAddressBase.Hexadecimal;

    private double _charWidth;
    private double _lineHeight;
    private double _textOffsetY;
    private double[] _byteX = [];
    private double _hexWidth;

    private int _topRow;
    private double _horizontalOffset;

    private int _caret = -1;
    private int _anchor = -1;
    private bool _dragging;

    public HexCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        ContextMenu = BuildContextMenu();
        SizeChanged += (_, _) => RaiseViewportChanged();
    }

    /// <summary>Raised when row count, viewport size or scroll position changes.</summary>
    public event EventHandler? ViewportChanged;

    /// <summary>Raised when the caret byte changes (drives the data inspector).</summary>
    public event EventHandler? CaretMoved;

    public int CaretOffset => _caret;

    public int SelectionStart { get; private set; } = -1;

    /// <summary>Exclusive end of the byte range.</summary>
    public int SelectionEnd { get; private set; } = -1;

    public bool HasSelection => SelectionStart >= 0 && SelectionEnd > SelectionStart;

    public int SelectionLength => HasSelection ? SelectionEnd - SelectionStart : 0;

    public int RowCount => _data.Length == 0 ? 0 : (_data.Length + _bytesPerLine - 1) / _bytesPerLine;

    public int VisibleRowCount => _lineHeight <= 0
        ? 1
        : Math.Max(1, (int)Math.Floor((Bounds.Height - Padding * 2) / _lineHeight));

    public int BytesPerLine
    {
        get => _bytesPerLine;
        set
        {
            var clamped = Math.Clamp(value, 8, 64);
            if (clamped == _bytesPerLine)
            {
                return;
            }
            _bytesPerLine = clamped;
            EnsureMetrics();
            RebuildByteOffsets();
            _topRow = Math.Clamp(_topRow, 0, Math.Max(0, RowCount - VisibleRowCount));
            _horizontalOffset = 0;
            InvalidateVisual();
            RaiseViewportChanged();
        }
    }

    public int BytesPerGroup
    {
        get => _bytesPerGroup;
        set
        {
            var clamped = Math.Clamp(value, 1, _bytesPerLine);
            if (clamped == _bytesPerGroup)
            {
                return;
            }
            _bytesPerGroup = clamped;
            RebuildByteOffsets();
            InvalidateVisual();
        }
    }

    public bool ShowAscii
    {
        get => _showAscii;
        set
        {
            if (value == _showAscii)
            {
                return;
            }
            _showAscii = value;
            _horizontalOffset = 0;
            InvalidateVisual();
            RaiseViewportChanged();
        }
    }

    public HexAddressBase AddressBase
    {
        get => _addressBase;
        set
        {
            if (value == _addressBase)
            {
                return;
            }
            _addressBase = value;
            _horizontalOffset = 0;
            InvalidateVisual();
            RaiseViewportChanged();
        }
    }

    public int TopRow
    {
        get => _topRow;
        set
        {
            var clamped = Math.Clamp(value, 0, Math.Max(0, RowCount - VisibleRowCount));
            if (clamped == _topRow)
            {
                return;
            }
            _topRow = clamped;
            InvalidateVisual();
            RaiseViewportChanged();
        }
    }

    public double HorizontalOffset
    {
        get => _horizontalOffset;
        set
        {
            var clamped = Math.Clamp(value, 0, Math.Max(0, ContentWidth - ViewportWidth));
            if (Math.Abs(clamped - _horizontalOffset) < 0.5)
            {
                return;
            }
            _horizontalOffset = clamped;
            InvalidateVisual();
            RaiseViewportChanged();
        }
    }

    public double ViewportWidth => Math.Max(0, Bounds.Width - Padding * 2);

    public double ContentWidth
    {
        get
        {
            EnsureMetrics();
            return AsciiStartX + (_showAscii ? _bytesPerLine * _charWidth : 0) + Padding;
        }
    }

    public int ByteLength => _data.Length;

    private int AddressChars => _addressBase switch
    {
        HexAddressBase.Decimal => 10,
        HexAddressBase.Octal => 11,
        _ => 8,
    };

    private double HexStartX
    {
        get
        {
            EnsureMetrics();
            return Padding + AddressChars * _charWidth + _charWidth * 2;
        }
    }

    private double AsciiStartX
    {
        get
        {
            EnsureMetrics();
            return HexStartX + _hexWidth + _charWidth * 2;
        }
    }

    public void SetData(byte[]? data)
    {
        _data = data ?? [];
        _topRow = 0;
        _horizontalOffset = 0;
        _caret = _data.Length > 0 ? 0 : -1;
        _anchor = _data.Length > 0 ? 0 : -1;
        SelectionStart = -1;
        SelectionEnd = -1;
        EnsureMetrics();
        RebuildByteOffsets();
        InvalidateVisual();
        RaiseViewportChanged();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _data = [];
        _caret = -1;
        _anchor = -1;
        SelectionStart = -1;
        SelectionEnd = -1;
        _topRow = 0;
        _horizontalOffset = 0;
        InvalidateVisual();
        RaiseViewportChanged();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves the caret to <paramref name="offset"/>, extending the selection when asked.</summary>
    public void SetCaret(int offset, bool extend = false)
    {
        if (_data.Length == 0)
        {
            return;
        }
        var target = Math.Clamp(offset, 0, _data.Length - 1);
        if (extend)
        {
            if (_anchor < 0)
            {
                _anchor = _caret < 0 ? target : _caret;
            }
            _caret = target;
            UpdateSelection();
        }
        else
        {
            _caret = target;
            _anchor = target;
            SelectionStart = -1;
            SelectionEnd = -1;
        }
        ScrollCaretIntoView();
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAll()
    {
        if (_data.Length == 0)
        {
            return;
        }
        _anchor = 0;
        _caret = _data.Length - 1;
        UpdateSelection();
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void SelectRow(int offset)
    {
        if (_data.Length == 0)
        {
            return;
        }
        var row = Math.Clamp(offset, 0, _data.Length - 1) / _bytesPerLine;
        _anchor = row * _bytesPerLine;
        _caret = Math.Min(_data.Length - 1, _anchor + _bytesPerLine - 1);
        UpdateSelection();
        InvalidateVisual();
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies the selection as "AA BB CC" rows, or as ASCII text.</summary>
    public async Task CopySelectionAsync(bool ascii)
    {
        if (!HasSelection)
        {
            return;
        }
        var text = ascii ? BuildAsciiSelection() : BuildHexSelection();
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    /// <summary>Scrolls to an offset and places the caret there.</summary>
    public void GoToOffset(int offset) => SetCaret(offset);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureMetrics();

        context.FillRectangle(ThemeBrushes.HexBackground, new Rect(Bounds.Size));

        if (_data.Length == 0)
        {
            var empty = new FormattedText(
                "0 bytes",
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Mono,
                Size,
                ThemeBrushes.TextSecondary);
            context.DrawText(empty, new Point(
                (Bounds.Width - empty.Width) / 2,
                (Bounds.Height - empty.Height) / 2));
            return;
        }

        var addressBrush = ThemeBrushes.HexAddress;
        var hexBrush = ThemeBrushes.HexText;
        var asciiBrush = ThemeBrushes.HexAscii;
        var selectionBackground = ThemeBrushes.HexSelectionBackground;
        var selectionForeground = ThemeBrushes.HexSelectionForeground;
        var alternateRow = ThemeBrushes.HexAlternateRow;

        var lastRow = Math.Min(RowCount, _topRow + VisibleRowCount);
        for (var row = _topRow; row < lastRow; row++)
        {
            var y = Padding + (row - _topRow) * _lineHeight;
            var rowStart = row * _bytesPerLine;
            var count = Math.Min(_bytesPerLine, _data.Length - rowStart);

            if ((row & 1) == 1)
            {
                context.FillRectangle(alternateRow, new Rect(0, y, Bounds.Width, _lineHeight));
            }

            DrawText(context, FormatOffset(rowStart), Padding - _horizontalOffset, y, addressBrush);

            var hexX = HexStartX - _horizontalOffset;
            var index = 0;
            while (index < count)
            {
                var selected = IsSelected(rowStart + index);
                var end = index + 1;
                while (end < count && IsSelected(rowStart + end) == selected)
                {
                    end++;
                }

                var text = BuildHexRun(rowStart, index, end);
                var x = hexX + _byteX[index];
                var width = _byteX[end - 1] + _charWidth * 2 - _byteX[index];
                if (selected)
                {
                    context.FillRectangle(selectionBackground, new Rect(x - 1, y, width + 2, _lineHeight));
                }
                DrawText(context, text, x, y, selected ? selectionForeground : hexBrush);
                index = end;
            }

            if (_showAscii)
            {
                var asciiX = AsciiStartX - _horizontalOffset;
                var asciiIndex = 0;
                while (asciiIndex < count)
                {
                    var selected = IsSelected(rowStart + asciiIndex);
                    var end = asciiIndex + 1;
                    while (end < count && IsSelected(rowStart + end) == selected)
                    {
                        end++;
                    }

                    var text = BuildAsciiRun(rowStart, asciiIndex, end);
                    var x = asciiX + asciiIndex * _charWidth;
                    var width = (end - asciiIndex) * _charWidth;
                    if (selected)
                    {
                        context.FillRectangle(selectionBackground, new Rect(x - 1, y, width + 2, _lineHeight));
                    }
                    DrawText(context, text, x, y, selected ? selectionForeground : asciiBrush);
                    asciiIndex = end;
                }
            }
        }

        DrawCaret(context);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureMetrics();
        RebuildByteOffsets();
        var width = double.IsInfinity(availableSize.Width) ? ContentWidth : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height)
            ? _lineHeight * 10
            : availableSize.Height;
        return new Size(width, height);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed || !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        var offset = OffsetAt(point.Position);
        if (offset < 0)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            SelectRow(offset);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _caret >= 0)
        {
            SetCaret(offset, extend: true);
        }
        else
        {
            SetCaret(offset);
        }

        _dragging = true;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || !ReferenceEquals(e.Pointer.Captured, this))
        {
            return;
        }
        var offset = OffsetAt(e.GetPosition(this));
        if (offset >= 0)
        {
            SetCaret(offset, extend: true);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var steps = e.Delta.Y > 0 ? -WheelRows : WheelRows;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            HorizontalOffset -= steps * _charWidth * 3;
        }
        else
        {
            TopRow += steps;
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_data.Length == 0 || _caret < 0)
        {
            return;
        }

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.A when control:
                SelectAll();
                e.Handled = true;
                break;
            case Key.C when control:
                _ = CopySelectionAsync(shift);
                e.Handled = true;
                break;
            case Key.Left:
                MoveCaret(-1, shift);
                e.Handled = true;
                break;
            case Key.Right:
                MoveCaret(1, shift);
                e.Handled = true;
                break;
            case Key.Up:
                MoveCaret(-_bytesPerLine, shift);
                e.Handled = true;
                break;
            case Key.Down:
                MoveCaret(_bytesPerLine, shift);
                e.Handled = true;
                break;
            case Key.PageUp:
                MoveCaret(-VisibleRowCount * _bytesPerLine, shift);
                e.Handled = true;
                break;
            case Key.PageDown:
                MoveCaret(VisibleRowCount * _bytesPerLine, shift);
                e.Handled = true;
                break;
            case Key.Home:
                MoveCaret(-(_caret % _bytesPerLine), shift);
                e.Handled = true;
                break;
            case Key.End:
                MoveCaret(_bytesPerLine - 1 - (_caret % _bytesPerLine), shift);
                e.Handled = true;
                break;
        }
    }

    private void MoveCaret(int delta, bool extend)
    {
        var target = Math.Clamp(_caret + delta, 0, _data.Length - 1);
        SetCaret(target, extend);
    }

    private void UpdateSelection()
    {
        if (_anchor < 0 || _caret < 0)
        {
            SelectionStart = -1;
            SelectionEnd = -1;
            return;
        }
        SelectionStart = Math.Min(_anchor, _caret);
        SelectionEnd = Math.Max(_anchor, _caret) + 1;
    }

    private bool IsSelected(int offset) =>
        SelectionStart >= 0 && offset >= SelectionStart && offset < SelectionEnd;

    private void ScrollCaretIntoView()
    {
        if (_caret < 0)
        {
            return;
        }
        var row = _caret / _bytesPerLine;
        if (row < _topRow)
        {
            TopRow = row;
        }
        else if (row >= _topRow + VisibleRowCount)
        {
            TopRow = row - VisibleRowCount + 1;
        }

        var column = _caret % _bytesPerLine;
        if (column < _byteX.Length)
        {
            var x = HexStartX + _byteX[column];
            if (x < _horizontalOffset + Padding)
            {
                HorizontalOffset = Math.Max(0, x - Padding);
            }
            else if (x > _horizontalOffset + ViewportWidth)
            {
                HorizontalOffset = x - ViewportWidth + _charWidth * 3;
            }
        }
    }

    private int OffsetAt(Point position)
    {
        if (_data.Length == 0)
        {
            return -1;
        }

        var row = _topRow + (int)Math.Floor((position.Y - Padding) / _lineHeight);
        row = Math.Clamp(row, 0, RowCount - 1);
        var rowStart = row * _bytesPerLine;
        var count = Math.Min(_bytesPerLine, _data.Length - rowStart);

        var x = position.X + _horizontalOffset;
        var asciiX = AsciiStartX;
        if (_showAscii && x >= asciiX)
        {
            var column = (int)Math.Floor((x - asciiX) / _charWidth);
            return rowStart + Math.Clamp(column, 0, count - 1);
        }

        var hexX = HexStartX;
        if (x >= hexX)
        {
            var best = 0;
            var bestDistance = double.MaxValue;
            for (var i = 0; i < count; i++)
            {
                var cx = hexX + _byteX[i] + _charWidth;
                var distance = Math.Abs(cx - x);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            return rowStart + best;
        }

        return rowStart;
    }

    private void DrawCaret(DrawingContext context)
    {
        if (_caret < 0 || _caret >= _data.Length)
        {
            return;
        }
        var row = _caret / _bytesPerLine;
        if (row < _topRow || row >= _topRow + VisibleRowCount)
        {
            return;
        }

        var y = Padding + (row - _topRow) * _lineHeight;
        var column = _caret % _bytesPerLine;
        if (column >= _byteX.Length)
        {
            return;
        }

        var pen = new Pen(ThemeBrushes.Primary, 1);
        var x = HexStartX + _byteX[column] - _horizontalOffset;
        context.DrawRectangle(null, pen, new Rect(x - 1, y, _charWidth * 2 + 2, _lineHeight));

        if (_showAscii)
        {
            var asciiX = AsciiStartX - _horizontalOffset + column * _charWidth;
            context.DrawRectangle(null, pen, new Rect(asciiX, y, _charWidth, _lineHeight));
        }
    }

    private void DrawText(DrawingContext context, string text, double x, double y, IBrush brush)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Mono,
            Size,
            brush);
        // A fixed baseline offset keeps hex and ASCII cells on the same line;
        // FormattedText.Height varies with the glyphs ("...." is shorter than
        // "Ag") and centring per run made the ASCII column drift downwards.
        context.DrawText(formatted, new Point(x, y + _textOffsetY));
    }

    private string BuildHexRun(int rowStart, int start, int end)
    {
        var builder = new StringBuilder((end - start) * 3);
        for (var i = start; i < end; i++)
        {
            if (i > start && i % _bytesPerGroup == 0)
            {
                builder.Append(' ');
            }
            builder.Append(_data[rowStart + i].ToString("x2", CultureInfo.InvariantCulture));
            if (i < end - 1)
            {
                builder.Append(' ');
            }
        }
        return builder.ToString();
    }

    private string BuildAsciiRun(int rowStart, int start, int end)
    {
        var builder = new StringBuilder(end - start);
        for (var i = start; i < end; i++)
        {
            var value = _data[rowStart + i];
            builder.Append(value is >= 32 and < 127 ? (char)value : '.');
        }
        return builder.ToString();
    }

    private string BuildHexSelection()
    {
        var builder = new StringBuilder();
        var start = SelectionStart;
        var end = SelectionEnd;
        var row = start / _bytesPerLine;
        while (start < end)
        {
            var rowEnd = Math.Min(end, (row + 1) * _bytesPerLine);
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }
            for (var i = start; i < rowEnd; i++)
            {
                if (i > start)
                {
                    builder.Append(' ');
                }
                builder.Append(_data[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            start = rowEnd;
            row++;
        }
        return builder.ToString();
    }

    private string BuildAsciiSelection()
    {
        var builder = new StringBuilder();
        var start = SelectionStart;
        var end = SelectionEnd;
        var row = start / _bytesPerLine;
        while (start < end)
        {
            var rowEnd = Math.Min(end, (row + 1) * _bytesPerLine);
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }
            for (var i = start; i < rowEnd; i++)
            {
                var value = _data[i];
                builder.Append(value is >= 32 and < 127 ? (char)value : '.');
            }
            start = rowEnd;
            row++;
        }
        return builder.ToString();
    }

    private string FormatOffset(int offset) => _addressBase switch
    {
        HexAddressBase.Decimal => offset.ToString(CultureInfo.InvariantCulture).PadLeft(AddressChars),
        HexAddressBase.Octal => Convert.ToString(offset, 8).PadLeft(AddressChars),
        _ => offset.ToString("x8", CultureInfo.InvariantCulture),
    };

    private void EnsureMetrics()
    {
        if (_charWidth > 0 && _lineHeight > 0)
        {
            return;
        }
        var probe = new FormattedText(
            "0000000000",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Mono,
            Size,
            Brushes.Black);
        _charWidth = Math.Max(1, probe.Width / 10.0);

        // "Ag" has both an ascender and a descender, so its height is the full
        // line box used for the shared baseline offset.
        var lineProbe = new FormattedText(
            "Ag",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Mono,
            Size,
            Brushes.Black);
        _lineHeight = Math.Max(1, Math.Ceiling(lineProbe.Height + 3));
        _textOffsetY = Math.Round((_lineHeight - lineProbe.Height) / 2);
        RebuildByteOffsets();
    }

    private void RebuildByteOffsets()
    {
        if (_charWidth <= 0)
        {
            return;
        }
        if (_byteX.Length != _bytesPerLine)
        {
            _byteX = new double[_bytesPerLine];
        }
        var x = 0.0;
        for (var i = 0; i < _bytesPerLine; i++)
        {
            if (i > 0 && i % _bytesPerGroup == 0)
            {
                x += _charWidth;
            }
            _byteX[i] = x;
            x += _charWidth * 3;
        }
        _hexWidth = x;
    }

    private void RaiseViewportChanged() => ViewportChanged?.Invoke(this, EventArgs.Empty);

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        var copyHex = new MenuItem { Header = "Copy as Hex" };
        copyHex.Click += async (_, _) => await CopySelectionAsync(ascii: false);
        menu.Items.Add(copyHex);

        var copyAscii = new MenuItem { Header = "Copy as ASCII" };
        copyAscii.Click += async (_, _) => await CopySelectionAsync(ascii: true);
        menu.Items.Add(copyAscii);

        menu.Items.Add(new Separator());

        var selectAll = new MenuItem { Header = "Select All" };
        selectAll.Click += (_, _) => SelectAll();
        menu.Items.Add(selectAll);

        menu.Items.Add(new Separator());

        var goTo = new MenuItem { Header = "Go to Address..." };
        goTo.Click += async (_, _) => await PromptGoToAddressAsync();
        menu.Items.Add(goTo);

        return menu;
    }

    private async Task PromptGoToAddressAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var text = await MessageDialog.PromptAsync(
            owner,
            "Go to Address",
            "Byte offset (hex with 0x prefix, or decimal):",
            "0x0");
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (TryParseAddress(text, out var offset) && _data.Length > 0)
        {
            GoToOffset(Math.Clamp(offset, 0, _data.Length - 1));
            return;
        }

        await MessageDialog.ShowAsync(owner, "Go to Address", $"Invalid address: {text}");
    }

    private static bool TryParseAddress(string text, out int offset)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(
                trimmed[2..],
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out offset);
        }
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset);
    }
}
