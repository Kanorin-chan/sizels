using SizeLS.Model;
using SizeLS.Scan;
using SizeLS.Util;

namespace SizeLS.UI;

/// <summary>For the self-test and `-gui`: start without reading or writing the saved settings.</summary>
public sealed record StartOptions(string? Theme = null, string? View = null);

/// <summary>
/// The window: drives on the left, one folder on the right. The heading says how big it
/// is, and everything that is not needed every time lives behind the one menu button.
/// </summary>
public sealed class MainForm : Form
{
    /// <summary>One place in the history: a folder, or a report made from it. Kept by path, so
    /// it still works after a rescan replaced the nodes.</summary>
    sealed record Place(string Path, string? Title = null, List<FsNode>? Rows = null, long Total = 0, Col[]? Extra = null);

    static readonly string[] ViewNames = { "List", "Map", "Types" };

    readonly bool _temporary;
    readonly AppSettings _cfg;
    readonly ScanOptions _opt = new();
    readonly WhatIf _whatIf = new();
    readonly List<FsNode> _roots = new();
    readonly List<string> _folders = new();
    readonly List<Place> _back = new(), _forward = new();
    readonly Queue<string> _waiting = new();

    Theme _theme;
    SizeUnit _unit;
    int _view;

    Place? _place;
    FsNode? _current;
    List<DriveInfoRow> _drives = new();

    ScanEngine? _engine;
    string _scanPath = "";
    long _scanUsed;                       // bytes in use on the drive being scanned, 0 = no known end
    CancellationTokenSource? _job;        // a running report or file action
    string _jobText = "";
    CancellationTokenSource? _finding, _counting;
    string _find = "";
    string _message = "";
    string? _hovered;

    readonly IconButton _btnBack = new(Icons.Back, "Back (Alt+Left)");
    readonly IconButton _btnForward = new(Icons.Forward, "Forward (Alt+Right)");
    readonly IconButton _btnUp = new(Icons.Up, "Up one folder (Backspace)");
    readonly IconButton _btnScan = new(Icons.Rescan, "Scan again (F5)");
    readonly IconButton _btnAdmin = new(Icons.Admin, "Restart as administrator");
    readonly IconButton _btnMore = new(Icons.More, "More");
    readonly PathBar _path = new();
    readonly FindBox _findBox = new();
    readonly Heading _heading = new();
    readonly Sidebar _side = new();
    readonly SizeList _list = new();
    readonly ChartControl _chart = new();
    readonly ToolTip _tip = new() { InitialDelay = 250, ReshowDelay = 50, OwnerDraw = true };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    readonly System.Windows.Forms.Timer _messageOver = new() { Interval = 7000 };
    ContextMenuStrip _more = new();

    public MainForm(StartOptions? temporary = null)
    {
        _temporary = temporary is not null;
        _cfg = _temporary ? new AppSettings() : AppSettings.Load();
        if (temporary?.Theme is not null) _cfg.Theme = temporary.Theme;
        if (temporary?.View is not null) _cfg.View = temporary.View;

        _opt.IncludeFiles = _cfg.IncludeFiles;
        _opt.IncludeHidden = _cfg.IncludeHidden;
        _opt.IncludeSystem = _cfg.IncludeSystem;
        _opt.FollowReparsePoints = _cfg.FollowReparsePoints;
        _opt.FetchOwner = _cfg.FetchOwner;
        _opt.MaxDepth = _cfg.MaxDepth;
        _opt.MinFileBytes = _cfg.MinFileBytes;
        _folders.AddRange(_cfg.Folders.Where(f => !string.IsNullOrWhiteSpace(f)));
        _theme = Theme.For(_cfg.Theme);
        _unit = Enum.TryParse<SizeUnit>(_cfg.Unit, out var u) ? u : SizeUnit.Auto;
        _view = Math.Max(0, Array.FindIndex(ViewNames, v => v.Equals(_cfg.View, StringComparison.OrdinalIgnoreCase)));

        Text = AppName;
        Font = new Font("Segoe UI", 9.75f);
        AutoScaleMode = AutoScaleMode.None;   // laid out by hand below, for whatever screen it is on
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AllowDrop = true;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        MinimumSize = LogicalToDeviceUnits(new Size(720, 420));
        var screen = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1280, 720);
        ClientSize = new Size(
            Math.Min(LogicalToDeviceUnits(_cfg.WindowWidth), screen.Width * 95 / 100),
            Math.Min(LogicalToDeviceUnits(_cfg.WindowHeight), screen.Height * 90 / 100));
        if (_cfg.Maximized) WindowState = FormWindowState.Maximized;

        Controls.AddRange(new Control[] { _side, _btnBack, _btnForward, _btnUp, _path, _btnAdmin, _btnScan, _findBox, _btnMore, _heading, _list, _chart });
        for (int i = 0; i < Controls.Count; i++) Controls[i].TabIndex = i;

        _list.SetUnit(_unit);
        _list.SavedColumns = _cfg.Columns;
        _list.IsMarked = _whatIf.Covers;
        _list.ContextMenuStrip = new ContextMenuStrip();
        _list.ContextMenuStrip.Opening += (_, e) => e.Cancel = !FillRowMenu(_list.ContextMenuStrip);
        _side.ContextMenuStrip = new ContextMenuStrip();
        _side.ContextMenuStrip.Opening += (_, e) => e.Cancel = !FillSideMenu(_side.ContextMenuStrip);

        _btnBack.Click += (_, _) => GoBack();
        _btnForward.Click += (_, _) => GoForward();
        _btnUp.Click += (_, _) => GoUp();
        _btnScan.Click += (_, _) => { if (Busy) Stop(); else Rescan(); };
        _btnAdmin.Visible = !Admin.Is;
        _btnAdmin.Click += (_, _) => RestartAsAdmin();
        _btnMore.Click += (_, _) => ShowMore();
        _path.Picked += n => Go(n);
        _path.Entered += OpenPath;
        _findBox.Changed += Find;
        _findBox.Down += () => { _list.Focus(); if (_list.Count > 0) _list.SelectNode(_list.Rows[0]); };
        _side.Picked += e => { if (e.Path.Length == 0) PickFolder(); else OpenPath(e.Path); };
        _list.Opened += OpenNode;
        _chart.Picked += OpenFromChart;
        _chart.Hovered += what => { _hovered = what; UpdateHeading(); };
        _list.SideButton += SideButton;
        _chart.SideButton += SideButton;
        _side.SideButton += SideButton;
        _heading.TabPicked += SetView;

        foreach (var b in new[] { _btnBack, _btnForward, _btnUp, _btnAdmin, _btnScan, _btnMore })
            b.MouseEnter += (_, _) => _tip.SetToolTip(b, b.AccessibleName);
        _tip.Popup += (_, e) =>
        {
            var s = TextRenderer.MeasureText(_tip.GetToolTip(e.AssociatedControl!), Font);
            e.ToolTipSize = new Size(s.Width + LogicalToDeviceUnits(12), s.Height + LogicalToDeviceUnits(8));
        };
        _tip.Draw += (_, e) =>
        {
            using (var b = new SolidBrush(_theme.Text)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, Font, e.Bounds, _theme.Window,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };

        _tick.Tick += (_, _) => { UpdateHeading(); if (_engine is not null) UpdateSide(); };
        _messageOver.Tick += (_, _) => { _messageOver.Stop(); _message = ""; UpdateHeading(); };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Link : DragDropEffects.None;
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] dropped) return;
            foreach (var p in dropped) OpenPath(Directory.Exists(p) ? p : Path.GetDirectoryName(p) ?? "");
        };
        Shown += (_, _) => { RefreshDrives(); if (_place is null) _side.Focus(); };
        FormClosing += (_, _) => { Stop(); SaveSettings(); };

        ApplyTheme();
        UpdateButtons();
        UpdateHeading();
        ShowPane();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); _theme.ApplyTitleBar(this); }

    void SaveSettings()
    {
        if (_temporary) return;
        _cfg.Folders = _folders.ToList();
        _cfg.Unit = _unit.ToString();
        _cfg.View = ViewNames[_view];
        _cfg.Columns = _list.SavedColumns;
        _cfg.IncludeFiles = _opt.IncludeFiles;
        _cfg.IncludeHidden = _opt.IncludeHidden;
        _cfg.IncludeSystem = _opt.IncludeSystem;
        _cfg.FollowReparsePoints = _opt.FollowReparsePoints;
        _cfg.FetchOwner = _opt.FetchOwner;
        _cfg.MaxDepth = _opt.MaxDepth;
        _cfg.MinFileBytes = _opt.MinFileBytes;
        _cfg.Maximized = WindowState == FormWindowState.Maximized;
        if (WindowState == FormWindowState.Normal)
        {
            _cfg.WindowWidth = ClientSize.Width * 96 / DeviceDpi;
            _cfg.WindowHeight = ClientSize.Height * 96 / DeviceDpi;
        }
        _cfg.Save();
    }

    // ------------------------------------------------------------------ layout and look

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int S(int v) => LogicalToDeviceUnits(v);
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;

        int side = Math.Min(S(230), w / 3), bar = S(48), b = S(34), top = (bar - b) / 2;
        _side.SetBounds(0, 0, side, h);
        int x = side + S(8);
        foreach (var btn in new[] { _btnBack, _btnForward, _btnUp }) { btn.SetBounds(x, top, b, b); x += b; }
        int right = w - S(8) - b;
        _btnMore.SetBounds(right, top, b, b);
        int find = Math.Min(S(200), (w - side) / 4);
        right -= find + S(6);
        _findBox.SetBounds(right, top + S(2), find, b - S(4));
        right -= b + S(6);
        _btnScan.SetBounds(right, top, b, b);
        if (!Admin.Is) _btnAdmin.SetBounds(right -= b, top, b, b);
        _path.SetBounds(x + S(6), top, Math.Max(S(40), right - x - S(12)), b);

        _heading.SetBounds(side, bar, w - side, S(72));
        int y = _heading.Bottom + S(4);
        _list.SetBounds(side, y, w - side, h - y);
        _chart.SetBounds(side, y, w - side, h - y);
    }

    void ApplyTheme()
    {
        BackColor = _theme.Window;
        ForeColor = _theme.Text;
        foreach (Control c in Controls) if (c is Painted p) p.ApplyTheme(_theme);
        foreach (var m in new[] { _more, _list.ContextMenuStrip!, _side.ContextMenuStrip! }) Dress(m);
        if (IsHandleCreated) _theme.ApplyTitleBar(this);
    }

    void Dress(ContextMenuStrip m)
    {
        m.Renderer = new FlatMenu(_theme);
        m.Font = Font;
    }

    void SetView(int view)
    {
        _view = view;
        ShowPane();
        ShowPlace(keepPlace: true);
    }

    /// <summary>Map and Types describe a folder. Search results and reports are always a list.</summary>
    void ShowPane()
    {
        bool list = _view == 0 || _current is null || _place?.Rows is not null || _find.Length > 0;
        // The three views describe a folder, so they appear with one.
        _heading.Tabs(_view, _current is null ? Array.Empty<string>() : ViewNames);
        _list.EmptyText = _find.Length > 0 || _place?.Rows is not null || _engine is not null ? ""
            : _current is null ? "Pick a drive on the left to see what is filling it. You can also drop a folder here."
            : _current.Error ? Admin.Is ? "Windows does not allow reading this folder." : "Windows does not allow reading this folder without administrator rights." : "This folder is empty.";
        _list.Visible = list;
        _chart.Visible = !list;
    }

    // ------------------------------------------------------------------ heading and sidebar

    bool Busy => _engine is not null || _job is not null;

    void Say(string text)
    {
        _message = text;
        _messageOver.Stop();
        _messageOver.Start();
        UpdateHeading();
    }

    void UpdateHeading()
    {
        double progress = _engine is null && _job is null ? -1
            : _engine is not null && _scanUsed > 0 ? Math.Min(0.99, (double)_engine.Stats.Bytes / _scanUsed) : -2;

        string big, line;
        if (_current is null)
        {
            big = _engine is null ? "" : Format.Size(_engine.Stats.Bytes);
            line = "";
        }
        else if (_find.Length > 0 || _place?.Title is not null)
        {
            big = _find.Length > 0 ? $"\u201C{_find}\u201D" : _place!.Title!;
            line = _list.Count == 0 && _finding is null
                ? $"Nothing found in {_current.FullPath}"
                : $"{(_list.Count >= _cfg.ReportLimit ? "First " : "")}{Format.Count(_list.Count)} found in {_current.FullPath}";
        }
        else
        {
            big = Format.Size(_current.Size, _unit);
            line = $"{Format.Count(_current.FileCount)} files in {Format.Count(_current.DirCount)} folders";
        }

        if (_whatIf.Count > 0 && _current is not null)
            line = $"{Format.Size(_whatIf.FreedBytes)} would be freed by the {(_whatIf.Count == 1 ? "marked item" : $"{_whatIf.Count} marked items")}";
        if (_engine is not null)
            line = $"Scanning {_scanPath}, {Format.Count(_engine.Stats.Files)} files" + (_current is null ? "" : $", {Format.Size(_engine.Stats.Bytes)}");
        if (_job is not null) line = _jobText;
        if (_hovered is not null) line = _hovered;
        if (_message.Length > 0) line = _message;
        _heading.Set(big, line, progress);
        Text = _current is null ? AppName : $"{_current.FullPath} - {AppName}";
    }

    void UpdateButtons()
    {
        _btnBack.Enabled = _back.Count > 0;
        _btnForward.Enabled = _forward.Count > 0;
        _btnUp.Enabled = _current?.Parent is not null || _place?.Rows is not null || _find.Length > 0;
        _btnScan.Enabled = Busy || _current is not null;
        _btnScan.Set(Busy ? Icons.Stop : Icons.Rescan, Busy ? "Stop (Esc)" : "Scan again (F5)");
    }

    void UpdateSide()
    {
        string State(string path) =>
            Same(path, _scanPath) && _engine is not null
                ? _scanUsed > 0 ? $"{Math.Min(99, _engine.Stats.Bytes * 100 / _scanUsed)}%" : "scanning"
                : _waiting.Any(w => Same(w, path)) ? "waiting" : "";

        var items = new List<Sidebar.Entry>();
        foreach (var d in _drives)
            items.Add(new() { Path = d.Root, Drive = d, Title = $"{d.Root.TrimEnd('\\')}  {d.Label}".TrimEnd(), State = State(d.Root) });
        foreach (var f in _folders)
            items.Add(new()
            {
                Path = f, Title = Path.GetFileName(f) is { Length: > 0 } name ? name : f, State = State(f),
                Size = _roots.Find(r => Same(r.FullPath, f))?.Size ?? -1,
            });
        items.Add(new() { Title = "Scan a folder\u2026" });
        _side.Show(items, _current is null ? _scanPath : RootOf(_current).FullPath);
    }

    /// <summary>In the background: a sleeping disk or a dead network drive can take seconds to answer.</summary>
    async void RefreshDrives()
    {
        try { _drives = await Task.Run(Drives.List); } catch { return; }
        if (!IsDisposed) UpdateSide();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        const int WM_DEVICECHANGE = 0x0219;
        if (m.Msg == WM_DEVICECHANGE && Visible) RefreshDrives();   // a USB stick came or went
    }

    /// <summary>What the title bar says: the one place that shows we are administrator.</summary>
    static readonly string AppName = Admin.Is ? "SizeLS (administrator)" : "SizeLS";

    internal const string WindowFlag = "-window";

    /// <summary>What to start again with: the folder being scanned, else the one on screen.</summary>
    internal string[] RestartArgs()
    {
        string path = _engine is not null ? _scanPath : _current?.FullPath ?? "";
        return path.Length > 0 ? new[] { WindowFlag, path } : new[] { WindowFlag };
    }

    /// <summary>Rights cannot be added to a running program, so a new one takes over. This window
    /// stays when the answer to Windows' question is no.</summary>
    void RestartAsAdmin()
    {
        SaveSettings();   // the new window reads them while this one is still closing
        string? failed = Admin.Restart(RestartArgs());
        if (failed is null) Close();
        else if (failed.Length > 0) Say($"Could not restart as administrator: {failed}");
    }

    // ------------------------------------------------------------------ scanning

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static FsNode RootOf(FsNode n)
    {
        while (n.Parent is not null) n = n.Parent;
        return n;
    }

    /// <summary>The node for a path, if something already scanned contains it.</summary>
    FsNode? Known(string path)
    {
        foreach (var root in _roots.OrderByDescending(r => r.FullPath.Length))
            if (root.At(path) is { } n) return n;
        return null;
    }

    void PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Folder to scan", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) OpenPath(dlg.SelectedPath);
    }

    /// <summary>Show a path: straight away if it was scanned already, otherwise scan it.</summary>
    internal void OpenPath(string path)
    {
        path = ScanEngine.NormaliseRoot(path);
        if (path.Length == 0) return;
        if (Known(path) is { IsDirectory: true, Capped: false } n) { Go(n); return; }
        if (File.Exists(path)) path = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(path)) { Say($"There is no folder at {path}"); return; }
        ScanPath(path);
    }

    internal async void ScanPath(string path)
    {
        // One at a time: two scans would fight over the same disk and both be slower.
        if (Busy)
        {
            if (!Same(path, _scanPath) && !_waiting.Any(w => Same(w, path))) _waiting.Enqueue(path);
            UpdateSide();
            return;
        }

        var before = _place;
        BeginScan(path);
        var engine = _engine!;
        FsNode? root = null;
        string? error = null;
        try { root = await Task.Run(() => engine.Scan(path)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { error = e.Message; }
        EndScan(engine);
        if (IsDisposed) return;

        if (root is not null)
        {
            bool sameRoot = _roots.RemoveAll(r => Same(r.FullPath, path)) > 0;
            _roots.Add(root);
            if (!path.EndsWith(":\\"))
            {
                _folders.RemoveAll(f => Same(f, path));
                _folders.Add(path);
                if (_folders.Count > 8) _folders.RemoveAt(0);
            }
            _whatIf.Refresh(Known);
            // Do not pull someone away from what they opened while this was running.
            if (_place == before && !sameRoot) Go(root);
            else if (sameRoot) Relocate();
            long n = engine.Stats.Errors;
            string denied = n == 0 ? "" : (n == 1 ? "1 folder " : $"{Format.Count(n)} folders ")
                + (Admin.Is ? "could not be read" : n == 1 ? "needs administrator rights" : "need administrator rights")
                + (n == 1 ? " and is not counted" : " and are not counted");
            if (denied.Length > 0) Say(denied);
            SaveSettings();
        }
        else Say(error is null ? "Stopped" : $"Could not scan {path}: {error}");
        Next();
    }

    void BeginScan(string path)
    {
        _engine = new ScanEngine(_opt.Clone());
        _scanPath = path;
        _scanUsed = path.EndsWith(":\\") ? _drives.Find(d => Same(d.Root, path)).Used : 0;
        _message = "";
        _tick.Start();
        Redraw();
    }

    void EndScan(ScanEngine engine)
    {
        _engine = null;
        _scanPath = "";
        _tick.Stop();
        engine.Dispose();
        if (IsDisposed) return;
        Redraw();
        RefreshDrives();
    }

    void Redraw()
    {
        ShowPane();
        UpdateButtons();
        UpdateHeading();
        UpdateSide();
        _list.Invalidate();
    }

    void Next()
    {
        if (_waiting.Count > 0 && !Busy) ScanPath(_waiting.Dequeue());
        UpdateSide();
    }

    internal void Stop()
    {
        _waiting.Clear();
        _engine?.Cancel();
        _job?.Cancel();
        _finding?.Cancel();
        _counting?.Cancel();
    }

    void Rescan()
    {
        if (_current is not null) ScanPath(RootOf(_current).FullPath);
    }

    /// <summary>Only folders whose contents changed are read again.</summary>
    internal async void QuickRescan()
    {
        if (_current is null || Busy) return;
        var root = RootOf(_current);
        BeginScan(root.FullPath);
        _scanUsed = 0;
        var engine = _engine!;
        int changed = -1;
        string? error = null;
        try { changed = await Task.Run(() => engine.Rescan(root)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { error = e.Message; }
        EndScan(engine);
        if (IsDisposed) return;
        _whatIf.Refresh(Known);
        Relocate();
        Say(error ?? (changed < 0 ? "Stopped" : changed == 0 ? "Nothing changed" : $"{Format.Count(changed)} folders had changes"));
        Next();
    }

    // ------------------------------------------------------------------ moving around

    void Go(FsNode n) => Go(new Place(n.FullPath));

    void Go(Place to)
    {
        if (_place is not null && (_place.Rows is not null || to.Rows is not null || !Same(_place.Path, to.Path))) _back.Add(_place);
        _forward.Clear();
        Arrive(to);
    }

    void Arrive(Place to)
    {
        ClearFind();
        _place = to;
        _hovered = null;
        ShowPlace(keepPlace: false);
        if (!_path.Editing && _list.Visible) _list.Focus();
    }

    void ClearFind()
    {
        _finding?.Cancel();
        _finding = null;
        _find = "";
        _findBox.Reset();
    }

    void ShowPlace(bool keepPlace)
    {
        if (_place is null) { UpdateButtons(); return; }
        _current = Known(_place.Path) ?? _current;
        _path.Show(_current);
        if (_find.Length == 0)
        {
            if (_place.Rows is not null)
            {
                if (!keepPlace) _list.ShowRows(_place.Rows, _place.Total, _place.Extra ?? Array.Empty<Col>());
                else _list.Reload(null);
            }
            else if (keepPlace) _list.Reload(_current);
            else _list.ShowFolder(_current);
        }
        else if (keepPlace) _list.Reload(null);   // search results, minus what was just deleted
        ShowPane();
        if (_chart.Visible)
        {
            _chart.Mode = _view == 2 ? ChartMode.ByType : ChartMode.Treemap;
            _chart.Show(_current);
            if (_view == 2) CountTypes();
        }
        UpdateButtons();
        UpdateHeading();
        UpdateSide();
    }

    /// <summary>The tree changed under us: stay on the same folder, or the nearest one still there.</summary>
    void Relocate()
    {
        if (_place is null) return;
        string path = _place.Path;
        while (Known(path) is null && Path.GetDirectoryName(path) is { Length: > 0 } up) path = up;
        bool same = Same(path, _place.Path);
        if (_place.Rows is null && !same) _place = new Place(path);
        _current = Known(path);
        if (_current is null) { _place = null; _list.ShowFolder(null); _path.Show(null); ShowPane(); UpdateButtons(); UpdateHeading(); return; }
        ShowPlace(keepPlace: same);
    }

    async void CountTypes()
    {
        _counting?.Cancel();
        var stop = _counting = new CancellationTokenSource();
        var folder = _current;
        if (folder is null) return;
        try
        {
            var types = await Task.Run(() => Reports.Run(new[] { folder }, ReportKind.ByExtension, 200, stop.Token), stop.Token);
            if (!stop.IsCancellationRequested && !IsDisposed) _chart.SetTypes(types);
        }
        catch (OperationCanceledException) { }
    }

    internal void GoBack() => Step(_back, _forward);
    internal void GoForward() => Step(_forward, _back);

    void Step(List<Place> from, List<Place> to)
    {
        // Skip places that no longer exist (deleted, or forgotten).
        while (from.Count > 0)
        {
            var next = from[^1];
            from.RemoveAt(from.Count - 1);
            if (Known(next.Path) is null) continue;
            if (_place is not null) to.Add(_place);
            Arrive(next);
            return;
        }
        UpdateButtons();
    }

    internal void GoUp()
    {
        if (_current is null) return;
        if (_place?.Rows is not null || _find.Length > 0) { Go(_current); return; }
        if (_current.Parent is null) return;
        var from = _current;
        Go(_current.Parent);
        _list.SelectNode(from);   // so you can see where you came from
    }

    void SideButton(MouseButtons b) { if (b == MouseButtons.XButton1) GoBack(); else GoForward(); }

    void OpenNode(FsNode n)
    {
        if (n.FullPath.Length == 0) { ShowType(n); return; }
        if (!n.IsDirectory) { Shell.Open(Item(n)); return; }
        if (n.Capped) { ScanPath(n.FullPath); return; }   // left closed by the depth limit
        if (Known(n.FullPath) is { } known) Go(known);
        else Say($"{n.Name} is not there any more");
    }

    /// <summary>In the map a click opens folders only: starting a file by a stray click would be a nasty surprise.</summary>
    void OpenFromChart(FsNode n)
    {
        if (n.FullPath.Length == 0 || n.IsDirectory) { OpenNode(n); return; }
        if (n.Parent is { } home && home != _current) Go(home);
        SetView(0);
        _list.SelectNode(n);
        _list.Focus();
    }

    // ------------------------------------------------------------------ search and reports

    internal async void Find(string text)
    {
        _finding?.Cancel();
        _finding = null;
        if (_current is null) { if (text.Length > 0) Say("Scan a drive or folder first, then search in it"); return; }
        bool was = _find.Length > 0;
        _find = text;
        if (text.Length == 0)
        {
            if (was) ShowPlace(keepPlace: false);
            return;
        }
        var stop = _finding = new CancellationTokenSource();
        var folder = _current;
        try
        {
            var hits = await Task.Run(() => Reports.Find(folder, text, _cfg.ReportLimit, stop.Token), stop.Token);
            if (stop.IsCancellationRequested || IsDisposed) return;
            _finding = null;
            _list.ShowRows(hits, folder.Size);
            ShowPane();
            UpdateButtons();
            UpdateHeading();
        }
        catch (OperationCanceledException) { }
    }

    internal async void ShowReport(ReportKind kind)
    {
        if (_current is null) { Say("Scan a drive or folder first"); return; }
        if (Busy) { Say("Wait for this to finish, or stop it first"); return; }
        var folder = _current;
        string title = Reports.Title(kind);
        var rows = await Work(kind == ReportKind.Duplicates ? "Comparing files of the same size\u2026" : $"{title}\u2026",
            stop => Reports.Run(new[] { folder }, kind, _cfg.ReportLimit, stop));
        if (rows is null) return;
        Col[] extra = kind switch
        {
            ReportKind.Duplicates => new[] { Col.Note },
            ReportKind.OldestFiles or ReportKind.OldestFolders => new[] { Col.Created },
            _ => Array.Empty<Col>(),
        };
        Go(new Place(folder.FullPath, title, rows, folder.Size, extra));
    }

    async void ShowType(FsNode type)
    {
        if (_current is null || Busy) return;
        var folder = _current;
        string ext = type.Name.StartsWith('.') ? type.Name : "";
        var rows = await Work($"{type.Name}\u2026", stop =>
        {
            var hits = new List<FsNode>();
            Reports.Walk(folder, n => { if (!n.IsDirectory && Same(Path.GetExtension(n.Name), ext)) hits.Add(n); }, stop: stop);
            return hits.OrderByDescending(n => n.Size).Take(_cfg.ReportLimit).ToList();
        });
        if (rows is not null) Go(new Place(folder.FullPath, $"{type.Name} files".Replace("(no extension) files", "Files with no extension"), rows, folder.Size));
    }

    /// <summary>Run something slow without freezing the window. null = stopped or failed.</summary>
    async Task<TResult?> Work<TResult>(string text, Func<CancellationToken, TResult> act) where TResult : class
    {
        var stop = _job = new CancellationTokenSource();
        _jobText = text;
        _message = "";
        _tick.Start();
        UpdateButtons();
        UpdateHeading();
        TResult? result = null;
        string? error = null;
        try { result = await Task.Run(() => act(stop.Token)); }
        catch (OperationCanceledException) { error = "Stopped"; }
        catch (Exception e) { error = e.Message; }
        _job = null;
        _tick.Stop();
        if (IsDisposed) return null;
        UpdateButtons();
        UpdateHeading();
        if (error is not null) Say(error);
        return result;
    }

    // ------------------------------------------------------------------ menus

    static ToolStripMenuItem Do(string text, Action act, string keys = "", bool on = true, bool check = false)
    {
        var item = new ToolStripMenuItem(text) { Enabled = on, Checked = check, ShortcutKeyDisplayString = keys };
        item.Click += (_, _) => act();
        return item;
    }

    ToolStripMenuItem Sub(string text, params ToolStripItem[] items)
    {
        var m = new ToolStripMenuItem(text);
        m.DropDownItems.AddRange(items);
        m.DropDown.Renderer = new FlatMenu(_theme);
        return m;
    }

    static ToolStripSeparator Line() => new();

    void ShowMore()
    {
        _more.Dispose();
        _more = BuildMore();
        Dress(_more);
        _more.Show(_btnMore, new Point(_btnMore.Width, _btnMore.Height), ToolStripDropDownDirection.BelowLeft);
    }

    ContextMenuStrip BuildMore()
    {
        bool have = _current is not null, free = !Busy;
        var m = new ContextMenuStrip();

        ToolStripMenuItem Report(ReportKind k) => Do(Reports.Title(k), () => ShowReport(k), on: have && free);
        ToolStripMenuItem Option(string text, bool on, Action flip) => Do(text, () => { flip(); Say("Used from the next scan"); }, check: on);
        ToolStripMenuItem Look(string text, string value) => Do(text, () => { _cfg.Theme = value; _theme = Theme.For(value); ApplyTheme(); },
            check: _cfg.Theme == value || (value == "Windows" && _cfg.Theme is not ("Light" or "Dark")));

        m.Items.AddRange(new ToolStripItem[]
        {
            Do("Scan a folder\u2026", PickFolder, "Ctrl+O"),
            Do("Scan again", Rescan, "F5", have && free),
            Do("Scan again, changes only", QuickRescan, "F6", have && free),
            Line(),
            Sub("Reports",
                Report(ReportKind.LargestFiles), Report(ReportKind.LargestFolders), Report(ReportKind.Duplicates), Line(),
                Report(ReportKind.OldestFiles), Report(ReportKind.NewestFiles), Report(ReportKind.OldestFolders), Report(ReportKind.NewestFolders), Line(),
                Report(ReportKind.EmptyFiles), Report(ReportKind.EmptyFolders), Report(ReportKind.LongestPaths), Line(),
                Do("Rows in a report\u2026", ReportLimitDialog)),
            Sub("Saved scans",
                Do("Save this scan\u2026", SaveProject, on: have && free),
                Do("Open a saved scan\u2026", LoadProject, on: free),
                Do("Compare two saved scans\u2026", CompareProjects, on: free)),
            Sub("Export", new[] { ("Excel (CSV)\u2026", "csv"), ("XML\u2026", "xml"), ("JSON\u2026", "json") }
                .Select(x => (ToolStripItem)Do(x.Item1, () => Export(x.Item2), on: have && free)).ToArray()),
            Line(),
            Sub("Columns", Enum.GetValues<Col>().Where(c => c is not (Col.Name or Col.Size)).Select(c => (ToolStripItem)Do(
                c switch { Col.Modified => "Changed", Col.Accessed => "Last opened", Col.Note => "Owner or note", _ => c.ToString() },
                () => _list.ToggleColumn(c), check: _list.HasColumn(c))).ToArray()),
            Sub("Sizes in", Enum.GetValues<SizeUnit>().Select(u => (ToolStripItem)Do(u == SizeUnit.Auto ? "Whatever fits" : u.ToString(),
                () => { _unit = u; _list.SetUnit(u); UpdateHeading(); }, check: _unit == u)).ToArray()),
            Sub("Colours", Look("Same as Windows", "Windows"), Look("Light", "Light"), Look("Dark", "Dark")),
            Sub("What to scan",
                Option("List files, not only folders", _opt.IncludeFiles, () => _opt.IncludeFiles = !_opt.IncludeFiles),
                Option("Hidden files", _opt.IncludeHidden, () => _opt.IncludeHidden = !_opt.IncludeHidden),
                Option("System files", _opt.IncludeSystem, () => _opt.IncludeSystem = !_opt.IncludeSystem),
                Option("Follow links to other folders (can count twice)", _opt.FollowReparsePoints, () => _opt.FollowReparsePoints = !_opt.FollowReparsePoints),
                Option("Read who owns each file (slow)", _opt.FetchOwner, () => _opt.FetchOwner = !_opt.FetchOwner),
                Line(),
                Do("Stop at depth\u2026", MaxDepthDialog, _opt.MaxDepth > 0 ? _opt.MaxDepth.ToString() : "no limit"),
                Do("Group files smaller than\u2026", MinSizeDialog, _opt.MinFileBytes > 0 ? Format.Size(_opt.MinFileBytes) : "off")),
            Line(),
            Do("Keyboard shortcuts", Shortcuts, "F1"),
        });
        return m;
    }

    bool FillRowMenu(ContextMenuStrip m)
    {
        m.Items.Clear();
        var sel = _list.Selection();
        if (sel.Count == 0) return false;
        var n = sel[0];
        bool real = sel.All(s => s.FullPath.Length > 0), one = sel.Count == 1;
        bool marked = sel.Any(_whatIf.Covers);

        m.Items.AddRange(new ToolStripItem[]
        {
            Do("Open", () => OpenNode(n), "Enter", one),
            Do("Show in Explorer", () => Shell.Reveal(Item(n)), on: one && real),
            Do(one ? "Copy path" : "Copy paths", CopyPaths, "Ctrl+C", real),
            Line(),
            marked ? Do("Unmark", () => Mark(sel, false), "Space") : Do("Mark, to see what it would free", () => Mark(sel, true), "Space", real),
            Do("Clear all marks", () => { _whatIf.Clear(); Redraw(); }, on: _whatIf.Count > 0),
            Line(),
            Do("Copy to\u2026", () => CopyOrMove(false), on: real && !Busy),
            Do("Move to\u2026", () => CopyOrMove(true), on: real && !Busy),
            Do("Delete", () => DeleteSelected(false), "Del", real && !Busy),
            Do("Delete forever", () => DeleteSelected(true), "Shift+Del", real && !Busy),
            Line(),
            Do("Properties", () => Shell.Properties(Item(n)), on: one && real),
        });
        return true;
    }

    bool FillSideMenu(ContextMenuStrip m)
    {
        m.Items.Clear();
        if (_side.FocusedEntry is not { Path.Length: > 0 } e) return false;
        bool scanned = _roots.Exists(r => Same(r.FullPath, e.Path));
        m.Items.Add(Do(scanned ? "Scan again" : "Scan", () => ScanPath(e.Path), on: e.Drive is not { Ready: false }));
        m.Items.Add(Do("Show in Explorer", () => Shell.Reveal(new FsPathItem { Path = e.Path, IsDirectory = true })));
        if (e.Drive is null || scanned)
            m.Items.Add(Do(e.Drive is null ? "Remove from this list" : "Forget this scan", () => Forget(e.Path), on: !Busy));
        return true;
    }

    void Forget(string path)
    {
        _roots.RemoveAll(r => Same(r.FullPath, path));
        _folders.RemoveAll(f => Same(f, path));
        _whatIf.Refresh(Known);
        Relocate();
        UpdateSide();
    }

    // ------------------------------------------------------------------ marks and file actions

    static FsPathItem Item(FsNode n) =>
        new(n.FullPath, n.IsDirectory, n.Size, n.FileCount, n.DirCount, n.Created, n.Modified, n.Accessed, n.Attr);

    void CopyPaths()
    {
        var paths = _list.Selection().Select(n => n.FullPath).Where(p => p.Length > 0).ToList();
        if (paths.Count == 0) return;
        Shell.CopyToClipboard(string.Join(Environment.NewLine, paths));
        Say(paths.Count == 1 ? "Path copied" : $"{paths.Count} paths copied");
    }

    void Mark(List<FsNode> nodes, bool on)
    {
        foreach (var n in nodes.Where(n => n.FullPath.Length > 0))
        {
            if (on) _whatIf.Add(n);
            else for (FsNode? p = n; p is not null; p = p.Parent) _whatIf.Remove(p);   // the mark may sit on a folder above
        }
        Redraw();
    }

    /// <summary>Only what is outermost: deleting a folder already takes what is inside it.</summary>
    static List<FsNode> Outermost(List<FsNode> nodes)
    {
        var set = new HashSet<FsNode>(nodes);
        return nodes.Where(n =>
        {
            for (var p = n.Parent; p is not null; p = p.Parent) if (set.Contains(p)) return false;
            return n.FullPath.Length > 0;
        }).ToList();
    }

    bool Ask(string title, string text, string yes, bool danger)
    {
        var ok = new TaskDialogButton(yes);
        var page = new TaskDialogPage
        {
            Caption = "SizeLS", Heading = title, Text = text, AllowCancel = true,
            Icon = danger ? TaskDialogIcon.Warning : null,
            Buttons = { ok, TaskDialogButton.Cancel },
            DefaultButton = danger ? TaskDialogButton.Cancel : ok,
        };
        return TaskDialog.ShowDialog(this, page) == ok;
    }

    async void DeleteSelected(bool forever)
    {
        if (Busy) { Say("Wait for this to finish, or stop it first"); return; }
        var sel = Outermost(_list.Selection());
        if (sel.Count == 0) return;
        if (sel.Exists(n => n.Parent is null)) { Say("A whole drive or scanned folder cannot be deleted from here"); return; }

        long bytes = sel.Sum(n => n.Size);
        string what = sel.Count == 1 ? sel[0].Name : $"{sel.Count} items";
        string list = string.Join("\n", sel.Take(8).Select(n => $"{n.FullPath}  ({Format.Size(n.Size)})")) + (sel.Count > 8 ? $"\nand {sel.Count - 8} more" : "");
        if (!Ask(forever ? $"Delete {what} forever?" : $"Delete {what}?",
                $"{list}\n\n" + (forever ? $"This frees {Format.Size(bytes)} and cannot be undone."
                    : $"{Format.Size(bytes)} goes to the Recycle Bin. The space is free once you empty it."),
                forever ? "Delete forever" : "Delete", forever)) return;

        await Change(sel, "Deleting", "Deleted", n => Shell.Delete(n.FullPath, n.IsDirectory, forever), gone: true);
    }

    async void CopyOrMove(bool move)
    {
        var sel = Outermost(_list.Selection());
        if (sel.Count == 0 || Busy) return;
        if (move && sel.Exists(n => n.Parent is null)) { Say("A whole drive or scanned folder cannot be moved from here"); return; }
        using var dlg = new FolderBrowserDialog { Description = move ? "Move to" : "Copy to", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string to = dlg.SelectedPath;
        await Change(sel, move ? "Moving" : "Copying", move ? "Moved" : "Copied",
            n => move ? Shell.Move(n.FullPath, to) : Shell.Copy(n.FullPath, to), gone: move);
    }

    /// <summary>Do something to files in the background, then update the list for the ones it worked on.</summary>
    async Task Change(List<FsNode> nodes, string doing, string done, Func<FsNode, string?> act, bool gone)
    {
        var worked = new List<FsNode>();
        string? error = null;
        await Work($"{doing} {(nodes.Count == 1 ? nodes[0].Name : $"{nodes.Count} items")}\u2026", stop =>
        {
            foreach (var n in nodes)
            {
                if (stop.IsCancellationRequested) break;
                if (act(n) is { } problem) error ??= problem;
                else worked.Add(n);
            }
            return worked;
        });
        if (IsDisposed) return;
        if (gone)
        {
            foreach (var n in worked)
            {
                Detach(n);
                _list.Drop(n);
                foreach (var p in _back.Concat(_forward).Append(_place)) p?.Rows?.Remove(n);
            }
            _whatIf.Refresh(Known);
            Relocate();
            RefreshDrives();
        }
        if (error is not null) MessageBox.Show(this, error, $"{doing} did not work for everything", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (worked.Count > 0) Say($"{done} {(worked.Count == 1 ? worked[0].Name : $"{worked.Count} items")}, {Format.Size(worked.Sum(n => n.Size))}");
        Next();
    }

    /// <summary>Gone from disk: take it out of the tree and correct every folder above it.</summary>
    internal static void Detach(FsNode n)
    {
        var p = n.Parent;
        if (p?.Children is null || !p.Children.Remove(n)) return;
        p.EntryCount--;
        int files = n.IsDirectory ? n.FileCount : 1, dirs = n.IsDirectory ? n.DirCount + 1 : 0;
        for (var a = p; a is not null; a = a.Parent)
        {
            a.Size -= n.Size;
            a.FileCount -= files;
            a.DirCount -= dirs;
        }
    }

    // ------------------------------------------------------------------ saved scans and export

    const string ScanFiles = "SizeLS scan (*.psize)|*.psize";

    async void SaveProject()
    {
        if (_current is null) return;
        using var dlg = new SaveFileDialog { Filter = ScanFiles, FileName = $"sizels-{DateTime.Now:yyyy-MM-dd-HHmm}.psize" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var proj = new ScanProject { Roots = new() { RootOf(_current) } };
        if (await Work("Saving\u2026", _ => { proj.Save(dlg.FileName); return proj; }) is not null) Say($"Saved to {dlg.FileName}");
    }

    async Task<ScanProject?> LoadDialog(string title)
    {
        using var dlg = new OpenFileDialog { Title = title, Filter = ScanFiles + "|All files|*.*" };
        return dlg.ShowDialog(this) == DialogResult.OK ? await Work("Opening\u2026", _ => ScanProject.Load(dlg.FileName)) : null;
    }

    async void LoadProject()
    {
        if (await LoadDialog("Open a saved scan") is not { Roots.Count: > 0 } proj) return;
        foreach (var r in proj.Roots) { _roots.RemoveAll(x => Same(x.FullPath, r.FullPath)); _roots.Add(r); }
        _whatIf.Refresh(Known);
        Go(proj.Roots[0]);
        Say($"This is how it was on {proj.SavedAt:d MMMM yyyy, HH:mm}. F5 scans it again.");
    }

    async void CompareProjects()
    {
        if (await LoadDialog("The older scan") is not { } a) return;
        if (await LoadDialog("The newer scan") is not { } b) return;
        var rows = await Work("Comparing\u2026", _ => Compare.Run(a, b, _cfg.ReportLimit).Select(r =>
        {
            var n = new FsNode
            {
                Name = r.Name, IsDirectory = r.IsDirectory, Size = r.After,
                Owner = Format.Change(r.Delta),
            };
            n.SetRootPath(r.Path);
            return n;
        }).ToList());
        if (rows is null) return;
        if (_current is null || Known(b.Roots[0].FullPath) is null) _roots.Add(b.Roots[0]);
        Go(new Place(b.Roots[0].FullPath, $"{Format.Change(b.Total - a.Total)} since {a.SavedAt:d MMMM}", rows, b.Total, new[] { Col.Note }));
    }

    async void Export(string kind)
    {
        if (_current is null) return;
        using var dlg = new SaveFileDialog
        {
            Filter = kind.ToUpperInvariant() + $"|*.{kind}|All files|*.*",
            FileName = $"sizels-{DateTime.Now:yyyy-MM-dd-HHmm}.{kind}",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        // A report or a search exports what is on screen; a folder exports everything in it.
        var folder = _current;
        var shown = _place?.Rows is not null || _find.Length > 0 ? _list.Rows : null;
        var done = await Work("Exporting\u2026", _ =>
        {
            Exporters.ByExtension(dlg.FileName, folder, shown ?? Reports.Flatten(new[] { folder }), folder.Size);
            return dlg.FileName;
        });
        if (done is not null) Say($"Exported to {done}");
    }

    // ------------------------------------------------------------------ small questions

    string? Prompt(string question, string initial)
    {
        using var dlg = new InputDialog(question, initial, _theme, Font);
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.Value : null;
    }

    void MaxDepthDialog()
    {
        if (int.TryParse(Prompt("How many folders deep to list? 0 means no limit. Sizes stay exact.", _opt.MaxDepth.ToString()), out int v) && v >= 0) _opt.MaxDepth = v;
    }

    void MinSizeDialog()
    {
        if (Prompt("Files smaller than this are counted but not listed, for example 100KB. 0 lists everything.", Format.Size(_opt.MinFileBytes)) is not { } s) return;
        if (Format.TryBytes(s, out long v)) _opt.MinFileBytes = v;
        else Say($"\u201C{s}\u201D is not a size. Try 100KB or 1MB.");
    }

    void ReportLimitDialog()
    {
        if (int.TryParse(Prompt("How many rows should a report or search show?", _cfg.ReportLimit.ToString()), out int v) && v > 0) _cfg.ReportLimit = v;
    }

    void Shortcuts()
    {
        var page = new TaskDialogPage
        {
            Caption = "SizeLS", Heading = "Keyboard shortcuts", AllowCancel = true, Buttons = { TaskDialogButton.Close },
            Text = "Enter\tOpen\nRight / Left\tShow or hide what is inside\nBackspace\tUp one folder\nAlt+Left / Right\tBack, forward\n" +
                   "Ctrl+F\tFind by name\nCtrl+L\tType a path\nCtrl+O\tScan a folder\nCtrl+C\tCopy path\nSpace\tMark or unmark\n" +
                   "Del\tDelete to the Recycle Bin\nF5\tScan again\nF6\tScan again, changes only\n1, 2, 3\tList, Map, Types\nEsc\tClear the search, or stop",
        };
        TaskDialog.ShowDialog(this, page);
    }

    // ------------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = e.SuppressKeyPress = Shortcut(e.KeyData);
    }

    bool Typing => _path.Editing || _findBox.Editing;

    /// <summary>True when the key did something here. While typing in a box, plain keys belong to the box.</summary>
    internal bool Shortcut(Keys keys)
    {
        switch (keys)
        {
            case Keys.F1: Shortcuts(); return true;
            case Keys.F5: Rescan(); return true;
            case Keys.F6: QuickRescan(); return true;
            case Keys.Alt | Keys.Left: GoBack(); return true;
            case Keys.Alt | Keys.Right: GoForward(); return true;
            case Keys.Alt | Keys.Up: GoUp(); return true;
            case Keys.Control | Keys.F: _findBox.Begin(); return true;
            case Keys.Control | Keys.L: _path.Edit(); return true;
            case Keys.Control | Keys.O: PickFolder(); return true;
        }
        if (Typing) return false;
        switch (keys)
        {
            case Keys.Back: GoUp(); return true;
            case Keys.D1 or Keys.D2 or Keys.D3: SetView(keys - Keys.D1); return true;
            case Keys.Escape:
                if (Busy) Stop();
                else if (_find.Length > 0) { ClearFind(); ShowPlace(keepPlace: false); }
                else if (_place?.Rows is not null) GoBack();
                return true;
        }
        if (!_list.Focused) return false;
        switch (keys)
        {
            case Keys.Delete: DeleteSelected(false); return true;
            case Keys.Shift | Keys.Delete: DeleteSelected(true); return true;
            case Keys.Control | Keys.C: CopyPaths(); return true;
            case Keys.Space: var sel = _list.Selection(); Mark(sel, !sel.Any(_whatIf.Covers)); return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ for the self-test and -gui

    internal bool IsBusy => Busy;
    internal bool IsSettled => !Busy && _finding is null;
    internal string CurrentPath => _current?.FullPath ?? "";
    internal string FindText => _find;
    internal SizeList List => _list;
    internal string? ReportTitle => _place?.Title;
}

/// <summary>One question, one box.</summary>
sealed class InputDialog : Form
{
    readonly TextBox _box;
    public string Value => _box.Text;

    public InputDialog(string question, string initial, Theme t, Font font)
    {
        int S(int v) => LogicalToDeviceUnits(v);
        Text = "SizeLS";
        Font = font;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        BackColor = t.Window;
        ForeColor = t.Text;
        ClientSize = new Size(S(400), S(150));

        var label = new Label { Text = question, Bounds = new Rectangle(S(16), S(14), S(368), S(42)) };
        _box = new TextBox { Text = initial, Bounds = new Rectangle(S(16), S(62), S(368), S(26)), BackColor = t.Side, ForeColor = t.Text, BorderStyle = BorderStyle.FixedSingle };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Bounds = new Rectangle(S(208), S(106), S(84), S(30)), FlatStyle = FlatStyle.Flat, BackColor = t.Accent, ForeColor = Theme.On(t.Accent) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(S(300), S(106), S(84), S(30)), FlatStyle = FlatStyle.Flat };
        ok.FlatAppearance.BorderSize = cancel.FlatAppearance.BorderSize = 0;
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { label, _box, ok, cancel });
        Shown += (_, _) => { _box.Focus(); _box.SelectAll(); };
        HandleCreated += (_, _) => t.ApplyTitleBar(this);
    }
}
