using SizeLS.Model;
using SizeLS.Util;

namespace SizeLS.UI;

public enum Col { Name, Size, Share, Files, Folders, Modified, Created, Accessed, Type, Attributes, Note, Path }

/// <summary>
/// The list. Folders open in place (arrow, or Right on the keyboard) or can be entered
/// (double-click, or Enter), so this is the tree and the details list in one.
///
/// Drawn by hand and only for the rows on screen, so a million rows cost the same as ten.
/// It never changes the scanned tree: rows are its own list, pointing at the nodes.
/// </summary>
public sealed class SizeList : Painted
{
    readonly record struct Row(FsNode Node, int Depth);

    static readonly Col[] Always = { Col.Name, Col.Size };
    static readonly Col[] Default = { Col.Name, Col.Size, Col.Share, Col.Files, Col.Modified };

    List<FsNode> _source = new();
    List<Row> _rows = new();
    readonly HashSet<FsNode> _open = new();
    readonly HashSet<FsNode> _selected = new();
    readonly HashSet<Col> _wanted = new(Default);
    readonly HashSet<Col> _extra = new();
    bool _flat;                 // search results and reports: no opening in place, location shown
    long _total = 1;
    Col? _sort = Col.Size;      // null = the order the rows came in
    bool _ascending;
    SizeUnit _unit = SizeUnit.Auto;

    int _focus = -1, _anchor = -1, _hover = -1, _top;
    Col? _hoverHeader;
    int _dragFrom = -1, _dragTop;

    public event Action<FsNode>? Opened;
    public event Action<MouseButtons>? SideButton;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyText { get; set; } = "";

    /// <summary>Is this path marked as "what if it was gone"?</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<FsNode, bool> IsMarked { get; set; } = _ => false;

    public SizeList()
    {
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Folders and files";
    }

    // ------------------------------------------------------------------ content

    /// <summary>What is directly inside a folder. Folders already opened stay open.</summary>
    public void ShowFolder(FsNode? folder)
    {
        _source = folder?.Children is null ? new() : new(folder.Children);
        _total = Math.Max(1, folder?.Size ?? 1);
        _extra.Clear();
        if (_flat) { _flat = false; _sort = Col.Size; _ascending = false; }
        Rebuild(keepPlace: false);
    }

    /// <summary>Rows from anywhere, in the order given until a column is clicked.</summary>
    public void ShowRows(IEnumerable<FsNode> rows, long total, params Col[] extra)
    {
        _source = new(rows);
        _total = Math.Max(1, total);
        _flat = true;
        _sort = null;
        _extra.Clear();
        _extra.UnionWith(extra);
        Rebuild(keepPlace: false);
    }

    public IReadOnlyList<FsNode> Rows => _rows.ConvertAll(r => r.Node);
    public int Count => _rows.Count;

    /// <summary>The nodes changed (rescan, delete): draw them again without jumping to the top.</summary>
    public void Reload(FsNode? folder)
    {
        if (!_flat && folder is not null)
        {
            _source = folder.Children is null ? new() : new(folder.Children);
            _total = Math.Max(1, folder.Size);
        }
        Rebuild(keepPlace: true);
    }

    public void Drop(FsNode gone)
    {
        _source.Remove(gone);
        _selected.Remove(gone);
        _open.Remove(gone);
    }

    public void SetUnit(SizeUnit u) { _unit = u; Invalidate(); }

    public bool HasColumn(Col c) => _wanted.Contains(c);

    public void ToggleColumn(Col c)
    {
        if (Always.Contains(c)) return;
        if (!_wanted.Remove(c)) _wanted.Add(c);
        Invalidate();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string SavedColumns
    {
        get => string.Join(",", _wanted.OrderBy(c => c));
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            _wanted.Clear();
            _wanted.UnionWith(Always);
            foreach (var s in value.Split(','))
                if (Enum.TryParse<Col>(s, out var c)) _wanted.Add(c);
        }
    }

    void Rebuild(bool keepPlace)
    {
        var focus = _focus >= 0 && _focus < _rows.Count ? _rows[_focus].Node : null;
        var rows = new List<Row>(_source.Count);
        AddSorted(_source, 0, rows);
        _rows = rows;

        if (keepPlace)
        {
            var alive = new HashSet<FsNode>(_rows.Select(r => r.Node));
            _selected.IntersectWith(alive);
            _focus = focus is null ? -1 : _rows.FindIndex(r => r.Node == focus);
        }
        else { _selected.Clear(); _focus = -1; _top = 0; }
        _anchor = _focus;
        _hover = -1;
        ClampTop();
        Invalidate();
    }

    void AddSorted(List<FsNode> nodes, int depth, List<Row> rows)
    {
        if (depth > 0) nodes = new(nodes);
        if (_sort is { } by)
        {
            var cmp = Order(by);
            int way = _ascending ? 1 : -1;
            nodes.Sort((a, b) =>
            {
                int c = cmp(a, b) * way;
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }
        foreach (var n in nodes)
        {
            rows.Add(new Row(n, depth));
            if (!_flat && n.Children is { Count: > 0 } kids && _open.Contains(n)) AddSorted(kids, depth + 1, rows);
        }
    }

    static Comparison<FsNode> Order(Col c) => c switch
    {
        Col.Name => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        Col.Files => (a, b) => a.FileCount.CompareTo(b.FileCount),
        Col.Folders => (a, b) => a.DirCount.CompareTo(b.DirCount),
        Col.Modified => (a, b) => a.Modified.CompareTo(b.Modified),
        Col.Created => (a, b) => a.Created.CompareTo(b.Created),
        Col.Accessed => (a, b) => a.Accessed.CompareTo(b.Accessed),
        Col.Type => (a, b) => string.Compare(TypeOf(a), TypeOf(b), StringComparison.OrdinalIgnoreCase),
        Col.Attributes => (a, b) => a.Attr.CompareTo(b.Attr),
        Col.Note => (a, b) => string.Compare(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase),
        Col.Path => (a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase),
        _ => (a, b) => a.Size.CompareTo(b.Size),
    };

    public void SortBy(Col c)
    {
        if (_sort == c) _ascending = !_ascending;
        else { _sort = c; _ascending = c is Col.Name or Col.Type or Col.Note or Col.Path; }
        Rebuild(keepPlace: true);
        _top = 0;
    }

    static string TypeOf(FsNode n) => n.IsDirectory ? "folder" : Path.GetExtension(n.Name).TrimStart('.').ToLowerInvariant();

    internal string Cell(Col c, FsNode n) => c switch
    {
        Col.Name => n.Name,
        Col.Size => Format.Size(n.Size, _unit),
        Col.Share => Format.Percent(Math.Round(n.Size * 100d / _total, 1)),
        Col.Files => n.IsDirectory || n.FileCount > 0 ? Format.Count(n.FileCount) : "",
        Col.Folders => n.IsDirectory ? Format.Count(n.DirCount) : "",
        Col.Modified => Format.Time(n.Modified),
        Col.Created => Format.Time(n.Created),
        Col.Accessed => Format.Time(n.Accessed),
        Col.Type => TypeOf(n),
        Col.Attributes => n.Attr.ToString(),
        Col.Note => n.Owner,
        Col.Path => n.FullPath,
        _ => "",
    };

    // ------------------------------------------------------------------ selection

    public List<FsNode> Selection() => _rows.Where(r => _selected.Contains(r.Node)).Select(r => r.Node).ToList();

    void Select(int i, bool extend, bool toggle)
    {
        if (_rows.Count == 0) return;
        i = Math.Clamp(i, 0, _rows.Count - 1);
        if (extend && _anchor >= 0)
        {
            _selected.Clear();
            for (int k = Math.Min(i, _anchor); k <= Math.Max(i, _anchor) && k < _rows.Count; k++) _selected.Add(_rows[k].Node);
        }
        else if (toggle)
        {
            if (!_selected.Remove(_rows[i].Node)) _selected.Add(_rows[i].Node);
            _anchor = i;
        }
        else
        {
            _selected.Clear();
            _selected.Add(_rows[i].Node);
            _anchor = i;
        }
        _focus = i;
        if (i < _top) _top = i;
        else if (i >= _top + PageRows) _top = i - PageRows + 1;
        ClampTop();
        Invalidate();
    }

    internal void SelectNode(FsNode n) { int i = _rows.FindIndex(r => r.Node == n); if (i >= 0) Select(i, false, false); }

    static bool CanOpen(Row r) => r.Node.IsDirectory && r.Node.Children is { Count: > 0 };

    internal void Toggle(FsNode n)
    {
        if (!_open.Remove(n)) _open.Add(n);
        int top = _top;
        Rebuild(keepPlace: true);
        _top = top;
        ClampTop();
    }

    // ------------------------------------------------------------------ geometry

    int HeaderH => S(30);
    int RowH => S(30);
    int BarW => S(12);
    int PageRows => Math.Max(1, (Height - HeaderH) / RowH);
    void ClampTop() => _top = Math.Clamp(_top, 0, Math.Max(0, _rows.Count - PageRows));

    int WidthOf(Col c) => S(c switch
    {
        Col.Size => 88,
        Col.Share => 136,
        Col.Files or Col.Folders => 80,
        Col.Modified or Col.Created or Col.Accessed => 128,
        Col.Type => 76,
        Col.Attributes => 130,
        Col.Note => 150,
        _ => 0,
    });

    static bool IsNumber(Col c) => c is Col.Size or Col.Files or Col.Folders;

    /// <summary>Columns and where they sit. When the window is too narrow the last ones wait
    /// until there is room, so names always stay readable.</summary>
    List<(Col col, Rectangle box)> Columns()
    {
        var cols = Enum.GetValues<Col>().Where(c => _wanted.Contains(c) || _extra.Contains(c)).ToList();
        int room = Width - BarW - S(16);
        int Needed() => S(200) + cols.Sum(c => c == Col.Path ? S(200) : WidthOf(c));
        for (int i = cols.Count - 1; i >= 2 && Needed() > room; i--)
            if (!_extra.Contains(cols[i])) cols.RemoveAt(i);

        int free = room - cols.Sum(WidthOf);
        int path = cols.Contains(Col.Path) ? free / 2 : 0;
        var res = new List<(Col, Rectangle)>();
        int x = S(16);
        foreach (var c in cols)
        {
            int w = c == Col.Name ? free - path : c == Col.Path ? path : WidthOf(c);
            res.Add((c, new Rectangle(x, 0, w, RowH)));
            x += w;
        }
        return res;
    }

    int RowAt(int y)
    {
        if (y < HeaderH) return -1;
        int i = _top + (y - HeaderH) / RowH;
        return i < _rows.Count ? i : -1;
    }

    Rectangle Thumb()
    {
        int track = Height - HeaderH;
        if (_rows.Count <= PageRows || track <= 0) return Rectangle.Empty;
        int h = Math.Max(S(32), (int)((long)track * PageRows / _rows.Count));
        int y = HeaderH + (int)((long)(track - h) * _top / Math.Max(1, _rows.Count - PageRows));
        return new Rectangle(Width - BarW + S(3), y, S(6), h);
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(T.Window);
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Font, new Rectangle(S(16), S(12), Width - S(32), S(60)), T.Dim,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return;
        }

        var cols = Columns();
        foreach (var (c, box) in cols) DrawHeader(g, c, box);

        for (int i = _top; i < _rows.Count; i++)
        {
            int y = HeaderH + (i - _top) * RowH;
            if (y >= Height) break;
            var row = _rows[i];
            bool selected = _selected.Contains(row.Node);
            if (selected || i == _hover)
                Fill(g, selected ? T.Selected : T.Hover, new Rectangle(0, y, Width - BarW, RowH));
            foreach (var (c, box) in cols) DrawCell(g, c, row, new Rectangle(box.X, y, box.Width, RowH));
            if (i == _focus && Focused && ShowFocusCues && !selected)
                ControlPaint.DrawBorder(g, new Rectangle(0, y, Width - BarW, RowH), T.Accent, ButtonBorderStyle.Solid);
        }

        var thumb = Thumb();
        if (!thumb.IsEmpty) Fill(g, _dragFrom >= 0 ? T.Accent : Theme.Mix(T.Track, T.Dim, 0.35), thumb);
    }

    void DrawHeader(Graphics g, Col c, Rectangle box)
    {
        string text = c switch { Col.Modified => "Changed", Col.Accessed => "Last opened", _ => c.ToString() };
        bool sorted = _sort == c;
        var colour = sorted || _hoverHeader == c ? T.Text : T.Dim;
        int gap = c == Col.Share ? S(16) : IsNumber(c) ? 0 : S(c == Col.Name ? 0 : 16);
        var r = new Rectangle(box.X + gap, 0, box.Width - gap, HeaderH);
        int w = Math.Min(Measure(text, Small), r.Width);
        int textX = IsNumber(c) ? r.Right - w : r.X;
        TextRenderer.DrawText(g, text, Small, new Rectangle(textX, 0, w + 1, HeaderH), colour, Left);
        if (!sorted) return;
        // The arrow sits outside the word, so sorting never moves the label.
        int arrowX = IsNumber(c) ? textX - S(13) : textX + w + S(4);
        using var tiny = Icons.Font(Font.Size * 0.62f);
        TextRenderer.DrawText(g, _ascending ? Icons.SortUp : Icons.SortDown, tiny,
            new Rectangle(arrowX, 0, S(12), HeaderH), T.Dim, Left);
    }

    void DrawCell(Graphics g, Col c, Row row, Rectangle r)
    {
        var n = row.Node;
        bool marked = IsMarked(n);
        if (c == Col.Name) { DrawName(g, row, r, marked); return; }
        if (c == Col.Share)
        {
            int track = S(56), x = r.X + S(16), h = S(4), y = r.Y + (r.Height - h) / 2;
            Fill(g, T.Track, new Rectangle(x, y, track, h));
            double part = Math.Clamp((double)n.Size / _total, 0, 1);
            int w = (int)Math.Round(track * part);
            if (n.Size > 0) Fill(g, marked ? T.Warn : T.Accent, new Rectangle(x, y, Math.Max(1, w), h));
            TextRenderer.DrawText(g, Cell(c, n), Font, new Rectangle(x + track + S(8), r.Y, r.Right - x - track - S(8), r.Height), T.Dim, Left);
            return;
        }
        if (IsNumber(c))
            TextRenderer.DrawText(g, Cell(c, n), Font, r, c == Col.Size ? (marked ? T.Warn : T.Text) : T.Dim, Right);
        else
            TextRenderer.DrawText(g, Cell(c, n), Font, new Rectangle(r.X + S(16), r.Y, r.Width - S(16), r.Height), T.Dim,
                c == Col.Path ? (Left & ~TextFormatFlags.EndEllipsis) | TextFormatFlags.PathEllipsis : Left);
    }

    int ArrowX(Row r) => S(16) + r.Depth * S(18);

    void DrawName(Graphics g, Row row, Rectangle r, bool marked)
    {
        var n = row.Node;
        int x = r.X;
        if (!_flat)
        {
            x = ArrowX(row);
            if (CanOpen(row))
                using (var tiny = Icons.Font(Font.Size * 0.7f))
                    TextRenderer.DrawText(g, _open.Contains(n) ? Icons.Open : Icons.Closed, tiny,
                        new Rectangle(x, r.Y, S(14), r.Height), T.Dim, Left);
            x += S(18);
        }
        TextRenderer.DrawText(g, n.IsDirectory ? Icons.Folder : Icons.File, Icon, new Rectangle(x, r.Y, S(20), r.Height),
            n.IsDirectory ? T.Accent : T.Dim, Left);
        x += S(24);

        int room = r.Right - x;
        if (room <= 0) return;
        int w = Math.Min(room, Measure(n.Name, Font) + 1);
        TextRenderer.DrawText(g, n.Name, Font, new Rectangle(x, r.Y, w, r.Height), marked ? T.Warn : T.Text, Left);
        if (marked) Fill(g, T.Warn, new Rectangle(x, r.Y + r.Height / 2, w, Math.Max(1, S(1))));

        string aside = n.Error ? "no access" : _flat && n.Parent is not null && !_wanted.Contains(Col.Path) ? n.Parent.FullPath : "";
        int asideX = x + w + S(10);
        if (aside.Length > 0 && r.Right - asideX > S(40))
            TextRenderer.DrawText(g, aside, Small, new Rectangle(asideX, r.Y, r.Right - asideX, r.Height),
                n.Error ? T.Warn : T.Dim, (Left & ~TextFormatFlags.EndEllipsis) | TextFormatFlags.PathEllipsis);
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button is MouseButtons.XButton1 or MouseButtons.XButton2) { SideButton?.Invoke(e.Button); return; }

        if (e.X >= Width - BarW && e.Button == MouseButtons.Left)
        {
            var t = Thumb();
            if (t.IsEmpty) return;
            if (e.Y < t.Y || e.Y > t.Bottom)
            {
                _top += e.Y < t.Y ? -PageRows : PageRows;
                ClampTop();
            }
            else { _dragFrom = e.Y; _dragTop = _top; }
            Invalidate();
            return;
        }

        if (e.Y < HeaderH)
        {
            if (e.Button == MouseButtons.Left && HeaderAt(e.X) is { } c) SortBy(c);
            return;
        }

        int i = RowAt(e.Y);
        if (i < 0) { _selected.Clear(); Invalidate(); return; }
        if (e.Button == MouseButtons.Right)
        {
            if (!_selected.Contains(_rows[i].Node)) Select(i, false, false);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (OnArrow(e.X, i)) { Toggle(_rows[i].Node); return; }
        Select(i, ModifierKeys.HasFlag(Keys.Shift), ModifierKeys.HasFlag(Keys.Control));
    }

    bool OnArrow(int x, int i) =>
        !_flat && CanOpen(_rows[i]) && x >= ArrowX(_rows[i]) - S(6) && x < ArrowX(_rows[i]) + S(17);

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        int i = RowAt(e.Y);
        if (e.Button != MouseButtons.Left || i < 0 || e.X >= Width - BarW) return;
        if (OnArrow(e.X, i)) { Toggle(_rows[i].Node); return; }   // two quick clicks on the arrow
        Opened?.Invoke(_rows[i].Node);
    }

    Col? HeaderAt(int x)
    {
        foreach (var (c, box) in Columns()) if (x >= box.X && x < box.Right) return c;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragFrom >= 0)
        {
            int track = Height - HeaderH - Thumb().Height;
            if (track > 0) _top = _dragTop + (int)((long)(e.Y - _dragFrom) * (_rows.Count - PageRows) / track);
            ClampTop();
            Invalidate();
            return;
        }
        Col? header = e.Y < HeaderH && _rows.Count > 0 ? HeaderAt(e.X) : null;
        int hover = e.X < Width - BarW ? RowAt(e.Y) : -1;
        if (hover == _hover && header == _hoverHeader) return;
        _hover = hover;
        _hoverHeader = header;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragFrom >= 0) { _dragFrom = -1; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; _hoverHeader = null; Invalidate(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _top -= Math.Sign(e.Delta) * Math.Max(1, Math.Abs(e.Delta) * SystemInformation.MouseWheelScrollLines / 120);
        ClampTop();
        _hover = RowAt(e.Y);
        Invalidate();
    }

    // ------------------------------------------------------------------ keyboard

    protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) switch
    {
        Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown or Keys.Enter
            => (k & Keys.Alt) == 0,
        _ => base.IsInputKey(k),
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _rows.Count == 0 || e.Alt) return;
        int? to = e.KeyCode switch
        {
            Keys.Up => _focus < 0 ? 0 : _focus - 1,
            Keys.Down => _focus + 1,
            Keys.PageUp => _focus - PageRows,
            Keys.PageDown => _focus + PageRows,
            Keys.Home => 0,
            Keys.End => _rows.Count - 1,
            _ => null,
        };
        if (to is { } i) { Select(i, e.Shift, false); e.Handled = true; return; }

        if (e.Control && e.KeyCode == Keys.A)
        {
            foreach (var r in _rows) _selected.Add(r.Node);
            Invalidate();
            e.Handled = true;
            return;
        }
        if (_focus < 0 || _focus >= _rows.Count) return;
        var row = _rows[_focus];
        switch (e.KeyCode)
        {
            case Keys.Enter: Opened?.Invoke(row.Node); e.Handled = true; break;
            case Keys.Right when !_flat && CanOpen(row):
                if (!_open.Contains(row.Node)) Toggle(row.Node); else Select(_focus + 1, false, false);
                e.Handled = true;
                break;
            case Keys.Left when !_flat:
                if (_open.Contains(row.Node)) Toggle(row.Node);
                else for (int k = _focus - 1; k >= 0; k--)
                    if (_rows[k].Depth < row.Depth) { Select(k, false, false); break; }
                e.Handled = true;
                break;
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnResize(EventArgs e) { ClampTop(); base.OnResize(e); }
}
