using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using SizeLS.Model;

namespace SizeLS.Scan;

/// <summary>
/// Saved scan, as the original's .fsp equivalent: scan today, scan next week,
/// compare the two and see what grew. That comparison is the whole reason to
/// save a scan instead of just exporting a CSV.
/// </summary>
public sealed class ScanProject
{
    public DateTime SavedAt { get; set; }
    public string Source { get; set; } = "";
    public List<FsNode> Roots { get; set; } = new();

    const int FormatVersion = 1;

    public void Save(string file)
    {
        var dto = new ProjectDto
        {
            Version = FormatVersion,
            SavedAt = DateTime.Now,
            Source = string.Join("; ", Roots.Select(r => r.FullPath)),
            Roots = Roots.Select(NodeDto.From).ToList(),
        };

        var opts = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        using var fs = File.Create(file);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        JsonSerializer.Serialize(gz, dto, opts);
    }

    public static ScanProject Load(string file)
    {
        using var fs = File.OpenRead(file);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        var dto = JsonSerializer.Deserialize<ProjectDto>(gz);
        if (dto is null || dto.Roots is null)
            throw new InvalidDataException("Not a SizeLS project file.");

        var proj = new ScanProject
        {
            SavedAt = dto.SavedAt,
            Source = dto.Source ?? "",
        };
        int id = 0;
        foreach (var r in dto.Roots) proj.Roots.Add(NodeDto.To(r, null, 0, ref id));
        return proj;
    }

    public long Total => Roots.Sum(r => r.Size);
}

sealed class ProjectDto
{
    [JsonPropertyName("v")] public int Version { get; set; }
    [JsonPropertyName("saved")] public DateTime SavedAt { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("roots")] public List<NodeDto>? Roots { get; set; }
}

sealed class NodeDto
{
    [JsonPropertyName("n")] public string Name { get; set; } = "";
    [JsonPropertyName("p")] public string Path { get; set; } = "";
    [JsonPropertyName("d")] public bool IsDir { get; set; }
    [JsonPropertyName("s")] public long Size { get; set; }
    [JsonPropertyName("f")] public int Files { get; set; }
    [JsonPropertyName("g")] public int Dirs { get; set; }
    [JsonPropertyName("c")] public DateTime Created { get; set; }
    [JsonPropertyName("m")] public DateTime Modified { get; set; }
    [JsonPropertyName("a")] public DateTime Accessed { get; set; }
    [JsonPropertyName("t")] public int Attr { get; set; }
    [JsonPropertyName("o")] public string? Owner { get; set; }
    [JsonPropertyName("k")] public List<NodeDto>? Kids { get; set; }

    public static NodeDto From(FsNode n) => new()
    {
        Name = n.Name,
        Path = n.FullPath,
        IsDir = n.IsDirectory,
        Size = n.Size,
        Files = n.FileCount,
        Dirs = n.DirCount,
        Created = n.Created,
        Modified = n.Modified,
        Accessed = n.Accessed,
        Attr = (int)n.Attr,
        Owner = string.IsNullOrEmpty(n.Owner) ? null : n.Owner,
        Kids = n.Children is null or { Count: 0 } ? null : n.Children.Select(From).ToList(),
    };

    public static FsNode To(NodeDto d, FsNode? parent, int depth, ref int id)
    {
        var n = new FsNode
        {
            Id = ++id,
            Name = d.Name,
            Parent = parent,
            IsDirectory = d.IsDir,
            Size = d.Size,
            FileCount = d.Files,
            DirCount = d.Dirs,
            Depth = depth,
            Created = d.Created,
            Modified = d.Modified,
            Accessed = d.Accessed,
            Attr = (FileAttributes)d.Attr,
            Owner = d.Owner ?? "",
        };
        // Only the saved root needs a stored path; the rest rebuild theirs from names.
        if (parent is null) n.SetRootPath(d.Path);
        if (d.Kids is not null && d.Kids.Count > 0)
        {
            n.Children = new List<FsNode>(d.Kids.Count);
            foreach (var k in d.Kids) n.Children.Add(To(k, n, depth + 1, ref id));
        }
        return n;
    }
}

public readonly record struct GrowthRow(string Path, string Name, bool IsDirectory, long Before, long After, long Delta);

public static class Compare
{
    /// <summary>
    /// Match saved tree against live tree by path. Anything present in one and not
    /// the other still shows up, as a full add or a full removal — a folder that
    /// vanished took its gigabytes with it and that belongs in the report.
    /// </summary>
    public static List<GrowthRow> Run(ScanProject before, ScanProject after, int limit)
    {
        var a = Index(before.Roots);
        var b = Index(after.Roots);
        var rows = new List<GrowthRow>();

        foreach (var kv in b)
        {
            long was = a.TryGetValue(kv.Key, out var old) ? old.Size : 0;
            long delta = kv.Value.Size - was;
            if (delta == 0) continue;
            rows.Add(new GrowthRow(kv.Value.FullPath, kv.Value.Name, kv.Value.IsDirectory, was, kv.Value.Size, delta));
        }
        foreach (var kv in a)
        {
            if (b.ContainsKey(kv.Key)) continue;
            rows.Add(new GrowthRow(kv.Value.FullPath, kv.Value.Name, kv.Value.IsDirectory, kv.Value.Size, 0, -kv.Value.Size));
        }

        return rows.OrderByDescending(r => Math.Abs(r.Delta)).Take(limit).ToList();
    }

    static Dictionary<string, FsNode> Index(IEnumerable<FsNode> roots)
    {
        var map = new Dictionary<string, FsNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in roots)
            Reports.Walk(r, n => map[n.FullPath] = n);
        return map;
    }
}
