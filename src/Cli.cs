using System.Runtime.InteropServices;
using System.Text;
using SizeLS.Model;
using SizeLS.Scan;
using SizeLS.UI;
using SizeLS.Util;

namespace SizeLS;

/// <summary>
/// The command line.
///
/// Result only by default: the scan runs, nothing is printed while it runs, and you
/// get the final table. -progress is the opt-in for watching it work.
/// </summary>
public static class Cli
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int dwProcessId);
    const int ATTACH_PARENT_PROCESS = -1;

    public static bool TryRun(string[] args)
    {
        if (args.Length == 0) return false;
        if (args.Contains("-mcp")) { Mcp.Run(); return true; }   // talks over stdin/stdout, no console

        AttachConsole(ATTACH_PARENT_PROCESS);
        if (args.Any(a => a is "-help" or "-?" or "/?" or "--help" or "-h")) { Help(); return true; }

        var o = Options.Parse(args);
        if (o.SelfTest) { SelfTest(); return true; }
        if (o.Docs) { OpenDocs(); return true; }
        if (o.GuiShot is not null) { GuiShot(o); return true; }
        if (o.Drives) { ListDrives(Console.Out); return true; }
        if (o.Paths.Count == 0)
        {
            Console.Error.WriteLine("sizels: no path given. Try: sizels F:/ -sort size");
            return true;
        }

        if (o.Elevate) { ElevateAndExit(args); return true; }

        foreach (var path in o.Paths)
        {
            var normalised = ScanEngine.NormaliseRoot(path);
            if (!Directory.Exists(normalised))
            {
                Console.Error.WriteLine($"sizels: not a folder: {normalised}");
                continue;
            }
            RunOne(normalised, o);
        }
        return true;
    }

    // ---------------------------------------------------------------- one scan

    static void RunOne(string path, Options o)
    {
        using var engine = new ScanEngine(o.Scan);
        var started = DateTime.Now;

        // The only thing allowed to touch the console while the scan runs is the
        // progress poller, and only when -progress was asked for.
        var poller = o.Progress ? StartPoller(engine) : null;

        FsNode root;
        try { root = engine.Scan(path); }
        catch (Exception e)
        {
            poller?.Stop();
            Console.Error.WriteLine($"sizels: scan failed: {e.Message}");
            return;
        }

        var took = DateTime.Now - started;
        poller?.Stop();

        int reWalked = 0;
        if (o.Rescan) reWalked = engine.Rescan(root);

        var rows = Pick(root, o);

        long shown = 0;
        if (o.Limit > 0 && rows.Count > o.Limit) shown = rows.LongCount() - o.Limit;

        if (o.Limit > 0 && rows.Count > o.Limit) rows = rows.Take(o.Limit).ToList();
        else rows = rows.ToList();

        if (o.Json) Exporters.Json(Console.OpenStandardOutput(), rows, root.Size);
        else if (o.Tree) PrintTree(root, o);
        else Table(rows, root.Size, o, Console.Out);

        if (o.Exports.Count > 0)
            foreach (var spec in o.Exports)
            {
                string file = spec.Replace("{DATE}", DateTime.Now.ToString("yyyy-MM-dd"))
                                  .Replace("{TIME}", DateTime.Now.ToString("HH-mm"));
                try
                {
                    Exporters.ByExtension(file, root, rows, root.Size);
                    if (!o.Quiet) Console.Error.WriteLine($"exported {file}");
                }
                catch (Exception e) { Console.Error.WriteLine($"export failed ({file}): {e.Message}"); }
            }

        if (o.Shot is not null) Shot(root, o.Shot);

        if (!o.Quiet && !o.Json)
        {
            var s = engine.Stats;
            var footer = new StringBuilder();
            footer.Append($"# {path}  |  {Format.Count(s.Dirs)} folders, {Format.Count(s.Files)} files, ")
                   .Append($"{Format.Size(root.Size)}  |  {took.TotalSeconds:0.0}s");
            if (s.Errors > 0) footer.Append($"  |  {Format.Count(s.Errors)} unreadable");
            if (o.Rescan) footer.Append($"  |  rescan re-walked {Format.Count(reWalked)}");
            if (shown > 0) footer.Append($"  |  {Format.Count(shown)} more not shown (use -limit 0)");
            Console.WriteLine(footer.ToString());
        }
    }

    // ---------------------------------------------------------------- selection

    /// <summary>The rows the options ask for, filtered and in order. The AI tools use this too.</summary>
    internal static List<FsNode> Pick(FsNode root, Options o, CancellationToken stop = default)
    {
        var rows = Select(root, o, stop);
        Filter(rows, o);
        // A report is already in the order its name promises: "oldest" means oldest first.
        if (o.ReportFilter is null || o.SortAsked) Sort(rows, o);
        return rows;
    }

    static List<FsNode> Select(FsNode root, Options o, CancellationToken stop)
    {
        if (o.ReportFilter is not null)
            return Reports.Run(new[] { root }, o.ReportFilter.Value, o.Limit > 0 ? Math.Max(o.Limit, 5000) : 5000, stop);

        if (o.All)
        {
            var all = new List<FsNode>();
            Reports.Walk(root, n =>
            {
                if (n == root) return;
                if (n.IsDirectory) all.Add(n);
                else if (o.IncludeFiles) all.Add(n);
            });
            return all;
        }

        var list = new List<FsNode>();
        var frontier = new List<FsNode> { root };
        for (int depth = 1; depth <= o.Level; depth++)
        {
            var next = new List<FsNode>();
            foreach (var node in frontier)
            {
                if (node.Children is null) continue;
                foreach (var c in node.Children)
                {
                    if (depth == o.Level)
                    {
                        if (c.IsDirectory) list.Add(c);
                        else if (o.IncludeFiles) list.Add(c);
                    }
                    else if (c.IsDirectory) next.Add(c);
                }
            }
            frontier = next;
            if (frontier.Count == 0) break;
        }
        if (o.FilesOnly) list.RemoveAll(n => n.IsDirectory);
        return list;
    }

    static void Filter(List<FsNode> rows, Options o)
    {
        if (o.MinDisplay > 0) rows.RemoveAll(n => n.Size < o.MinDisplay);
        if (o.Exts.Count > 0)
            rows.RemoveAll(n => !o.Exts.Contains(Path.GetExtension(n.Name).ToLowerInvariant()));
        if (o.NameText is not null)
            rows.RemoveAll(n => !n.Name.Contains(o.NameText, StringComparison.OrdinalIgnoreCase));
        if (o.Since is not null) rows.RemoveAll(n => n.Modified < o.Since);
        if (o.Before is not null) rows.RemoveAll(n => n.Modified > o.Before);
        if (o.FilesOnly) rows.RemoveAll(n => n.IsDirectory);
        if (o.FoldersOnly) rows.RemoveAll(n => !n.IsDirectory);
    }

    static void Sort(List<FsNode> rows, Options o)
    {
        var cmp = o.Sort switch
        {
            SortKey.Name => Comparer<FsNode>.Create((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)),
            SortKey.Path => Comparer<FsNode>.Create((a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase)),
            SortKey.Pct => Comparer<FsNode>.Create((a, b) => a.Size.CompareTo(b.Size)),
            SortKey.Files => Comparer<FsNode>.Create((a, b) => a.FileCount.CompareTo(b.FileCount)),
            SortKey.Folders => Comparer<FsNode>.Create((a, b) => a.DirCount.CompareTo(b.DirCount)),
            SortKey.Modified => Comparer<FsNode>.Create((a, b) => a.Modified.CompareTo(b.Modified)),
            SortKey.Created => Comparer<FsNode>.Create((a, b) => a.Created.CompareTo(b.Created)),
            SortKey.Accessed => Comparer<FsNode>.Create((a, b) => a.Accessed.CompareTo(b.Accessed)),
            SortKey.Ext => Comparer<FsNode>.Create((a, b) => string.Compare(
                Path.GetExtension(a.Name), Path.GetExtension(b.Name), StringComparison.OrdinalIgnoreCase)),
            _ => Comparer<FsNode>.Create((a, b) => a.Size.CompareTo(b.Size)),
        };
        rows.Sort(o.Ascending ? cmp : Reverse(cmp));
    }

    static Comparer<FsNode> Reverse(Comparer<FsNode> c) => Comparer<FsNode>.Create((a, b) => c.Compare(b, a));

    // ---------------------------------------------------------------- printing

    static void PrintTree(FsNode root, Options o)
    {
        int maxDepth = o.Level;
        var stack = new Stack<(FsNode node, int depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (n, d) = stack.Pop();
            if (d > 0) Console.WriteLine($"{new string(' ', d * 2)}{Format.Size(n.Size).PadLeft(11)}  {n.Name}");
            if (d >= maxDepth || n.Children is null) continue;
            var kids = n.Children.Where(c => c.IsDirectory || o.IncludeFiles)
                                 .OrderByDescending(c => c.Size).ToList();
            for (int i = kids.Count - 1; i >= 0; i--) stack.Push((kids[i], d + 1));
        }
    }

    internal static void Table(List<FsNode> rows, long total, Options o, TextWriter to)
    {
        var cols = o.Columns;
        var cells = new List<string[]>(rows.Count);
        foreach (var n in rows)
        {
            var line = new string[cols.Count];
            for (int c = 0; c < cols.Count; c++) line[c] = cols[c].Value(n, total, o);
            cells.Add(line);
        }

        var widths = new int[cols.Count];
        for (int c = 0; c < cols.Count; c++)
        {
            widths[c] = cols[c].Header.Length;
            foreach (var line in cells) widths[c] = Math.Max(widths[c], line[c].Length);
        }

        var head = new StringBuilder();
        for (int c = 0; c < cols.Count; c++)
            head.Append(cols[c].Right ? cols[c].Header.PadLeft(widths[c]) : cols[c].Header.PadRight(widths[c]))
                .Append("  ");
        to.WriteLine(head.ToString().TrimEnd());

        foreach (var line in cells)
        {
            var sb = new StringBuilder();
            for (int c = 0; c < cols.Count; c++)
                sb.Append(cols[c].Right ? line[c].PadLeft(widths[c]) : line[c].PadRight(widths[c])).Append("  ");
            to.WriteLine(sb.ToString().TrimEnd());
        }
    }

    static void Shot(FsNode root, string file)
    {
        try
        {
            using var chart = new ChartControl();
            chart.Font = new System.Drawing.Font("Segoe UI", 9f);
            chart.Show(root);
            chart.SetTypes(Reports.Run(new[] { root }, ReportKind.ByExtension, 24));

            int w = 1500, h = 560;
            var modes = new[] { ChartMode.Treemap, ChartMode.Bar, ChartMode.ByType, ChartMode.Pie };
            using var sheet = new System.Drawing.Bitmap(w, h * modes.Length);
            using (var page = System.Drawing.Graphics.FromImage(sheet))
            {
                // One bitmap per view, then composite. On one surface, Render's Clear()
                // wipes the earlier panels and TextRenderer ignores TranslateTransform.
                for (int i = 0; i < modes.Length; i++)
                {
                    using var panel = new System.Drawing.Bitmap(w, h);
                    using (var g = System.Drawing.Graphics.FromImage(panel))
                    {
                        chart.Mode = modes[i];
                        chart.Render(g, w, h);
                    }
                    page.DrawImageUnscaled(panel, 0, h * i);
                }
            }
            sheet.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            Console.Error.WriteLine($"rendered {file} ({w}x{h * modes.Length})");
        }
        catch (Exception e) { Console.Error.WriteLine($"render failed: {e}"); }
    }

    static Poller StartPoller(ScanEngine engine) => new(engine);

    sealed class Poller
    {
        readonly Thread _t;
        volatile bool _stop;
        public Poller(ScanEngine engine)
        {
            _t = new Thread(() =>
            {
                while (!_stop)
                {
                    var s = engine.Stats;
                    Console.Error.WriteLine($"  ... {Format.Count(s.Dirs)} folders, {Format.Count(s.Files)} files, {Format.Size(s.Bytes)}");
                    Thread.Sleep(2000);
                }
            });
            _t.IsBackground = true;
            _t.Start();
        }
        public void Stop() { _stop = true; _t.Join(2500); }
    }

    // ---------------------------------------------------------------- options

    internal enum SortKey { Size, Pct, Name, Path, Modified, Created, Accessed, Files, Folders, Ext }

    internal sealed record Column(string Header, bool Right, Func<FsNode, long, Options, string> Value);

    static readonly Dictionary<string, Column> Catalogue = new(StringComparer.OrdinalIgnoreCase)
    {
        ["size"] = new("SIZE", true, (n, t, o) => Format.Size(n.Size, o.Unit)),
        ["bytes"] = new("BYTES", true, (n, t, o) => Format.Raw(n.Size)),
        ["pct"] = new("%TOTAL", true, (n, t, o) => Format.Percent(t > 0 ? n.Size * 100d / t : 0)),
        ["files"] = new("FILES", true, (n, t, o) => n.IsDirectory ? Format.Count(n.FileCount) : ""),
        ["count"] = new("FILES", true, (n, t, o) => Format.Count(n.FileCount)),
        ["folders"] = new("FOLDERS", true, (n, t, o) => n.IsDirectory ? Format.Count(n.DirCount) : ""),
        ["modified"] = new("MODIFIED", false, (n, t, o) => Format.Time(n.Modified)),
        ["created"] = new("CREATED", false, (n, t, o) => Format.Time(n.Created)),
        ["accessed"] = new("ACCESSED", false, (n, t, o) => Format.Time(n.Accessed)),
        ["ext"] = new("EXT", false, (n, t, o) => Path.GetExtension(n.Name)),
        ["attrs"] = new("ATTRS", false, (n, t, o) => n.Attr.ToString()),
        ["owner"] = new("OWNER", false, (n, t, o) => n.Owner),
        ["type"] = new("TYPE", false, (n, t, o) => n.IsDirectory ? "folder" : "file"),
        ["name"] = new("NAME", false, (n, t, o) => n.Name),
        ["path"] = new("PATH", false, (n, t, o) => n.FullPath),
    };

    internal sealed class Options
    {
        public List<string> Paths = new();
        public ScanOptions Scan = new();
        public SortKey Sort = SortKey.Size;
        public bool Ascending, SortAsked;
        public int Level = 1;
        public bool All;
        public bool IncludeFiles;
        public bool FilesOnly, FoldersOnly;
        public int Limit = 40;
        public long MinDisplay;
        public List<string> Exts = new();
        public string? NameText;
        public DateTime? Since, Before;
        public List<Column> Columns = new() { Catalogue["size"], Catalogue["pct"], Catalogue["files"], Catalogue["folders"], Catalogue["modified"], Catalogue["name"] };
        public SizeUnit Unit = SizeUnit.Auto;
        public bool Json, Tree, Quiet, Progress, Rescan, Elevate, SelfTest, Drives, Docs;
        public List<string> Exports = new();
        public string? Shot;
        public string? GuiShot, GuiTheme, GuiView, GuiFind;
        public ReportKind? ReportFilter;

        public void SetColumns(IEnumerable<string> names)
        {
            var picked = new List<Column>();
            foreach (var name in names)
                if (Catalogue.TryGetValue(name.Trim(), out var col) && !picked.Contains(col)) picked.Add(col);
            if (picked.Count > 0) Columns = picked;
        }

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                switch (a)
                {
                    case "-disk": case "-scan": case "-path": case "--scan":
                        o.Paths.Add(Next(args, ref i)); break;

                    case "-sort":
                        o.Sort = Enum.TryParse<SortKey>(Next(args, ref i), true, out var k) ? k : SortKey.Size;
                        o.Ascending = o.Sort is SortKey.Name or SortKey.Path or SortKey.Ext;
                        o.SortAsked = true;
                        break;
                    case "-asc": o.Ascending = true; break;
                    case "-desc": o.Ascending = false; break;

                    case "-level": case "-where": o.Level = Math.Max(1, Int(Next(args, ref i), 1)); break;
                    case "-all": o.All = true; break;
                    case "-files": o.IncludeFiles = true; break;
                    case "-only-files": o.IncludeFiles = true; o.FilesOnly = true; break;
                    case "-limit": case "-top": o.Limit = Int(Next(args, ref i), 40); break;

                    case "-min-size": o.MinDisplay = Bytes(Next(args, ref i)); break;
                    case "-ext": o.Exts.Add(NormaliseExt(Next(args, ref i))); break;
                    case "-name": o.NameText = Next(args, ref i); break;
                    case "-since": o.Since = Date(Next(args, ref i)); break;
                    case "-before": o.Before = Date(Next(args, ref i)); break;

                    case "-cols":
                        o.SetColumns(Next(args, ref i).Split(','));
                        break;
                    case "-bytes": o.Unit = SizeUnit.Bytes; break;
                    case "-kb": o.Unit = SizeUnit.Kilobytes; break;
                    case "-mb": o.Unit = SizeUnit.Megabytes; break;
                    case "-gb": o.Unit = SizeUnit.Gigabytes; break;

                    case "-depth": o.Scan.MaxDepth = Math.Max(0, Int(Next(args, ref i), 0)); break;
                    case "-fold": o.Scan.MinFileBytes = Bytes(Next(args, ref i)); break;
                    case "-no-files": o.Scan.IncludeFiles = false; break;
                    case "-no-hidden": o.Scan.IncludeHidden = false; break;
                    case "-no-system": o.Scan.IncludeSystem = false; break;
                    case "-owner": o.Scan.FetchOwner = true; break;
                    case "-follow-junctions": o.Scan.FollowReparsePoints = true; break;

                    case "-report": o.ReportFilter = ParseReport(Next(args, ref i)); break;
                    case "-tree": o.Tree = true; break;
                    case "-json": o.Json = true; break;
                    case "-quiet": o.Quiet = true; break;
                    case "-progress": o.Progress = true; break;
                    case "-rescan": o.Rescan = true; break;
                    case "-export": case "-exp":
                        foreach (var f in Next(args, ref i).Split(';', StringSplitOptions.RemoveEmptyEntries)) o.Exports.Add(f);
                        break;
                    case "-shot": o.Shot = Next(args, ref i); break;
                    case "-gui": o.GuiShot = Next(args, ref i); break;
                    case "-theme": o.GuiTheme = Next(args, ref i); break;
                    case "-view": o.GuiView = Next(args, ref i); break;
                    case "-find": o.GuiFind = Next(args, ref i); break;
                    case "-drives": o.Drives = true; break;
                    case "-docs": o.Docs = true; break;
                    case "-selftest": o.SelfTest = true; break;
                    case "-admin": o.Elevate = true; break;

                    default:
                        if (a.StartsWith("-")) Console.Error.WriteLine($"sizels: unknown option {a}");
                        else o.Paths.Add(args[i]);
                        break;
                }
            }
            return o;
        }

        static string Next(string[] args, ref int i)
        {
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("sizels: that option needs a value");
                return "";
            }
            return args[++i];
        }

        static int Int(string s, int fallback) => int.TryParse(s, out int v) ? v : fallback;

        static DateTime? Date(string s)
        {
            if (DateTime.TryParse(s, out var d)) return d;
            Console.Error.WriteLine($"sizels: not a date: {s}");
            return null;
        }

        internal static string NormaliseExt(string s)
        {
            s = s.Trim().ToLowerInvariant();
            return s.StartsWith('.') ? s : "." + s;
        }

        internal static ReportKind? ParseReport(string s) => s.ToLowerInvariant() switch
        {
            "largest" or "largest-folders" => ReportKind.LargestFolders,
            "largest-files" or "files" => ReportKind.LargestFiles,
            "oldest" or "oldest-files" => ReportKind.OldestFiles,
            "newest" or "newest-files" => ReportKind.NewestFiles,
            "oldest-folders" => ReportKind.OldestFolders,
            "newest-folders" => ReportKind.NewestFolders,
            "longest" => ReportKind.LongestPaths,
            "empty" or "empty-folders" => ReportKind.EmptyFolders,
            "empty-files" => ReportKind.EmptyFiles,
            "types" or "extensions" => ReportKind.ByExtension,
            "duplicates" or "dups" => ReportKind.Duplicates,
            _ => UnknownReport(s),
        };

        static ReportKind? UnknownReport(string s)
        {
            Console.Error.WriteLine($"sizels: unknown report: {s}");
            return null;
        }

        static long Bytes(string s)
        {
            if (Format.TryBytes(s, out long v)) return v;
            Console.Error.WriteLine($"sizels: not a size: {s}");
            return 0;
        }
    }

    /// <summary>Opens the README that ships next to the exe. Docs travel with the
    /// tool, so the copy on PATH and the copy on a USB stick both explain themselves.</summary>
    static void OpenDocs()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "README.md"),
            Path.Combine(Environment.CurrentDirectory, "README.md"),
        };
        string? found = null;
        foreach (var c in candidates) if (File.Exists(c)) { found = c; break; }

        if (found is null)
        {
            Console.Error.WriteLine("sizels: README.md is not next to this exe. `sizels -help` lists every flag.");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(found) { UseShellExecute = true });
            Console.Error.WriteLine($"opened {found}");
        }
        catch (Exception e) { Console.Error.WriteLine($"could not open {found}: {e.Message}"); }
    }

    internal static void ListDrives(TextWriter to)
    {
        var rows = Drives.List();
        to.WriteLine("DRIVE  LABEL               TYPE         TOTAL        USED        FREE");
        foreach (var d in rows)
        {
            string label = (string.IsNullOrEmpty(d.Label) ? "Local Disk" : d.Label);
            if (label.Length > 18) label = label[..18];
            to.WriteLine(
                $"{d.Root}  {label.PadRight(18)}  {d.Type.PadRight(11)}  {Format.Size(d.Total).PadLeft(10)}  " +
                $"{Format.Size(d.Used).PadLeft(10)}  {Format.Size(d.Free).PadLeft(10)}{(d.Ready ? "" : "   (not ready)")}");
        }
    }

    /// <summary>Opens the real window, waits until it has finished scanning, saves a picture of
    /// it and closes. Uses none of the saved settings and changes none.</summary>
    static void GuiShot(Options o)
    {
        // The window takes a theme name in the same spelling as the settings file.
        string? Name(string? s) => string.IsNullOrEmpty(s) ? null : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
        ApplicationConfiguration.Initialize();
        using var form = new MainForm(new StartOptions(Name(o.GuiTheme), o.GuiView));
        form.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(400);   // the drive list arrives in the background
                foreach (var p in o.Paths)
                {
                    form.OpenPath(p);
                    while (form.IsBusy) await Task.Delay(50);
                }
                if (o.GuiFind is not null) form.Find(o.GuiFind);
                while (!form.IsSettled) await Task.Delay(50);
                await Task.Delay(700);
                using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(o.GuiShot!, System.Drawing.Imaging.ImageFormat.Png);
                Console.Error.WriteLine($"captured {o.GuiShot} ({form.Width}x{form.Height})");
            }
            catch (Exception e) { Console.Error.WriteLine($"gui capture failed: {e.Message}"); }
            form.Close();
        };
        System.Windows.Forms.Application.Run(form);
    }

    static void ElevateAndExit(string[] args)
    {
        try
        {
            var self = Environment.ProcessPath;
            if (self is null) { Console.Error.WriteLine("cannot determine own executable path"); return; }
            var start = new System.Diagnostics.ProcessStartInfo(self) { UseShellExecute = true, Verb = "runas" };
            foreach (var a in args.Where(a => a != "-admin")) start.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception e) { Console.Error.WriteLine($"elevation refused: {e.Message}"); }
    }

    // ---------------------------------------------------------------- help

    static void Help()
    {
        Console.WriteLine(
"""
sizels - disk space analyzer (SizeLS)

  sizels <path>... [options]
  sizels F:/                          top-level sizes on F:
  sizels -disk F:/ -disk D:\        several places at once
  sizels C:\Users -sort modified -level 2 -limit 30
  sizels D:\Games -all -only-files -sort size -limit 50 -export out.csv
  sizels E:\ -report duplicates
  sizels C:\ -tree -level 3

LIST WHERE (scope)
  -level <n>        rows at depth n below the root (default 1)
  -all              every folder (and file, with -files) at any depth
  -files            include files in the listing
  -only-files       files only
  -tree             indented tree instead of a flat table
  -limit <n>        rows to print, 0 = all (default 40)

SORT BY WHAT
  -sort size|pct|name|path|modified|created|accessed|files|folders|ext
  -asc / -desc      direction

FILTER
  -min-size 100MB   hide rows smaller than this
  -ext .mp4         only these extensions (repeat -ext)
  -name text        only rows whose name contains text
  -since 2026-01-01 modified on or after
  -before 2025-06-01 modified on or before

COLUMNS
  -cols size,pct,files,folders,modified,name     (default)
  available: size bytes pct files folders modified created accessed ext attrs owner type name path
  -bytes | -kb | -mb | -gb    fixed size units

SCANNING
  -depth <n>        stop descending at level n (sizes stay exact)
  -fold 10KB        files smaller than this are counted but get no row
  -no-files         folder sizes only (fastest)
  -no-hidden  -no-system  -owner  -follow-junctions
  -rescan           scan twice and report how many folders the second pass re-walked
  -admin            relaunch elevated (System Volume Information etc.)

REPORTS
  -report largest|largest-files|oldest|newest|oldest-folders|newest-folders|
          longest|empty|empty-files|types|duplicates

OUTPUT
  default           result only: no chatter while it works, then the final table
  -progress         live counts while scanning
  -quiet            table only, no summary line
  -json             JSON to stdout
  -export a.csv;b.xml;c.json    write files, {DATE} {TIME} allowed (alias -exp)
  -shot out.png     render treemap / bar / by-type / pie to an image

OTHER
  -drives         every drive: total, used, free
  -mcp            serve these as tools to an AI agent (stdin/stdout)
  -gui out.png [path] [-view list|map|types] [-theme light|dark]    picture of the window
  -docs           open the README that ships next to this exe
  -selftest       run the built-in checks
  -help           this screen
""");
    }

    // ---------------------------------------------------------------- self test

    static int _pass, _fail;

    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}{(detail.Length > 0 ? "  — " + detail : "")}");
    }

    /// <summary>
    /// Builds a throwaway tree in %TEMP% with known byte counts and checks the things
    /// that must be true: sizes, counts, lazy paths, progressive rescan, what-if
    /// arithmetic, save/load/compare, MaxDepth honesty, treemap geometry, the list
    /// view, and the CLI parser itself. Nothing outside the temp folder is touched.
    /// </summary>
    static void SelfTest()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sizels-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        ApplicationConfiguration.Initialize();   // before the first control is made
        Console.WriteLine($"SizeLS self-test\nscratch tree: {dir}\n");

        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "big", "deep"));
            Directory.CreateDirectory(Path.Combine(dir, "small"));
            Directory.CreateDirectory(Path.Combine(dir, "empty"));

            Write(Path.Combine(dir, "a.bin"), 1_000_000);
            Write(Path.Combine(dir, "b.bin"), 2_000);
            Write(Path.Combine(dir, "big", "c.bin"), 5_000_000);
            Write(Path.Combine(dir, "big", "deep", "d.dat"), 250_000);
            Write(Path.Combine(dir, "big", "deep", "e.dat"), 250_000);
            Write(Path.Combine(dir, "small", "f.bin"), 10);

            const long total = 1_000_000 + 2_000 + 5_000_000 + 250_000 + 250_000 + 10;

            var opt = new ScanOptions { IncludeFiles = true };
            using var engine = new ScanEngine(opt);
            var root = engine.Scan(dir);

            Check("total bytes", root.Size == total, $"{root.Size} vs expected {total}");
            Check("file count", root.FileCount == 6, $"{root.FileCount} vs 6");
            Check("folder count", root.DirCount == 4, $"{root.DirCount} vs 4");

            var deep = Find(root, "deep");
            Check("lazy path rebuilds correctly",
                deep is not null && deep.FullPath == Path.Combine(dir, "big", "deep"),
                deep?.FullPath ?? "(not found)");
            Check("nested folder size", deep?.Size == 500_000, $"{deep?.Size} vs 500000");

            var empty = Find(root, "empty");
            Check("empty folder is 0 bytes", empty?.Size == 0 && empty?.Children?.Count == 0);

            int refreshed = engine.Rescan(root);
            Check("rescan of an unchanged tree re-walks 0 folders", refreshed == 0, $"{refreshed}");

            Write(Path.Combine(dir, "small", "new.bin"), 999);
            refreshed = engine.Rescan(root);
            Check("rescan after a change re-walks the changed folder", refreshed > 0, $"{refreshed}");
            Check("total reflects the new file", root.Size == total + 999, $"{root.Size} vs {total + 999}");

            File.Delete(Path.Combine(dir, "big", "c.bin"));
            engine.Rescan(root);
            Check("rescan notices a deleted file", root.Size == total + 999 - 5_000_000,
                $"{root.Size} vs {total + 999 - 5_000_000}");

            var whatIf = new WhatIf();
            var big = Find(root, "big")!;
            long bigSize = big.Size;
            whatIf.Add(big);
            whatIf.Add(Find(root, "deep")!);   // already covered by an ancestor -> ignored
            Check("what-if totals a subtree once",
                whatIf.FreedBytes == bigSize && whatIf.Count == 1,
                $"{whatIf.FreedBytes} vs {bigSize}, {whatIf.Count} entries");

            string proj = Path.Combine(dir, "scan.psize");
            var before = new ScanProject { Roots = new List<FsNode> { root } };
            before.Save(proj);
            var loaded = ScanProject.Load(proj);
            Check("saved scan reloads with the same total", loaded.Total == root.Size, $"{loaded.Total} vs {root.Size}");
            Check("reloaded paths still rebuild",
                Find(loaded.Roots[0], "deep")?.FullPath == Path.Combine(dir, "big", "deep"));

            Write(Path.Combine(dir, "big", "fat.bin"), 3_000_000);
            using var engine2 = new ScanEngine(opt);
            var after = engine2.Scan(dir);
            var growth = Compare.Run(loaded, new ScanProject { Roots = new List<FsNode> { after } }, 100);
            Check("compare finds the new file as growth",
                growth.Any(g => g.Path.EndsWith("fat.bin") && g.Delta == 3_000_000),
                $"{growth.Count} changed rows");

            using var engine4 = new ScanEngine(new ScanOptions { IncludeFiles = true });
            var fullNow = engine4.Scan(dir);
            using var engine3 = new ScanEngine(new ScanOptions { IncludeFiles = true, MaxDepth = 1 });
            var capped = engine3.Scan(dir);
            Check("MaxDepth keeps sizes correct", capped.Size == fullNow.Size, $"{capped.Size} vs {fullNow.Size}");

            var rects = new List<System.Drawing.RectangleF>();
            var cellAreas = new List<double> { 10000, 4000, 2000, 1000, 1000, 1000, 1000 };
            ChartControl.Squarify(cellAreas, new System.Drawing.RectangleF(0, 0, 200, 100), rects);
            double covered = rects.Sum(r => r.Width * r.Height);
            Check("treemap tiles the whole rectangle",
                rects.Count == cellAreas.Count && Math.Abs(covered - 20_000) < 1,
                $"{rects.Count} cells, {covered:0.#} of 20000 px");
            Check("treemap cells stay inside the rectangle",
                rects.All(r => r.X >= -0.01 && r.Y >= -0.01 && r.X + r.Width <= 200.01 && r.Y + r.Height <= 100.01));
            double worstAspect = rects.Max(r => Math.Max(r.Width, r.Height) / Math.Max(0.01, Math.Min(r.Width, r.Height)));
            Check("treemap cells are not slivers", worstAspect < 6, $"worst aspect ratio {worstAspect:0.0}:1");

            var hits = Reports.Find(root, "DEEP", 100);
            Check("find looks at every depth, any case", hits.Count == 1 && hits[0].Name == "deep", $"{hits.Count}");

            using var view = new SizeList();
            view.ShowFolder(root);
            Check("list shows what is directly inside", view.Count == root.Children!.Count, $"{view.Count} of {root.Children.Count}");
            Check("a fresh list opens biggest-first, not 0 B first", view.Rows[0].Size >= view.Rows[^1].Size,
                $"first {view.Rows[0].Size}, last {view.Rows[^1].Size}");
            var bigNow = Find(root, "big")!;
            var order = root.Children.ToList();
            view.Toggle(bigNow);
            Check("opening a folder in place lists its contents under it",
                view.Count == root.Children.Count + bigNow.Children!.Count
                && view.Rows[view.Rows.ToList().IndexOf(bigNow) + 1].Parent == bigNow);
            view.Toggle(bigNow);
            view.SortBy(Col.Name);
            Check("sorting by name puts the first name first", view.Rows[0].Name == "a.bin", view.Rows[0].Name);
            view.SortBy(Col.Size);
            Check("sorting by size is descending", view.Rows[0].Size >= view.Rows[^1].Size);
            Check("sorting the list leaves the scan itself alone", root.Children.SequenceEqual(order));
            Check("every column has a value to show",
                Enum.GetValues<Col>().All(c => c == Col.Note || view.Cell(c, bigNow).Length > 0));

            // A file that only grew: same names, same folder time.
            string grows = Path.Combine(dir, "small", "f.bin");
            var folderTime = Directory.GetLastWriteTime(Path.Combine(dir, "small"));
            using var engine5 = new ScanEngine(opt);
            var growing = engine5.Scan(dir);
            long had = growing.Size;
            using (var fs = new FileStream(grows, FileMode.Append)) fs.Write(new byte[500]);
            Directory.SetLastWriteTime(Path.Combine(dir, "small"), folderTime);
            engine5.Rescan(growing);
            Check("rescan notices a file that only grew", growing.Size == had + 500, $"{growing.Size - had} of 500 bytes");

            var deepNode = Find(growing, "deep")!;
            Write(Path.Combine(dir, "top.bin"), 10);
            engine5.Rescan(growing);
            Check("a new file at the top keeps what is known below", ReferenceEquals(deepNode, Find(growing, "deep")));

            using var foldEngine = new ScanEngine(new ScanOptions { MinFileBytes = 5000 });
            var folded = foldEngine.Scan(dir);
            long foldedSize = folded.Size;
            Check("small files kept out of the list still count", foldedSize == growing.Size && folded.FileCount == growing.FileCount,
                $"{foldedSize} vs {growing.Size}");
            Check("rescan with small files grouped changes nothing", foldEngine.Rescan(folded) == 0 && folded.Size == foldedSize);

            using var dirsOnly = new ScanEngine(new ScanOptions { IncludeFiles = false });
            var noFiles = dirsOnly.Scan(dir);
            Check("-no-files still measures the files", noFiles.Size == growing.Size, $"{noFiles.Size} vs {growing.Size}");

            var gone = Find(growing, "big")!;
            long left = growing.Size - gone.Size;
            int filesLeft = growing.FileCount - gone.FileCount, dirsLeft = growing.DirCount - gone.DirCount - 1;
            MainForm.Detach(gone);
            Check("removing a folder corrects size and both counts",
                growing.Size == left && growing.FileCount == filesLeft && growing.DirCount == dirsLeft);

            Check("a shrink is shown with its sign", Format.Change(-2048) == "-2.00 KB", Format.Change(-2048));
            Check("one spelling per folder", ScanEngine.NormaliseRoot("f:/games/") == "f:\\games" && ScanEngine.NormaliseRoot("F:") == "F:\\");
            Check("path length matches the path", deepNode.PathLength() == deepNode.FullPath.Length);

            string Ask(string tool, string json) => Mcp.Answer(tool, (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json)!, default);
            string at = System.Text.Json.JsonSerializer.Serialize(dir);
            string first = Ask("sizes", $"{{\"path\":{at}}}"), again = Ask("find", $"{{\"path\":{at},\"ext\":\"dat\",\"only\":\"files\"}}");
            Check("ai: sizes lists the contents", first.Contains("Scanned in") && first.Contains("big"));
            Check("ai: a second question uses the same scan", again.Contains("From a scan") && again.Contains("d.dat") && again.Contains("e.dat"));
            string? refused = null;
            try { Ask("find", $"{{\"path\":{at}}}"); } catch (ArgumentException e) { refused = e.Message; }
            Check("ai: find without a condition explains itself", refused?.StartsWith("Give at least one") == true);

            CheckWindow(dir);

            // The CLI parser: the flags that matter, checked without scanning.
            var parsed = Options.Parse(new[] { "F:/", "-sort", "modified", "-level", "2", "-limit", "30",
                                               "-export", "a.csv;b.json", "-only-files", "-since", "2026-01-01" });
            Check("cli: positional path", parsed.Paths.Count == 1 && parsed.Paths[0] == "F:/");
            Check("cli: -sort modified", parsed.Sort == SortKey.Modified && !parsed.Ascending);
            Check("cli: -level 2", parsed.Level == 2);
            Check("cli: -limit 30", parsed.Limit == 30);
            Check("cli: -export splits on ';'", parsed.Exports.Count == 2 && parsed.Exports[1] == "b.json");
            Check("cli: -only-files", parsed.FilesOnly && parsed.IncludeFiles);
            Check("cli: -since parses a date", parsed.Since == new DateTime(2026, 1, 1));

            var parsed2 = Options.Parse(new[] { "-disk", "D:\\", "-disk", "E:\\", "-asc", "-cols", "name,size,path" });
            Check("cli: repeated -disk", parsed2.Paths.Count == 2);
            Check("cli: -asc", parsed2.Ascending);
            Check("cli: -cols picks three", parsed2.Columns.Count == 3 && parsed2.Columns[0].Header == "NAME");

            Check("cli: -sort name defaults ascending",
                Options.Parse(new[] { "C:", "-sort", "name" }).Ascending);
            Check("cli: -sort size defaults descending",
                !Options.Parse(new[] { "C:", "-sort", "size" }).Ascending);

            Console.WriteLine($"\n{_pass} passed, {_fail} failed");
            if (_fail > 0) Environment.ExitCode = 1;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>
    /// Drives the real window, off screen: scan, go in, back, forward, up, search, report,
    /// stop. These are the things that broke before without any test noticing.
    /// </summary>
    static void CheckWindow(string dir)
    {
        using var form = new MainForm(new StartOptions())
        {
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-20000, -20000),
            ShowInTaskbar = false,
        };
        string big = Path.Combine(dir, "big"), deep = Path.Combine(big, "deep");
        Exception? broke = null;
        form.Shown += async (_, _) =>
        {
            async Task Settle()
            {
                await Task.Delay(30);
                for (int i = 0; i < 400 && !form.IsSettled; i++) await Task.Delay(25);
            }
            try
            {
                form.OpenPath(dir);
                await Settle();
                Check("window: scan opens the folder", form.CurrentPath == dir, form.CurrentPath);
                form.OpenPath(deep);
                Check("window: a path inside a scan opens without scanning", form.CurrentPath == deep && !form.IsBusy);
                form.GoUp();
                Check("window: up", form.CurrentPath == big);
                form.GoBack();
                Check("window: back", form.CurrentPath == deep);
                form.GoForward();
                Check("window: forward", form.CurrentPath == big);
                form.GoBack(); form.GoBack();
                Check("window: back twice", form.CurrentPath == dir);

                form.Find("e.dat");
                await Settle();
                Check("window: find reaches files deep down", form.List.Count == 1 && form.List.Rows[0].Name == "e.dat", $"{form.List.Count}");
                form.Find("");
                Check("window: clearing find brings the folder back", form.List.Count > 1);

                form.ShowReport(ReportKind.LargestFiles);
                await Settle();
                Check("window: report", form.ReportTitle == "Largest files" && form.List.Count > 1);
                form.GoBack();
                Check("window: back leaves the report", form.ReportTitle is null && form.CurrentPath == dir);

                form.QuickRescan();
                await Settle();
                Check("window: quick rescan stays on the same folder", form.CurrentPath == dir && form.List.Count > 1);

                form.ScanPath(big);
                form.Stop();
                await Settle();
                form.OpenPath(Path.Combine(dir, "small"));
                form.ScanPath(Path.Combine(dir, "small"));
                await Settle();
                Check("window: scanning works again after Stop", !form.IsBusy && form.CurrentPath == Path.Combine(dir, "small"), form.CurrentPath);
            }
            catch (Exception e) { broke = e; }
            form.Close();
        };
        System.Windows.Forms.Application.Run(form);
        Check("window: no errors", broke is null, broke?.ToString() ?? "");
    }

    static void Write(string path, int bytes)
    {
        using var fs = File.Create(path);
        var buf = new byte[Math.Min(bytes, 64 * 1024)];
        long left = bytes;
        while (left > 0) { int n = (int)Math.Min(buf.Length, left); fs.Write(buf, 0, n); left -= n; }
    }

    static FsNode? Find(FsNode root, string name)
    {
        FsNode? hit = null;
        Reports.Walk(root, n => { if (hit is null && n.Name == name) hit = n; });
        return hit;
    }
}
