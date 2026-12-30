using System.Globalization;

namespace SizeLS.Util;

public static class Format
{
    public static string Size(long bytes, SizeUnit unit = SizeUnit.Auto)
    {
        if (bytes < 0) bytes = 0;
        double v = bytes;
        string suffix = "B";

        switch (unit)
        {
            case SizeUnit.Bytes: return bytes.ToString("N0", CultureInfo.InvariantCulture) + " B";
            case SizeUnit.Kilobytes: return Fmt(bytes / 1024d, "KB");
            case SizeUnit.Megabytes: return Fmt(bytes / 1048576d, "MB");
            case SizeUnit.Gigabytes: return Fmt(bytes / 1073741824d, "GB");
            case SizeUnit.Terabytes: return Fmt(bytes / 1099511627776d, "TB");
        }

        if (v < 1024) return $"{v:0} B";
        string[] units = { "KB", "MB", "GB", "TB", "PB" };
        int i = -1;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        suffix = units[i];
        return Fmt(v, suffix);

        static string Fmt(double v, string s) => v >= 100
            ? v.ToString("N0", CultureInfo.InvariantCulture) + " " + s
            : v.ToString("N2", CultureInfo.InvariantCulture) + " " + s;
    }

    /// <summary>A change in size, with its sign: "+1.20 GB", "-300 MB".</summary>
    public static string Change(long bytes) =>
        bytes == 0 ? "0 B" : (bytes > 0 ? "+" : "-") + Size(Math.Abs(bytes));

    public static string Count(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    public static string Percent(double p) => p.ToString("0.##", CultureInfo.InvariantCulture) + "%";

    public static string Time(DateTime t) =>
        t == DateTime.MinValue || t == DateTime.MaxValue ? "" : t.ToString("yyyy-MM-dd HH:mm");

    /// <summary>"100MB", "1.5 gb", "4096" -> bytes.</summary>
    public static bool TryBytes(string s, out long bytes)
    {
        bytes = 0;
        s = s.Trim().ToUpperInvariant();
        double mult = 1;
        foreach (var (u, m) in new (string, double)[] { ("TB", 1L << 40), ("GB", 1L << 30), ("MB", 1L << 20), ("KB", 1L << 10), ("B", 1) })
            if (s.EndsWith(u)) { mult = m; s = s[..^u.Length]; break; }
        if (!double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 0) return false;
        bytes = (long)(v * mult);
        return true;
    }

    /// <summary>Raw byte count for CSV/XML — never localised, never abbreviated.</summary>
    public static string Raw(long bytes) => bytes.ToString(CultureInfo.InvariantCulture);
}

public enum SizeUnit { Auto, Bytes, Kilobytes, Megabytes, Gigabytes, Terabytes }
