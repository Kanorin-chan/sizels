using System.IO;
using SizeLS.Model;

namespace SizeLS.Scan;

/// <summary>
/// "Remove from the list without deleting": see what a folder WOULD free before
/// committing to deleting it. Nothing is touched on disk — this is a set of paths
/// and arithmetic.
/// </summary>
public sealed class WhatIf
{
    /// <summary>Path -> bytes. Only the topmost marked folders: one inside a marked folder is already counted.</summary>
    readonly Dictionary<string, long> _marks = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _marks.Count;
    public long FreedBytes => _marks.Values.Sum();

    public bool Add(FsNode n)
    {
        for (var p = n.Parent; p is not null; p = p.Parent)
            if (_marks.ContainsKey(p.FullPath)) return false;
        string under = n.FullPath.TrimEnd('\\') + "\\";
        foreach (var s in _marks.Keys.Where(p => p.StartsWith(under, StringComparison.OrdinalIgnoreCase)).ToList()) _marks.Remove(s);
        _marks[n.FullPath] = n.Size;
        return true;
    }

    /// <summary>Marked itself, or inside something marked.</summary>
    public bool Covers(FsNode n)
    {
        if (_marks.Count == 0) return false;
        for (FsNode? p = n; p is not null; p = p.Parent)
            if (_marks.ContainsKey(p.FullPath)) return true;
        return false;
    }

    public void Remove(FsNode n) => _marks.Remove(n.FullPath);
    public void Clear() => _marks.Clear();

    /// <summary>After a rescan or a delete: take the new sizes, forget what is gone.</summary>
    public void Refresh(Func<string, FsNode?> find)
    {
        foreach (var path in _marks.Keys.ToList())
        {
            if (find(path) is { } n) _marks[path] = n.Size;
            else _marks.Remove(path);
        }
    }
}

public readonly record struct DriveInfoRow(string Root, string Label, long Total, long Used, long Free, bool Ready, string Type);

public static class Drives
{
    public static List<DriveInfoRow> List()
    {
        var rows = new List<DriveInfoRow>();
        foreach (var d in DriveInfo.GetDrives())
        {
            string type = "?";
            try
            {
                type = d.DriveType.ToString();
                if (d.IsReady)
                {
                    long total = d.TotalSize, free = d.TotalFreeSpace;
                    rows.Add(new DriveInfoRow(d.Name, d.VolumeLabel, total, total - free, free, true, type));
                    continue;
                }
            }
            catch { }
            // Asking an empty DVD drive or card reader for its label throws, so do not ask.
            rows.Add(new DriveInfoRow(d.Name, "", 0, 0, 0, false, type));
        }
        return rows;
    }
}
