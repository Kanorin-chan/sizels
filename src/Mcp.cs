using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SizeLS.Model;
using SizeLS.Scan;
using SizeLS.Util;

namespace SizeLS;

/// <summary>
/// `sizels -mcp`: the same scanner as tools for an AI agent (Model Context Protocol, one
/// JSON message per line on stdin/stdout). Everything here only reads; there is no delete.
///
/// A scan stays in memory for a few minutes, so follow-up questions about the same drive
/// are answered without touching the disk. Every answer says how old its scan is.
/// </summary>
static class Mcp
{
    static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);
    const int MostScans = 2;      // a whole drive is hundreds of MB in memory

    sealed record Held(FsNode Root, DateTime At, long Denied) { public DateTime Used = DateTime.Now; }

    static readonly List<Held> _held = new();
    static readonly SemaphoreSlim _one = new(1);     // one scan at a time, like the window
    static readonly Dictionary<string, CancellationTokenSource> _running = new();
    static readonly object _writing = new();
    static StreamWriter _out = null!;

    public static void Run()
    {
        var utf8 = new UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        _out = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
        using var forget = new System.Threading.Timer(_ => ForgetOld(), null, 60_000, 60_000);

        var calls = new List<Task>();
        while (input.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            JsonNode? m;
            try { m = JsonNode.Parse(line); }
            catch (JsonException) { Send(null, error: (-32700, "not JSON")); continue; }
            if (m is not JsonObject msg) { Send(null, error: (-32600, "expected one JSON object")); continue; }

            var id = msg["id"];
            string method = msg["method"]?.ToString() ?? "";
            switch (method)
            {
                case "initialize":
                    Send(id, new JsonObject
                    {
                        ["protocolVersion"] = msg["params"]?["protocolVersion"]?.ToString() ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject
                        {
                            ["name"] = "sizels",
                            ["version"] = typeof(Mcp).Assembly.GetName().Version?.ToString(3) ?? "",
                        },
                        ["instructions"] = "Disk space on this Windows PC. Use these instead of du, find, Get-ChildItem or a script: "
                            + "a whole drive takes seconds, and more questions about it are instant. Read-only. "
                            + "Sizes are binary (1 GB = 1024^3 bytes).",
                    });
                    break;
                case "ping": Send(id, new JsonObject()); break;
                case "tools/list": Send(id, new JsonObject { ["tools"] = Tools() }); break;
                case "tools/call":
                    var stop = new CancellationTokenSource();
                    string key = id?.ToJsonString() ?? "";
                    lock (_running) _running[key] = stop;
                    calls.RemoveAll(t => t.IsCompleted);
                    calls.Add(Task.Run(() => Call(id, key, msg["params"] as JsonObject, stop)));
                    break;
                case "notifications/cancelled":
                    lock (_running)
                        if (_running.TryGetValue(msg["params"]?["requestId"]?.ToJsonString() ?? "", out var c)) c.Cancel();
                    break;
                default:
                    if (id is not null) Send(id, error: (-32601, $"no such method: {method}"));
                    break;
            }
        }
        // The input closed: finish what was already asked, then go.
        Task.WaitAll(calls.ToArray());
    }

    static void Send(JsonNode? id, JsonObject? result = null, (int code, string text)? error = null)
    {
        var m = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone() };
        if (error is { } e) m["error"] = new JsonObject { ["code"] = e.code, ["message"] = e.text };
        else m["result"] = result;
        lock (_writing) _out.WriteLine(m.ToJsonString());
    }

    // ------------------------------------------------------------------ the tools

    static JsonArray Tools()
    {
        static JsonObject P(string type, string about) => new() { ["type"] = type, ["description"] = about };
        static JsonObject Tool(string name, string about, string[] required, params (string, JsonObject)[] args)
        {
            var props = new JsonObject();
            foreach (var (n, p) in args) props[n] = p;
            return new JsonObject
            {
                ["name"] = name,
                ["description"] = about,
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = props,
                    ["required"] = new JsonArray(required.Select(r => (JsonNode)r!).ToArray()),
                    ["additionalProperties"] = false,
                },
                ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["openWorldHint"] = false },
            };
        }

        var path = P("string", "Drive or folder, for example C:\\ or D:\\Games");
        JsonObject Where() => (JsonObject)path.DeepClone();
        JsonObject Limit() => P("integer", "Most rows to return (default 30)");
        JsonObject Fresh() => P("boolean", "Scan again instead of using a scan from the last 5 minutes. Use after files changed.");

        var kind = P("string", "Which report");
        kind["enum"] = new JsonArray("largest-files", "largest-folders", "duplicates", "types", "oldest-files", "newest-files",
            "oldest-folders", "newest-folders", "empty-folders", "empty-files", "longest");
        var sort = P("string", "Order (default size, biggest first)");
        sort["enum"] = new JsonArray("size", "modified", "created", "files", "name");
        var only = P("string", "Return only files, or only folders");
        only["enum"] = new JsonArray("files", "folders");

        return new JsonArray(
            Tool("drives", "Every drive with its total, used and free space. Instant.", Array.Empty<string>()),
            Tool("sizes", "What is taking up space in a drive or folder: its contents with exact recursive sizes, biggest first.", new[] { "path" },
                ("path", Where()), ("level", P("integer", "How many folders deep the rows are (default 1 = directly inside)")),
                ("files", P("boolean", "List files too, not only folders (default true)")),
                ("min_size", P("string", "Leave out anything smaller, for example 100MB")),
                ("sort", sort), ("limit", Limit()), ("fresh", Fresh())),
            Tool("find", "Find files and folders at any depth by name, extension, size or date. Give at least one condition.", new[] { "path" },
                ("path", Where()), ("name", P("string", "Text the name contains, any case")), ("ext", P("string", "Extension, for example .mp4")),
                ("only", only), ("min_size", P("string", "At least this big, for example 500MB")),
                ("modified_after", P("string", "Date, for example 2026-01-31")), ("modified_before", P("string", "Date, for example 2025-06-01")),
                ("sort", (JsonObject)sort.DeepClone()), ("limit", Limit()), ("fresh", Fresh())),
            Tool("report", "A ready-made report. 'duplicates' compares file contents, so it can take minutes on a whole drive.", new[] { "path", "kind" },
                ("path", Where()), ("kind", kind), ("limit", Limit()), ("fresh", Fresh())));
    }

    static void Call(JsonNode? id, string key, JsonObject? p, CancellationTokenSource stop)
    {
        string text;
        bool failed = false;
        try
        {
            text = Answer(p?["name"]?.ToString() ?? "", p?["arguments"] as JsonObject ?? new JsonObject(), stop.Token);
        }
        catch (OperationCanceledException) { text = "Cancelled."; failed = true; }
        catch (Exception e) { text = e.Message; failed = true; }
        lock (_running) _running.Remove(key);
        bool cancelled = stop.IsCancellationRequested;
        stop.Dispose();
        if (cancelled) return;      // the protocol wants no answer to a cancelled request
        Send(id, new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = failed,
        });
    }

    internal static string Answer(string tool, JsonObject a, CancellationToken stop)
    {
        string? Str(string n) => a[n]?.ToString() is { Length: > 0 } s ? s : null;
        int Num(string n, int or) => a[n] is null ? or : int.TryParse(a[n]!.ToString(), out int v) ? v : throw new ArgumentException($"{n} must be a whole number");
        bool Yes(string n, bool or) => a[n] is null ? or : a[n]!.ToString().ToLowerInvariant() is "true" or "1";
        DateTime? When(string n) => Str(n) is not { } s ? null
            : DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : throw new ArgumentException($"{n} is not a date: {s}");

        using var w = new StringWriter { NewLine = "\n" };
        if (tool == "drives") { Cli.ListDrives(w); return w.ToString(); }
        if (tool is not ("sizes" or "find" or "report")) throw new ArgumentException($"no such tool: {tool}");

        // The tools are the command line with other names: same selection, filters and order.
        var o = new Cli.Options { Limit = Math.Clamp(Num("limit", 30), 1, 1000) };
        if (Str("min_size") is { } min) o.MinDisplay = Format.TryBytes(min, out long bytes) ? bytes : throw new ArgumentException($"min_size is not a size: {min}");
        if (Str("sort") is { } by)
        {
            o.Sort = Enum.TryParse<Cli.SortKey>(by, true, out var k) ? k : throw new ArgumentException($"cannot sort by {by}");
            o.Ascending = o.Sort == Cli.SortKey.Name;
        }
        string[] cols;
        switch (tool)
        {
            case "sizes":
                o.Level = Math.Clamp(Num("level", 1), 1, 50);
                o.IncludeFiles = Yes("files", true);
                cols = new[] { "size", "pct", "files", "modified", o.Level > 1 ? "path" : "name" };
                break;
            case "find":
                o.All = o.IncludeFiles = true;
                o.NameText = Str("name");
                if (Str("ext") is { } ext) o.Exts.Add(Cli.Options.NormaliseExt(ext));
                o.FilesOnly = Str("only") == "files";
                o.FoldersOnly = Str("only") == "folders";
                o.Since = When("modified_after");
                o.Before = When("modified_before");
                if (o.NameText is null && o.Exts.Count == 0 && o.MinDisplay == 0 && o.Since is null && o.Before is null)
                    throw new ArgumentException("Give at least one of: name, ext, min_size, modified_after, modified_before.");
                cols = new[] { "size", "modified", "path" };
                break;
            default:
                string kind = Str("kind") ?? throw new ArgumentException("kind is required");
                o.ReportFilter = Cli.Options.ParseReport(kind) ?? throw new ArgumentException($"no such report: {kind}");
                cols = o.ReportFilter switch
                {
                    ReportKind.ByExtension => new[] { "size", "pct", "count", "name" },
                    ReportKind.Duplicates => new[] { "size", "owner", "modified", "path" },
                    ReportKind.OldestFiles or ReportKind.OldestFolders => new[] { "size", "created", "path" },
                    _ => new[] { "size", "modified", "path" },
                };
                break;
        }
        o.SetColumns(cols);

        string path = ScanEngine.NormaliseRoot(Str("path") ?? throw new ArgumentException("path is required"));
        _one.Wait(stop);
        try
        {
            var (folder, held, took) = Get(path, Yes("fresh", false), stop);
            var rows = Cli.Pick(folder, o, stop);
            long all = rows.Sum(r => r.Size);
            int found = rows.Count;
            if (found > o.Limit) rows = rows.Take(o.Limit).ToList();

            w.WriteLine($"{folder.FullPath}: {Format.Size(folder.Size)}, {Format.Count(folder.FileCount)} files, {Format.Count(folder.DirCount)} folders. "
                + (took is { } t ? $"Scanned in {t.TotalSeconds:0.0} s." : $"From a scan {Age(DateTime.Now - held.At)} ago."));
            if (held.Denied > 0) w.WriteLine($"{Format.Count(held.Denied)} folders in this scan could not be read and are not counted.");
            if (found == 0) { w.WriteLine("Nothing matches."); return w.ToString(); }
            w.WriteLine();
            Cli.Table(rows, folder.Size, o, w);
            if (found > rows.Count)
                w.WriteLine($"({Format.Count(found - rows.Count)} more not shown"
                    + (tool == "find" && o.FilesOnly ? $"; all {Format.Count(found)} together are {Format.Size(all)})" : ")"));
            else if (tool == "find" && o.FilesOnly && found > 1) w.WriteLine($"(together {Format.Size(all)})");
            return w.ToString();
        }
        finally { _one.Release(); }
    }

    static string Age(TimeSpan t) => t.TotalSeconds < 90 ? $"{Math.Max(1, (int)t.TotalSeconds)} s" : $"{(int)t.TotalMinutes} min";

    // ------------------------------------------------------------------ scans in memory

    static (FsNode folder, Held held, TimeSpan? took) Get(string path, bool fresh, CancellationToken stop)
    {
        lock (_held)
        {
            if (fresh) _held.RemoveAll(h => h.Root.At(path) is not null);
            foreach (var h in _held)
                if (DateTime.Now - h.At < Keep && h.Root.At(path) is { IsDirectory: true } known)
                {
                    h.Used = DateTime.Now;
                    return (known, h, null);
                }
        }
        if (File.Exists(path)) throw new ArgumentException($"{path} is a file, not a folder.");
        if (!Directory.Exists(path)) throw new ArgumentException($"There is no folder at {path}.");

        var started = DateTime.Now;
        using var engine = new ScanEngine(new ScanOptions());
        using var _ = stop.Register(engine.Cancel);
        var root = engine.Scan(path);
        var held = new Held(root, DateTime.Now, engine.Stats.Errors);
        lock (_held)
        {
            _held.RemoveAll(h => root.At(h.Root.FullPath) is not null);   // the new scan covers it
            while (_held.Count >= MostScans) _held.Remove(_held.MinBy(h => h.Used)!);
            _held.Add(held);
        }
        return (root, held, DateTime.Now - started);
    }

    /// <summary>Give the memory back when nobody is asking any more.</summary>
    static void ForgetOld()
    {
        lock (_held)
            if (_held.RemoveAll(h => DateTime.Now - h.At > Keep) == 0) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }
}
