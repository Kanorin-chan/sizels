using SizeLS.Model;

namespace SizeLS.Scan;

public enum ReportKind
{
    LargestFiles, LargestFolders, OldestFiles, NewestFiles, OldestFolders, NewestFolders,
    LongestPaths, EmptyFiles, EmptyFolders, ByExtension, Duplicates,
}

public static class Reports
{
    public static string Title(ReportKind k) => k switch
    {
        ReportKind.LargestFiles => "Largest files",
        ReportKind.LargestFolders => "Largest folders",
        ReportKind.OldestFiles => "Oldest files",
        ReportKind.NewestFiles => "Newest files",
        ReportKind.OldestFolders => "Oldest folders",
        ReportKind.NewestFolders => "Newest folders",
        ReportKind.LongestPaths => "Longest paths",
        ReportKind.EmptyFiles => "Empty files",
        ReportKind.EmptyFolders => "Empty folders",
        ReportKind.ByExtension => "Space by file type",
        ReportKind.Duplicates => "Duplicate files",
        _ => "Report",
    };

    /// <summary>Walk once, hand every node to [visit]. No recursion: a deep tree blows the stack.</summary>
    public static void Walk(FsNode root, Action<FsNode> visit, int maxNodes = int.MaxValue, CancellationToken stop = default)
    {
        var stack = new Stack<FsNode>();
        stack.Push(root);
        int n = 0;
        while (stack.Count > 0 && n++ < maxNodes)
        {
            if ((n & 0xFFFF) == 0) stop.ThrowIfCancellationRequested();
            var cur = stack.Pop();
            visit(cur);
            if (cur.Children is null) continue;
            for (int i = cur.Children.Count - 1; i >= 0; i--) stack.Push(cur.Children[i]);
        }
    }

    public static IEnumerable<FsNode> Flatten(IEnumerable<FsNode> roots, int maxNodes = 2_000_000)
    {
        var all = new List<FsNode>();
        foreach (var r in roots) Walk(r, all.Add, maxNodes - all.Count);
        return all;
    }

    /// <summary>Everything under [root] whose name contains [text], biggest first.</summary>
    public static List<FsNode> Find(FsNode root, string text, int limit, CancellationToken stop = default)
    {
        var hits = new List<FsNode>();
        Walk(root, n =>
        {
            if (n != root && n.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) hits.Add(n);
        }, stop: stop);
        return hits.OrderByDescending(n => n.Size).Take(limit).ToList();
    }

    public static List<FsNode> Run(IEnumerable<FsNode> roots, ReportKind kind, int limit, CancellationToken stop = default)
    {
        var files = new List<FsNode>();
        var dirs = new List<FsNode>();
        foreach (var r in roots)
            // The folder being reported on is the total, not a finding.
            Walk(r, n => { if (!n.IsDirectory) files.Add(n); else if (n != r) dirs.Add(n); }, stop: stop);

        switch (kind)
        {
            case ReportKind.LargestFiles:
                return files.OrderByDescending(f => f.Size).Take(limit).ToList();

            case ReportKind.LargestFolders:
                return dirs.OrderByDescending(d => d.Size).Take(limit).ToList();

            case ReportKind.OldestFiles:
                return files.Where(f => f.Created > DateTime.MinValue)
                           .OrderBy(f => f.Created == DateTime.MinValue ? DateTime.MaxValue : f.Created)
                           .Take(limit).ToList();

            case ReportKind.NewestFiles:
                return files.OrderByDescending(f => f.Modified).Take(limit).ToList();

            case ReportKind.OldestFolders:
                return dirs.Where(d => d.Created > DateTime.MinValue)
                          .OrderBy(d => d.Created).Take(limit).ToList();

            case ReportKind.NewestFolders:
                return dirs.OrderByDescending(d => d.Modified).Take(limit).ToList();

            case ReportKind.LongestPaths:
                // dirs and files are already flat here — re-walking them through
                // Flatten() would visit every subtree once per ancestor.
                return dirs.Concat(files)
                    .OrderByDescending(f => f.PathLength()).Take(limit).ToList();

            case ReportKind.EmptyFiles:
                return files.Where(f => f.Size == 0).Take(limit).ToList();

            case ReportKind.EmptyFolders:
                return dirs.Where(d => d.FileCount == 0 && d.DirCount == 0 && !d.Error)   // unreadable is not empty
                          .Take(limit).ToList();

            case ReportKind.ByExtension:
                return ByExtension(files, limit);

            case ReportKind.Duplicates:
                return FindDuplicates(files, limit, stop);

            default:
                return new List<FsNode>();
        }
    }

    /// <summary>
    /// Synthetic rows so the extension breakdown can live in the same list as real
    /// files. They carry no FullPath, and the shell actions refuse them.
    /// </summary>
    static List<FsNode> ByExtension(List<FsNode> files, int limit)
    {
        var acc = new Dictionary<string, FsNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            string ext = Path.GetExtension(f.Name);
            if (!acc.TryGetValue(ext, out var row))
            {
                row = new FsNode
                {
                    Name = string.IsNullOrEmpty(ext) ? "(no extension)" : ext,
                    IsDirectory = false,
                    Owner = "report",
                };
                row.SetRootPath("");   // synthetic row: no real path, and the UI relies on that
                acc[ext] = row;
            }
            row.Size += f.Size;
            row.FileCount++;
        }
        return acc.Values.OrderByDescending(r => r.Size).Take(limit).ToList();
    }

    /// <summary>
    /// Two-stage on purpose: group by exact length first (free), then hash only
    /// files that share a length. Hashing a whole drive is the slow part; this
    /// usually skips 90% of it.
    /// </summary>
    static List<FsNode> FindDuplicates(List<FsNode> files, int limit, CancellationToken stop)
    {
        var bySize = files.Where(f => f.Size > 0)
                          .GroupBy(f => f.Size)
                          .Where(g => g.Count() > 1)
                          .OrderByDescending(g => g.Key);   // biggest first: that is where the space is

        var outRows = new List<FsNode>();
        using var sha = System.Security.Cryptography.SHA256.Create();
        foreach (var group in bySize)
        {
            var buckets = new Dictionary<string, List<FsNode>>(StringComparer.Ordinal);
            foreach (var f in group)
            {
                stop.ThrowIfCancellationRequested();
                string hash;
                try { hash = Hash(sha, f.FullPath, f.Size, stop); }
                catch (Exception e) when (e is not OperationCanceledException) { continue; }
                if (!buckets.TryGetValue(hash, out var list)) buckets[hash] = list = new List<FsNode>();
                list.Add(f);
            }
            foreach (var kv in buckets.Where(kv => kv.Value.Count > 1))
            {
                foreach (var f in kv.Value)
                {
                    f.Owner = $"{kv.Value.Count} copies";
                    outRows.Add(f);
                }
            }
            if (outRows.Count >= limit) break;
        }
        return outRows.OrderByDescending(r => r.Size).Take(limit).ToList();
    }

    static string Hash(System.Security.Cryptography.SHA256 sha, string path, long size, CancellationToken stop)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var buffer = new byte[1 << 16];
        long remaining = size;
        while (remaining > 0)
        {
            if (stop.IsCancellationRequested) { sha.Initialize(); stop.ThrowIfCancellationRequested(); }
            int read = (int)Math.Min(buffer.Length, remaining);
            int got = fs.Read(buffer, 0, read);
            if (got <= 0) break;
            sha.TransformBlock(buffer, 0, got, null, 0);
            remaining -= got;
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }
}
