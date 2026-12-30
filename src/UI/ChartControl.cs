using System.Drawing.Drawing2D;
using SizeLS.Model;
using SizeLS.Scan;
using SizeLS.Util;

namespace SizeLS.UI;

public enum ChartMode { Bar, Pie, Treemap, ByType }

/// <summary>
/// One hand-drawn control, four pictures of the same folder. The window uses the map and
/// the types; `-shot` draws all four to a file.
/// </summary>
public sealed class ChartControl : Painted
{
    const int Most = 60;

    readonly record struct Item(FsNode? Node, string Label, long Size);   // Node null = "the rest"

    FsNode? _node;
    List<FsNode>? _types;
    List<Item> _items = new();
    readonly List<(RectangleF box, Item item)> _drawn = new();   // what is where, outer blocks before inner ones
    ChartMode _mode = ChartMode.Treemap;
    int _hover = -1, _scroll;
    int _w = 800, _h = 600;

    /// <summary>A folder or file on the map, or a file-type row, was clicked.</summary>
    public event Action<FsNode>? Picked;
    /// <summary>The mouse is over this item (null = over nothing).</summary>
    public event Action<string?>? Hovered;
    public event Action<MouseButtons>? SideButton;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ChartMode Mode
    {
        get => _mode;
        set { _mode = value; _scroll = 0; BuildSeries(); }
    }

    public void Show(FsNode? node)
    {
        if (node != _node) _scroll = 0;
        _node = node;
        _types = null;
        BuildSeries();
    }

    /// <summary>Rows from the "by type" report. Counting them can take a moment on a whole
    /// drive, so the window does it in the background and hands the result over.</summary>
    public void SetTypes(List<FsNode> types) { _types = types; BuildSeries(); }

    void BuildSeries()
    {
        _items = new();
        _drawn.Clear();
        _hover = -1;
        if (_mode == ChartMode.ByType)
        {
            if (_types is not null)
                foreach (var t in _types) _items.Add(new Item(t, t.Name, t.Size));
        }
        else if (_node is not null) _items = ItemsOf(_node);
        Invalidate();
    }

    static List<Item> ItemsOf(FsNode folder)
    {
        var items = new List<Item>();
        if (folder.Children is not { } kids) return items;
        var ordered = kids.Where(k => k.Size > 0).OrderByDescending(k => k.Size).ToList();
        foreach (var k in ordered.Take(Most)) items.Add(new Item(k, k.Name, k.Size));
        // Without this the picture would claim the biggest 60 are everything.
        if (ordered.Count > Most)
        {
            var rest = new Item(null, $"{Format.Count(ordered.Count - Most)} smaller items", ordered.Skip(Most).Sum(k => k.Size));
            int at = items.FindIndex(i => i.Size < rest.Size);   // blocks only come out square when sorted
            items.Insert(at < 0 ? items.Count : at, rest);
        }
        return items;
    }

    protected override void OnPaint(PaintEventArgs e) => Render(e.Graphics, Width, Height);

    /// <summary>
    /// All drawing goes through here with the size passed in, so `-shot` can draw to a
    /// file with no window at all.
    /// </summary>
    public void Render(Graphics g, int w, int h)
    {
        _w = w; _h = h;
        g.Clear(T.Window);
        _drawn.Clear();
        if (_items.Count == 0)
        {
            string why = _node is null ? "" : _mode == ChartMode.ByType && _types is null ? "Counting file types…" : "Nothing in here takes up space.";
            TextRenderer.DrawText(g, why, Font, new Rectangle(S(16), S(8), w - S(32), S(24)), T.Dim, Left);
            return;
        }
        switch (_mode)
        {
            case ChartMode.Pie: DrawPie(g); break;
            case ChartMode.Treemap: DrawMap(g, _items, new RectangleF(S(16), S(4), Math.Max(1, _w - S(32)), Math.Max(1, _h - S(20))), 0); break;
            default: DrawBars(g); break;
        }
    }

    // ---- bars ----

    int RowH => S(30);

    void DrawBars(Graphics g)
    {
        long max = Math.Max(1, _items.Max(i => i.Size));
        long total = Math.Max(1, _node?.Size ?? _items.Sum(i => i.Size));
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _items.Count - Math.Max(1, _h / RowH)));

        int nameW = Math.Clamp(_w / 4, S(110), S(260)), numbersW = S(270);
        int barX = S(16) + nameW + S(12), barW = Math.Max(S(40), _w - barX - numbersW - S(16));
        for (int i = 0; i < _items.Count; i++)
        {
            int y = (i - _scroll) * RowH;
            var row = new Rectangle(0, y, _w, RowH);
            _drawn.Add((row, _items[i]));
            if (y < 0 || y >= _h) continue;
            var it = _items[i];
            if (i == _hover) Fill(g, T.Hover, row);
            TextRenderer.DrawText(g, it.Label, Font, new Rectangle(S(16), y, nameW, RowH), T.Text, Left);
            var bar = new Rectangle(barX, y + (RowH - S(8)) / 2, barW, S(8));
            Fill(g, T.Track, bar);
            Fill(g, T.Accent, bar with { Width = Math.Max(1, (int)(barW * (double)it.Size / max)) });
            int x = bar.Right + S(8);
            TextRenderer.DrawText(g, Format.Size(it.Size), Font, new Rectangle(x, y, S(80), RowH), T.Text, Right);
            TextRenderer.DrawText(g, Format.Percent(Math.Round(it.Size * 100d / total, 1)), Font, new Rectangle(x + S(80), y, S(62), RowH), T.Dim, Right);
            if (it.Node is { FileCount: > 0 } n)
                TextRenderer.DrawText(g, Format.Count(n.FileCount) + (n.FileCount == 1 ? " file" : " files"), Font, new Rectangle(x + S(142), y, S(120), RowH), T.Dim, Right);
        }
    }

    // ---- ring (only in -shot) ----

    /// <summary>One hue, from strong to faint, so size order is readable without a rainbow.</summary>
    Color Shade(int i, int count) => Theme.Mix(T.Accent, T.Window, count <= 1 ? 0 : 0.78 * i / (count - 1));

    void DrawPie(Graphics g)
    {
        long total = Math.Max(1, _items.Sum(i => i.Size));
        int d = Math.Max(S(40), Math.Min(_h - S(32), _w / 2));
        var box = new Rectangle(S(16), (_h - d) / 2, d, d);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float angle = -90f;
        using var gap = new Pen(T.Window, S(2));
        for (int i = 0; i < _items.Count; i++)
        {
            float sweep = (float)(_items[i].Size * 360d / total);
            using var b = new SolidBrush(Shade(i, _items.Count));
            if (sweep > 0.05f) { g.FillPie(b, box, angle, sweep); g.DrawPie(gap, box, angle, sweep); }
            angle += sweep;
        }
        using (var hole = new SolidBrush(T.Window)) g.FillEllipse(hole, Rectangle.Inflate(box, -d / 4, -d / 4));
        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, Format.Size(total), Font, box, T.Text, Middle);

        int x = box.Right + S(24), y = S(16);
        for (int i = 0; i < _items.Count && y < _h - S(24); i++, y += S(22))
        {
            Fill(g, Shade(i, _items.Count), new Rectangle(x, y + S(6), S(10), S(10)));
            int room = _w - x - S(36);
            TextRenderer.DrawText(g, _items[i].Label, Font, new Rectangle(x + S(18), y, room - S(150), S(22)), T.Text, Left);
            TextRenderer.DrawText(g, $"{Format.Size(_items[i].Size)}   {Format.Percent(Math.Round(_items[i].Size * 100d / total, 1))}", Font,
                new Rectangle(x + S(18) + room - S(150), y, S(150), S(22)), T.Dim, Right);
        }
    }

    // ---- map ----

    /// <summary>A block per item, as big as its share. A folder with room to spare shows what
    /// is inside it, so one huge folder is not just one huge block.</summary>
    void DrawMap(Graphics g, List<Item> items, RectangleF rect, int depth)
    {
        double total = items.Sum(i => (double)i.Size);
        if (total <= 0) return;

        // Squarify works in PIXELS: the areas it is handed must add up to the rectangle.
        double area = (double)rect.Width * rect.Height;
        var boxes = new List<RectangleF>();
        Squarify(items.Select(i => i.Size / total * area).ToList(), rect, boxes);

        int gap = Math.Max(1, S(2));
        for (int i = 0; i < boxes.Count; i++)
        {
            var it = items[i];
            var r = Rectangle.Round(boxes[i]);
            r = new Rectangle(r.X, r.Y, r.Width - gap, r.Height - gap);
            if (r.Width <= 0 || r.Height <= 0) continue;
            int index = _drawn.Count;
            _drawn.Add((r, it));

            // Folders are green, loose files and "the rest" are grey: green means you can go in.
            var colour = it.Node is { IsDirectory: true }
                ? Theme.Mix(T.Accent, T.Window, new[] { 0.45, 0.22, 0.0 }[depth])
                : Theme.Mix(T.Track, T.Dim, 0.25);
            if (index == _hover) colour = Theme.Mix(colour, T.Text, 0.18);
            Fill(g, colour, r);

            if (r.Width < S(44) || r.Height < S(22)) continue;
            var ink = Theme.On(colour);
            var inner = Rectangle.Inflate(r, -S(7), -S(4));
            string size = Format.Size(it.Size);

            if (depth < 2 && it.Node is { IsDirectory: true } folder && r.Width > S(120) && r.Height > S(96)
                && ItemsOf(folder) is { Count: > 0 } inside)
            {
                int sizeW = Measure(size, Small);
                TextRenderer.DrawText(g, it.Label, Font, new Rectangle(inner.X, inner.Y, inner.Width - sizeW - S(8), S(20)), ink, Left);
                TextRenderer.DrawText(g, size, Small, inner with { Height = S(20) }, ink, Right);
                DrawMap(g, inside, new RectangleF(r.X + S(5), r.Y + S(28), r.Width - S(10) + gap, r.Height - S(33) + gap), depth + 1);
                continue;
            }
            TextRenderer.DrawText(g, it.Label, Font, inner with { Height = S(20) }, ink, Left);
            if (r.Height >= S(46))
                TextRenderer.DrawText(g, size, Small, new Rectangle(inner.X, inner.Y + S(19), inner.Width, S(18)), ink, Left);
        }
    }

    /// <summary>
    /// Squarified treemap: grow a strip along the short edge while adding the next
    /// cell still improves the worst aspect ratio, then cut the strip off and repeat.
    /// Naive slice-and-dice gives 20:1 slivers; this keeps cells near square.
    ///
    /// [areas] must already be in PIXELS and sum to the area of [rect].
    /// </summary>
    internal static void Squarify(List<double> areas, RectangleF rect, List<RectangleF> outRects)
    {
        int i = 0;
        while (i < areas.Count)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                // Out of room: hand what is left the last valid rectangle instead of
                // silently dropping cells.
                for (; i < areas.Count; i++) outRects.Add(rect);
                return;
            }

            double side = Math.Min(rect.Width, rect.Height);

            var row = new List<double>();
            double rowSum = 0;
            double worstBefore = double.MaxValue;

            while (i < areas.Count)
            {
                double candidate = areas[i];
                double worstAfter = Worst(row, candidate, side, rowSum + candidate);
                if (row.Count > 0 && worstAfter > worstBefore) break;
                row.Add(candidate);
                rowSum += candidate;
                worstBefore = worstAfter;
                i++;
            }

            LayoutRow(row, ref rect, outRects);
        }
    }

    static double Worst(List<double> row, double candidate, double side, double sum)
    {
        double max = candidate, min = candidate;
        foreach (var v in row) { if (v > max) max = v; if (v < min) min = v; }
        double s2 = side * side, t2 = sum * sum;
        if (s2 <= 0 || t2 <= 0 || min <= 0) return double.MaxValue;
        return Math.Max(s2 * max / t2, t2 / (s2 * min));
    }

    /// <summary>
    /// Lay [row] as a strip along the rectangle's SHORT edge, then shrink the rectangle
    /// to what is left. Thickness = rowArea / shortEdge, and each cell's run along the
    /// edge = its own area / thickness. Pairing those the wrong way round is what made
    /// the first cell 556 wide and 1318 tall inside a box 556 tall.
    /// </summary>
    static void LayoutRow(List<double> row, ref RectangleF rect, List<RectangleF> outRects)
    {
        double sum = row.Sum();
        if (sum <= 0 || row.Count == 0) return;

        if (rect.Width <= rect.Height)
        {
            // Short edge is the width: a horizontal strip across the top.
            double stripH = sum / rect.Width;
            double x = rect.X;
            foreach (var a in row)
            {
                double w = a / stripH;
                outRects.Add(new RectangleF((float)x, rect.Y, (float)w, (float)stripH));
                x += w;
            }
            rect = new RectangleF(rect.X, rect.Y + (float)stripH,
                rect.Width, Math.Max(0f, rect.Height - (float)stripH));
        }
        else
        {
            // Short edge is the height: a vertical strip down the left.
            double stripW = sum / rect.Height;
            double y = rect.Y;
            foreach (var a in row)
            {
                double h = a / stripW;
                outRects.Add(new RectangleF(rect.X, (float)y, (float)stripW, (float)h));
                y += h;
            }
            rect = new RectangleF(rect.X + (float)stripW, rect.Y,
                Math.Max(0f, rect.Width - (float)stripW), rect.Height);
        }
    }

    // ---- mouse ----

    int At(Point p) => _drawn.FindLastIndex(d => d.box.Contains(p));   // the innermost block

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int found = At(e.Location);
        if (found == _hover) return;
        _hover = found;
        bool on = found >= 0 && _drawn[found].item.Node is not null;
        Cursor = on ? Cursors.Hand : Cursors.Default;
        Hovered?.Invoke(found < 0 || _mode == ChartMode.ByType ? null : $"{_drawn[found].item.Node?.FullPath ?? _drawn[found].item.Label}, {Format.Size(_drawn[found].item.Size)}");
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hover < 0) return;
        _hover = -1;
        Hovered?.Invoke(null);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button is MouseButtons.XButton1 or MouseButtons.XButton2) SideButton?.Invoke(e.Button);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = At(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0 && _drawn[i].item.Node is { } n) Picked?.Invoke(n);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_mode is ChartMode.Treemap or ChartMode.Pie) return;
        _scroll -= Math.Sign(e.Delta) * 3;
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
}
