using SizeLS.Scan;
using SizeLS.Util;

namespace SizeLS.UI;

/// <summary>Every drive with how full it is, then the folders scanned before, then "Scan a folder".</summary>
public sealed class Sidebar : Painted
{
    public sealed class Entry
    {
        public string Path = "";           // empty = the "Scan a folder" row
        public string Title = "";
        public DriveInfoRow? Drive;
        public long Size = -1;             // -1 = not scanned yet
        public string State = "";          // "waiting", "42%"
    }

    List<Entry> _items = new();
    int _hover = -1, _focus = -1, _scroll;
    string _current = "";

    public event Action<Entry>? Picked;
    public event Action<MouseButtons>? SideButton;

    public Sidebar()
    {
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Drives and folders";
    }

    public override void ApplyTheme(Theme t) { base.ApplyTheme(t); BackColor = t.Side; }

    public void Show(List<Entry> items, string current)
    {
        _items = items;
        _current = current;
        _focus = Math.Min(_focus, items.Count - 1);
        _hover = Math.Min(_hover, items.Count - 1);
        ClampScroll();
        Invalidate();
    }

    public Entry? FocusedEntry => _focus >= 0 && _focus < _items.Count ? _items[_focus] : null;

    int HeightOf(Entry e) => S(e.Drive is not null ? 54 : 34);

    IEnumerable<(int i, Rectangle box)> Boxes()
    {
        int y = S(8) - _scroll;
        for (int i = 0; i < _items.Count; i++)
        {
            // A little air between the drives and the folders, instead of a line or a heading.
            if (i > 0 && _items[i].Drive is null && _items[i - 1].Drive is not null) y += S(10);
            int h = HeightOf(_items[i]);
            yield return (i, new Rectangle(0, y, Width, h));
            y += h;
        }
    }

    void ClampScroll()
    {
        int end = 0;
        foreach (var (_, b) in Boxes()) end = b.Bottom + _scroll;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, end + S(8) - Height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(T.Side);
        foreach (var (i, box) in Boxes())
        {
            var it = _items[i];
            bool current = it.Path.Length > 0 && string.Equals(it.Path, _current, StringComparison.OrdinalIgnoreCase);
            if (current || i == _hover) Fill(g, current ? T.Selected : T.Hover, box);
            if (i == _focus && Focused && ShowFocusCues) ControlPaint.DrawBorder(g, box, T.Accent, ButtonBorderStyle.Solid);

            int x = S(16), right = Width - S(14);
            if (it.Drive is { } d)
            {
                double used = d.Total > 0 ? (double)d.Used / d.Total : 0;
                bool full = used >= 0.9;
                string free = !d.Ready ? "not ready" : it.State.Length > 0 ? it.State : Format.Size(d.Free) + " free";
                int fw = Measure(free, Small);
                var line = new Rectangle(x, box.Y + S(8), right - x, S(22));
                TextRenderer.DrawText(g, free, Small, line, full && it.State.Length == 0 ? T.Warn : T.Dim, Right);
                TextRenderer.DrawText(g, it.Title, Font, new Rectangle(x, line.Y, right - x - fw - S(8), line.Height),
                    d.Ready ? T.Text : T.Dim, Left);
                var bar = new Rectangle(x, line.Bottom + S(6), right - x, S(4));
                Fill(g, T.Track, bar);
                Fill(g, full ? T.Warn : T.Accent, bar with { Width = (int)(bar.Width * used) });
                continue;
            }

            string aside = it.State.Length > 0 ? it.State : it.Size >= 0 ? Format.Size(it.Size) : "";
            int aw = aside.Length > 0 ? Measure(aside, Small) + S(8) : 0;
            TextRenderer.DrawText(g, it.Path.Length == 0 ? Icons.Add : Icons.Folder, Icon,
                new Rectangle(x, box.Y, S(20), box.Height), T.Accent, Left);
            TextRenderer.DrawText(g, it.Title, Font, new Rectangle(x + S(24), box.Y, right - x - S(24) - aw, box.Height), T.Text, Left);
            TextRenderer.DrawText(g, aside, Small, new Rectangle(x, box.Y, right - x, box.Height), T.Dim, Right);
        }
    }

    int At(Point p)
    {
        foreach (var (i, box) in Boxes()) if (box.Contains(p)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = At(e.Location);
        if (h == _hover) return;
        _hover = h;
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button is MouseButtons.XButton1 or MouseButtons.XButton2) { SideButton?.Invoke(e.Button); return; }
        _focus = At(e.Location);
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && At(e.Location) is >= 0 and var i) Pick(i);
    }

    protected override void OnMouseWheel(MouseEventArgs e) { _scroll -= e.Delta / 2; ClampScroll(); Invalidate(); }

    void Pick(int i)
    {
        if (_items[i].Drive is { Ready: false }) return;
        Picked?.Invoke(_items[i]);
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items.Count == 0 || e.Alt) return;
        switch (e.KeyCode)
        {
            case Keys.Up: _focus = Math.Max(0, _focus - 1); break;
            case Keys.Down: _focus = Math.Min(_items.Count - 1, _focus + 1); break;
            case Keys.Enter or Keys.Space when _focus >= 0: Pick(_focus); break;
            default: return;
        }
        e.Handled = true;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { if (_focus < 0) _focus = 0; base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnResize(EventArgs e) { ClampScroll(); base.OnResize(e); }
}
