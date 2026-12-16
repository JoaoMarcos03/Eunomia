using System.Globalization;
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Eunomia.UI.Controls.Common.Icons;
using Eunomia.UI.Controls.Common.Theming;

namespace Eunomia.UI.Controls.Common.TreeList;

public sealed partial class TreeListControl
{
    public override void Render(DrawingContext context)
    {
        var theme = ThemeTokens.Of(ActualThemeVariant);
        var background = theme.Color("surface.content");
        var text = theme.Color("text.primary");
        var muted = theme.Color("text.muted");
        var header = theme.Color("surface.header");
        var line = theme.Color("grid.line");
        var accent = theme.Color("accent");
        var focusedBack = IsKeyboardFocusWithin ? theme.Color("selection.focus") : theme.Color("selection.inactive");
        var focusedText = IsKeyboardFocusWithin ? theme.Color("selection.focus.text") : text;
        _barBrush = new SolidColorBrush(theme.Color("tree.sizebar"));
        _highlightBrush = new SolidColorBrush(theme.Color("list.highlight"));
        context.FillRectangle(new SolidColorBrush(background), new Rect(Bounds.Size));

        var top = ShowHeader ? HeaderHeight : 0;
        var rows = Math.Min(_visible.Count - _topRow, ViewportRows + 1);
        using (context.PushClip(new Rect(0, top, Bounds.Width, Math.Max(0, Bounds.Height - top))))
        {
            for (var r = 0; r < rows; r++)
            {
                var node = _visible[_topRow + r];
                var y = RowTop(r);
                var rowRect = new Rect(0, y, Bounds.Width, RowHeight);
                var isFocused = ReferenceEquals(node, _focused);
                Color rowText;
                if (isFocused)
                {
                    context.FillRectangle(new SolidColorBrush(focusedBack), rowRect);
                    rowText = focusedText;
                }
                else if (MultiSelect && _selected.Contains(node))
                {
                    // Selected without focus: the unfocused selection colour (section 5.7).
                    context.FillRectangle(new SolidColorBrush(theme.Color("selection.row")), rowRect);
                    rowText = text;
                }
                else if (node.Background is { } rgb)
                {
                    // Session colour: a soft tint (the bar with the full colour is drawn next).
                    context.FillRectangle(new SolidColorBrush(Color.FromUInt32(ColorMath.SessionTint(rgb, background.ToUInt32()))), rowRect);
                    rowText = text;
                }
                else
                {
                    rowText = node.Muted ? muted : text;
                }
                if (node.Background is { } session)
                {
                    context.FillRectangle(new SolidColorBrush(Color.FromUInt32(session | 0xFF000000)), new Rect(0, y, 3, RowHeight));
                }
                if (ReferenceEquals(node, _dropTarget))
                {
                    context.DrawRectangle(new Pen(new SolidColorBrush(accent), 2), rowRect.Deflate(1));
                }
                DrawRow(context, node, y, rowText, line);
            }
            if (_dropOnRoot && _dragNode is not null)
            {
                context.DrawRectangle(new Pen(new SolidColorBrush(accent), 2), new Rect(1, top + 1, Bounds.Width - 2, Bounds.Height - top - 2));
            }
        }
        if (ShowHeader)
        {
            DrawHeader(context, header, text, line);
        }
    }

    private void DrawRow(DrawingContext context, TreeListNode node, double y, Color textColor, Color lineColor)
    {
        var x = -_scrollX;
        var first = true;
        for (var c = 0; c < Columns.Count; c++)
        {
            var column = Columns[c];
            if (!column.Visible)
            {
                continue;
            }
            var cell = new Rect(x, y, column.Width, RowHeight);
            if (node.Highlighted?.Contains(c) == true && !ReferenceEquals(node, _focused))
            {
                context.FillRectangle(_highlightBrush, cell);
            }
            if (ShowBars && node.Bars is { } bars && bars.TryGetValue(c, out var fraction) && fraction > 0)
            {
                var bar = new Rect(x + 1, y + 3, Math.Max(1, (column.Width - 2) * Math.Clamp(fraction, 0, 1)), RowHeight - 6);
                context.FillRectangle(_barBrush, bar);
            }
            var textLeft = x + CellPadding;
            if (first)
            {
                var indent = node.Depth * Indent;
                var glyphLeft = x + indent + 2;
                if (node.Children.Count > 0)
                {
                    DrawExpander(context, new Point(glyphLeft + 6, y + (RowHeight / 2)), node.IsExpanded, textColor);
                }
                textLeft = glyphLeft + 14;
                if (IconFactory.Get(node.Icon) is { } icon)
                {
                    context.DrawImage(icon, new Rect(textLeft, y + ((RowHeight - 16) / 2), 16, 16));
                    textLeft += 19;
                }
                first = false;
            }
            var value = node[c];
            if (value.Length > 0 && !(ReferenceEquals(node, _editing) && c == 0))
            {
                var available = Math.Max(1, cell.Right - CellPadding - textLeft);
                var formatted = Text(value, node.Bold && c == 0, textColor);
                formatted.MaxTextWidth = available;
                formatted.MaxLineCount = 1;
                formatted.Trimming = TextTrimming.CharacterEllipsis;
                var left = column.Alignment == TextAlignment.Right ? Math.Max(textLeft, cell.Right - CellPadding - formatted.WidthIncludingTrailingWhitespace) : textLeft;
                context.DrawText(formatted, new Point(left, y + ((RowHeight - formatted.Height) / 2)));
            }
            x += column.Width;
        }
    }

    private void DrawHeader(DrawingContext context, Color background, Color text, Color line)
    {
        context.FillRectangle(new SolidColorBrush(background), new Rect(0, 0, Bounds.Width, HeaderHeight));
        var pen = new Pen(new SolidColorBrush(line), 1);
        context.DrawLine(pen, new Point(0, HeaderHeight - 0.5), new Point(Bounds.Width, HeaderHeight - 0.5));
        var x = -_scrollX;
        for (var c = 0; c < Columns.Count; c++)
        {
            var column = Columns[c];
            if (!column.Visible)
            {
                continue;
            }
            var caption = column.Header + (c == _sortColumn ? (_sortDescending ? " ▼" : " ▲") : string.Empty);
            var formatted = Text(caption, false, text);
            formatted.MaxTextWidth = Math.Max(1, column.Width - (2 * CellPadding));
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
            var left = column.Alignment == TextAlignment.Right ? x + column.Width - CellPadding - formatted.WidthIncludingTrailingWhitespace : x + CellPadding;
            context.DrawText(formatted, new Point(left, (HeaderHeight - formatted.Height) / 2));
            x += column.Width;
            context.DrawLine(pen, new Point(x - 0.5, 3), new Point(x - 0.5, HeaderHeight - 3));
        }
    }

    /// <summary>Expand arrow: "›" closed, "⌄" open (like the database tree).</summary>
    private static void DrawExpander(DrawingContext context, Point center, bool expanded, Color color)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, color.R, color.G, color.B)), 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var cx = Math.Round(center.X);
        var cy = Math.Round(center.Y);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            if (expanded)
            {
                g.BeginFigure(new Point(cx - 3.5, cy - 1.5), false);
                g.LineTo(new Point(cx, cy + 2));
                g.LineTo(new Point(cx + 3.5, cy - 1.5));
            }
            else
            {
                g.BeginFigure(new Point(cx - 1.5, cy - 3.5), false);
                g.LineTo(new Point(cx + 2, cy));
                g.LineTo(new Point(cx - 1.5, cy + 3.5));
            }
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }

    private FormattedText Text(string value, bool bold, Color color)
    {
        var key = (value, bold, (uint)color.ToUInt32());
        if (_textCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        if (_textCache.Count > 4000)
        {
            _textCache.Clear();
        }
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), 12, new SolidColorBrush(color));
        _textCache[key] = text;
        return text;
    }

    /// <summary>Black or white text depending on the luminance of the background colour (session colours).</summary>
    public static Color ContrastText(uint rgb)
    {
        var r = (rgb >> 16) & 0xFF;
        var g = (rgb >> 8) & 0xFF;
        var b = rgb & 0xFF;
        return (0.299 * r) + (0.587 * g) + (0.114 * b) > 150 ? Colors.Black : Colors.White;
    }

    private double RowTop(int visibleIndex) => (ShowHeader ? HeaderHeight : 0) + (visibleIndex * RowHeight);

    private double FirstVisibleColumnWidth() => Columns.FirstOrDefault(c => c.Visible)?.Width ?? Bounds.Width;

    private double NameColumnTextLeft(TreeListNode node) =>
        (node.Depth * Indent) + 2 + 14 + (IconFactory.Get(node.Icon) is null ? 0 : 19);
}
