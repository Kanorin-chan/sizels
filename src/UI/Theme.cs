using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SizeLS.UI;

/// <summary>
/// Every colour in the app, named by what it is for. Two sets, light and dark.
/// One accent for "how much space", one warning colour for "almost full" and "marked".
/// </summary>
public sealed class Theme
{
    public bool IsDark;
    public Color Window = Color.FromArgb(0xFF, 0xFF, 0xFF);
    public Color Side = Color.FromArgb(0xF3, 0xF6, 0xF4);
    public Color Hover = Color.FromArgb(0xEE, 0xF3, 0xF0);
    public Color Selected = Color.FromArgb(0xDC, 0xEA, 0xE2);
    public Color Track = Color.FromArgb(0xE2, 0xE9, 0xE5);
    public Color Text = Color.FromArgb(0x18, 0x22, 0x1D);
    public Color Dim = Color.FromArgb(0x5F, 0x6D, 0x65);
    public Color Accent = Color.FromArgb(0x2F, 0x8F, 0x60);
    public Color Warn = Color.FromArgb(0xC2, 0x3F, 0x6C);

    public static Theme Light() => new();

    public static Theme Dark() => new()
    {
        IsDark = true,
        Window = Color.FromArgb(0x18, 0x20, 0x1C),
        Side = Color.FromArgb(0x13, 0x1A, 0x17),
        Hover = Color.FromArgb(0x21, 0x2B, 0x26),
        Selected = Color.FromArgb(0x2B, 0x3B, 0x33),
        Track = Color.FromArgb(0x2C, 0x38, 0x32),
        Text = Color.FromArgb(0xF0, 0xF4, 0xF1),
        Dim = Color.FromArgb(0x97, 0xA6, 0x9E),
        Accent = Color.FromArgb(0x46, 0xB0, 0x7A),
        Warn = Color.FromArgb(0xEC, 0x7A, 0x9F),
    };

    /// <summary>"Light", "Dark", or anything else = whatever Windows is set to.</summary>
    public static Theme For(string setting) => setting switch
    {
        "Light" => Light(),
        "Dark" => Dark(),
        _ => WindowsIsDark() ? Dark() : Light(),
    };

    static bool WindowsIsDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch { return false; }
    }

    /// <summary>[a] with [amount] (0..1) of [b] mixed in.</summary>
    public static Color Mix(Color a, Color b, double amount) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));

    /// <summary>Black or white, whichever reads better on [back].</summary>
    public static Color On(Color back) =>
        back.R * 0.299 + back.G * 0.587 + back.B * 0.114 > 140 ? Color.FromArgb(0x12, 0x1A, 0x16) : Color.White;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Title bar follows the theme too.</summary>
    public void ApplyTitleBar(Form f)
    {
        int on = IsDark ? 1 : 0;
        try { DwmSetWindowAttribute(f.Handle, 20, ref on, sizeof(int)); } catch { }
    }
}

/// <summary>Glyphs from the icon font that ships with Windows.</summary>
public static class Icons
{
    public const string Back = "\uE72B", Forward = "\uE72A", Up = "\uE74A", More = "\uE712",
        Stop = "\uE71A", Rescan = "\uE72C", Find = "\uE721", Add = "\uE710", Clear = "\uE711",
        Folder = "\uE8B7", File = "\uE7C3", Closed = "\uE76C", Open = "\uE70D", Drive = "\uEDA2", Admin = "\uEA18",
        SortUp = "\uE70E", SortDown = "\uE70D";

    static readonly string Family = Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    static bool Installed(string name)
    {
        using var f = new Font(name, 9f);
        return f.Name == name;
    }

    public static Font Font(float points) => new(Family, points);
}

/// <summary>Base for everything drawn by hand: no flicker, themed, sized for the screen it is on.</summary>
public abstract class Painted : Control
{
    protected Theme T = Theme.Light();
    protected Font Icon = Icons.Font(9f);
    protected Font Small = new("Segoe UI", 8.5f);

    protected Painted()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public virtual void ApplyTheme(Theme t)
    {
        T = t;
        BackColor = t.Window;
        ForeColor = t.Text;
        Invalidate();
    }

    /// <summary>A length at 100% scaling, in this screen's pixels.</summary>
    protected int S(int v) => LogicalToDeviceUnits(v);

    // Fonts follow the control's own font, which Windows rescales between screens.
    protected override void OnFontChanged(EventArgs e)
    {
        Icon.Dispose();
        Small.Dispose();
        Icon = Icons.Font(Font.Size);
        Small = new Font(Font.FontFamily, Font.Size * 0.9f);
        base.OnFontChanged(e);
        Invalidate();
    }

    protected new const TextFormatFlags Left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter
        | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    protected new const TextFormatFlags Right = (Left & ~TextFormatFlags.Left) | TextFormatFlags.Right;
    protected const TextFormatFlags Middle = (Left & ~TextFormatFlags.Left) | TextFormatFlags.HorizontalCenter;

    protected static void Fill(Graphics g, Color c, Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    /// <summary>Put a borderless text box in the middle, tall enough for its letters. Its own idea
    /// of its height comes up short above 100% scaling and cuts the bottom off "y".</summary>
    protected void Center(TextBox box, int x, int width)
    {
        int h = TextRenderer.MeasureText("Ag", Font).Height + S(2);
        box.AutoSize = false;
        box.SetBounds(x, (Height - h) / 2, Math.Max(S(10), width), h);
    }

    protected int Measure(string text, Font f) =>
        TextRenderer.MeasureText(text, f, new Size(int.MaxValue, int.MaxValue), Left & ~TextFormatFlags.EndEllipsis).Width;

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Icon.Dispose(); Small.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Flat menus in the app's colours.</summary>
sealed class FlatMenu : ToolStripProfessionalRenderer
{
    readonly Theme _t;
    public FlatMenu(Theme t) : base(new Colours(t)) { _t = t; RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _t.Text : _t.Dim;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = _t.Dim;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, "\u2713", e.Item.Font, e.ImageRectangle, _t.Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    sealed class Colours(Theme t) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => t.Window;
        public override Color ImageMarginGradientBegin => t.Window;
        public override Color ImageMarginGradientMiddle => t.Window;
        public override Color ImageMarginGradientEnd => t.Window;
        public override Color MenuBorder => t.Track;
        public override Color MenuItemBorder => t.Selected;
        public override Color MenuItemSelected => t.Selected;
        public override Color SeparatorDark => t.Track;
        public override Color SeparatorLight => t.Track;
    }
}
