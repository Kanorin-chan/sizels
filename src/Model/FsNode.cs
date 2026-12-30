namespace SizeLS.Model;

/// <summary>
/// One file or one directory in a scanned tree.
/// Deliberately lean: a whole-drive scan makes millions of these, and every field
/// here is paid for by every one of them.
/// </summary>
public sealed class FsNode
{
    public int Id;
    public string Name = "";
    public FsNode? Parent;

    /// <summary>
    /// FullPath is NOT stored per node. A drive scan makes ~3M of these and an
    /// average path is ~90 chars — 600 MB of strings for information that is
    /// already in the parent chain. Only the root carries a real path; everything
    /// else builds it on demand and caches it, so a path is paid for only when
    /// something actually looks at that row.
    /// </summary>
    string? _fullPath;

    public string FullPath => _fullPath ??= BuildPath();

    string BuildPath()
    {
        var chain = new List<FsNode>();
        FsNode? cur = this;
        while (cur is not null && cur._fullPath is null) { chain.Add(cur); cur = cur.Parent; }

        var sb = new System.Text.StringBuilder(cur is null ? "" : cur._fullPath!);
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            if (sb.Length > 0 && sb[^1] != '\\') sb.Append('\\');
            sb.Append(chain[i].Name);
        }
        return sb.ToString();
    }

    /// <summary>Length of FullPath without building it, for looking at millions of rows.</summary>
    public int PathLength()
    {
        int len = 0;
        for (FsNode? n = this; n is not null; n = n.Parent)
        {
            if (n._fullPath is not null)
                return n._fullPath.Length + len - (len > 0 && n._fullPath.EndsWith('\\') ? 1 : 0);
            len += n.Name.Length + 1;
        }
        return Math.Max(0, len - 1);
    }

    /// <summary>The node for [path] if it is this folder or anywhere inside it.</summary>
    public FsNode? At(string path)
    {
        if (string.Equals(FullPath, path, StringComparison.OrdinalIgnoreCase)) return this;
        string under = FullPath.TrimEnd('\\') + "\\";
        if (!path.StartsWith(under, StringComparison.OrdinalIgnoreCase)) return null;
        FsNode? at = this;
        foreach (var part in path[under.Length..].Split('\\'))
        {
            at = at.Children?.Find(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (at is null) return null;
        }
        return at;
    }

    /// <summary>Set only by the scan for the root node, and by load from a saved project.</summary>
    public void SetRootPath(string path) => _fullPath = path;

    /// <summary>null until the scan reaches this directory.</summary>
    public List<FsNode>? Children;

    public bool IsDirectory;

    /// <summary>Files: own length. Directories: sum of the whole subtree.</summary>
    public long Size;

    /// <summary>Directories only: recursive counts.</summary>
    public int FileCount;
    public int DirCount;

    public int Depth;
    public DateTime Created;
    public DateTime Modified;
    public DateTime Accessed;

    /// <summary>
    /// This folder's own write time as measured when the scan walked it.
    /// NOT the same as Modified: Modified is the copy stored in the PARENT's index
    /// entry, and NTFS lets that copy lag the folder's real record by a few
    /// milliseconds. A progressive rescan must compare a self-stat against a
    /// self-stat, or every folder looks changed forever.
    /// </summary>
    public DateTime ScanStamp;
    public FileAttributes Attr;
    public string Owner = "";

    /// <summary>Enumeration of this folder failed (access denied, path too long...).</summary>
    public bool Error;

    /// <summary>
    /// True when this directory was cut off by MaxDepth: its Size was measured by a
    /// walk that built no nodes, so it has no Children but a real size.
    /// </summary>
    public bool Capped;

    /// <summary>Bytes of files counted here without getting their own node. The bottom-up size pass adds this back in.</summary>
    public long FoldedBytes;
    public int FoldedFiles;

    /// <summary>Immediate entries recorded when this folder was last walked. Together with
    /// Modified this is what a progressive rescan compares against.</summary>
    public int EntryCount;

    public bool IsHidden => (Attr & (FileAttributes.Hidden | FileAttributes.System)) != 0;
    public bool IsReparse => (Attr & FileAttributes.ReparsePoint) != 0;

    /// <summary>Size of this node as a share of [parent]'s size, 0..100.</summary>
    public double PercentOfParent =>
        Parent is null || Parent.Size <= 0 ? 100d : Math.Round(Size * 100d / Parent.Size, 2);
}
