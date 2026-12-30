using SizeLS.Model;

namespace SizeLS.UI;

/// <summary>One icon, no box around it. The label shows on hover.</summary>
public sealed class IconButton : Painted
{
    string _glyph;
    bool _hover;

    public IconButton(string glyph, string name)
    {
        _glyph = glyph;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.PushButton;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }

    public void Set(string glyph, string name)
    {
        if (_glyph == glyph && AccessibleName == name) return;
        _glyph = glyph;
        AccessibleName = name;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_hover && Enabled ? T.Hover : T.Window);
        if (Focused && ShowFocusCues) ControlPaint.DrawBorder(e.Graphics, ClientRectangle, T.Accent, ButtonBorderStyle.Solid);
        TextRenderer.DrawText(e.Graphics, _glyph, Icon, ClientRectangle,
            Enabled ? T.Text : Theme.Mix(T.Window, T.Dim, 0.45), Middle);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space) { OnClick(EventArgs.Empty); e.Handled = true; }
    }
}

/// <summary>
/// Where you are. Click a part to go back up to it; click the empty space (or Ctrl+L)
/// to type or paste a path.
/// </summary>
public sealed class PathBar : Painted
{
    readonly TextBox _box = new() { BorderStyle = BorderStyle.None, Visible = false };
    FsNode? _node;
    int _hover = -1;
    List<(FsNode? node, string text, Rectangle box)> _parts = new();

    public event Action<FsNode>? Picked;
    public event Action<string>? Entered;

    public PathBar()
    {
        AccessibleName = "Path";
        Controls.Add(_box);
        _box.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = e.Handled = true;
            string typed = _box.Text;
            bool go = e.KeyCode == Keys.Enter && typed.Trim().Length > 0;
            EndEdit();
            Parent?.SelectNextControl(this, true, true, true, true);
            if (go) Entered?.Invoke(typed);
        };
        _box.LostFocus += (_, _) => EndEdit();
    }

    public bool Editing => _box.Visible;

    public override void ApplyTheme(Theme t)
    {
        base.ApplyTheme(t);
        _box.BackColor = t.Window;
        _box.ForeColor = t.Text;
    }

    public void Show(FsNode? n) { _node = n; _hover = -1; Arrange(); Invalidate(); }

    public void Edit()
    {
        _box.Text = _node?.FullPath ?? "";
        _box.Visible = true;
        Place();
        _box.Focus();
        _box.SelectAll();
        Invalidate();
    }

    void EndEdit() { if (_box.Visible) { _box.Visible = false; Invalidate(); } }

    void Place() => Center(_box, S(6), Width - S(12));

    protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); Arrange(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Place(); Arrange(); }

    void Arrange()
    {
        _parts = new();
        var chain = new List<FsNode>();
        for (var p = _node; p is not null; p = p.Parent) chain.Insert(0, p);
        if (chain.Count == 0) return;

        int WidthOf(string s) => Measure(s, Font) + S(12);
        int arrow = S(16), room = Width - S(40);   // always leave some empty space to click
        int from = chain.Count - 1, used = WidthOf(chain[from].Name);
        while (from > 0 && used + arrow + WidthOf(chain[from - 1].Name) + (from > 1 ? S(30) : 0) <= room)
            used += arrow + WidthOf(chain[--from].Name);

        int x = 0;
        if (from > 0)
        {
            // No room for the whole path: "…" goes to the nearest folder that is hidden.
            _parts.Add((chain[from - 1], "…", new Rectangle(x, 0, S(24), Height)));
            x += S(24) + arrow;
        }
        for (int i = from; i < chain.Count; i++)
        {
            int w = Math.Min(WidthOf(chain[i].Name), Math.Max(S(20), Width - x - S(8)));
            _parts.Add((chain[i], chain[i].Name, new Rectangle(x, 0, w, Height)));
            x += w + arrow;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(T.Window);
        if (_box.Visible) { Fill(g, T.Accent, new Rectangle(S(6), Height - S(7), Width - S(12), S(1))); return; }
        if (_parts.Count == 0)
        {
            TextRenderer.DrawText(g, "Type or paste a folder path", Font, new Rectangle(S(6), 0, Width - S(6), Height), T.Dim, Left);
            return;
        }
        using var tiny = Icons.Font(Font.Size * 0.62f);
        for (int i = 0; i < _parts.Count; i++)
        {
            var (_, text, box) = _parts[i];
            if (i == _hover) Fill(g, T.Hover, new Rectangle(box.X, S(6), box.Width, Height - S(12)));
            TextRenderer.DrawText(g, text, Font, box, i == _parts.Count - 1 ? T.Text : T.Dim, Middle);
            if (i < _parts.Count - 1)
                TextRenderer.DrawText(g, Icons.Closed, tiny, new Rectangle(box.Right, 0, S(16), Height), T.Dim, Middle);
        }
    }

    int At(Point p) => _parts.FindIndex(x => x.box.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = At(e.Location);
        Cursor = h >= 0 ? Cursors.Hand : Cursors.IBeam;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int i = At(e.Location);
        if (i < 0 || _parts[i].node == _node) Edit();
        else Picked?.Invoke(_parts[i].node!);
    }
}

/// <summary>Search box: finds files and folders by name, at any depth.</summary>
public sealed class FindBox : Painted
{
    readonly TextBox _box = new() { BorderStyle = BorderStyle.None, PlaceholderText = "Find by name", AccessibleName = "Find by name" };
    readonly System.Windows.Forms.Timer _wait = new() { Interval = 250 };

    public event Action<string>? Changed;
    public event Action? Down;

    public FindBox()
    {
        Controls.Add(_box);
        _wait.Tick += (_, _) => { _wait.Stop(); Changed?.Invoke(_box.Text.Trim()); };
        _box.TextChanged += (_, _) => { _wait.Stop(); _wait.Start(); Invalidate(); };
        _box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && _box.TextLength > 0) { _box.Clear(); e.SuppressKeyPress = e.Handled = true; }
            else if (e.KeyCode is Keys.Down or Keys.Enter) { Down?.Invoke(); e.SuppressKeyPress = e.Handled = true; }
        };
    }

    public string Query => _box.Text.Trim();
    public bool Editing => _box.Focused;
    public void Begin() { _box.Focus(); _box.SelectAll(); }

    /// <summary>Empty the box without announcing it: the caller is already showing something else.</summary>
    public void Reset() { _box.Clear(); _wait.Stop(); }

    public override void ApplyTheme(Theme t)
    {
        base.ApplyTheme(t);
        _box.BackColor = t.Side;
        _box.ForeColor = t.Text;
    }

    void Place() => Center(_box, S(30), Width - S(56));
    protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Place(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(T.Side);
        TextRenderer.DrawText(e.Graphics, Icons.Find, Icon, new Rectangle(0, 0, S(30), Height), T.Dim, Middle);
        if (_box.TextLength > 0)
            TextRenderer.DrawText(e.Graphics, Icons.Clear, Icon, new Rectangle(Width - S(26), 0, S(26), Height), T.Dim, Middle);
    }

    protected override void OnMouseMove(MouseEventArgs e) =>
        Cursor = e.X > Width - S(26) && _box.TextLength > 0 ? Cursors.Hand : Cursors.IBeam;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.X > Width - S(26)) _box.Clear();
        _box.Focus();
    }

    protected override void Dispose(bool disposing) { if (disposing) _wait.Dispose(); base.Dispose(disposing); }
}

/// <summary>
/// The answer, in big type, with one quiet line under it that also carries messages and
/// scan progress. Always the same height, so nothing below it ever moves.
/// </summary>
public sealed class Heading : Painted
{
    string _big = "", _line = "";
    double _progress = -1;      // -1 = none, -2 = running with no known end, 0..1 = share done
    int _sweep;
    Font _bigFont = new("Segoe UI Semibold", 17f);
    int _hover = -1;
    string[] _tabs = Array.Empty<string>();
    int _tab;

    public event Action<int>? TabPicked;

    public Heading() { AccessibleRole = AccessibleRole.StaticText; }

    public void Tabs(int selected, params string[] names) { _tabs = names; _tab = selected; Invalidate(); }

    public void Set(string big, string line, double progress = -1)
    {
        if (progress == -2) _sweep++;
        else if (_big == big && _line == line && _progress == progress) return;
        _big = big; _line = line; _progress = progress;
        AccessibleName = $"{big}. {line}";
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _bigFont.Dispose();
        _bigFont = new Font("Segoe UI Semibold", Font.Size * 1.8f);
        base.OnFontChanged(e);
    }

    IEnumerable<(int i, Rectangle box)> TabBoxes()
    {
        int x = Width - S(16);
        for (int i = _tabs.Length - 1; i >= 0; i--)
        {
            int w = Measure(_tabs[i], Font) + S(20);
            x -= w;
            yield return (i, new Rectangle(x, S(14), w, S(30)));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(T.Window);
        int right = Width - S(16);
        foreach (var (i, box) in TabBoxes())
        {
            right = Math.Min(right, box.X - S(12));
            TextRenderer.DrawText(g, _tabs[i], Font, box, i == _tab || i == _hover ? T.Text : T.Dim, Middle);
            if (i == _tab) Fill(g, T.Accent, new Rectangle(box.X + S(10), box.Bottom - S(2), box.Width - S(20), S(2)));
        }
        TextRenderer.DrawText(g, _big, _bigFont, new Rectangle(S(16), S(6), right - S(16), S(34)), T.Text, Left);
        TextRenderer.DrawText(g, _line, Font, new Rectangle(S(16), S(40), right - S(16), S(22)), T.Dim, Left);

        if (_progress == -1) return;
        var bar = new Rectangle(0, Height - S(3), Width, S(3));
        Fill(g, T.Track, bar);
        if (_progress >= 0) Fill(g, T.Accent, bar with { Width = (int)(Width * Math.Min(1, _progress)) });
        else
        {
            int w = Width / 5;
            Fill(g, T.Accent, bar with { X = _sweep * S(18) % (Width + w) - w, Width = w });
        }
    }

    int At(Point p) { foreach (var (i, b) in TabBoxes()) if (b.Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = At(e.Location);
        if (h == _hover) return;
        _hover = h;
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = At(e.Location);
        if (i < 0 || e.Button != MouseButtons.Left) return;
        _tab = i;
        Invalidate();
        TabPicked?.Invoke(i);
    }

    protected override void Dispose(bool disposing) { if (disposing) _bigFont.Dispose(); base.Dispose(disposing); }
}
