using System.Diagnostics;
using System.IO;
using VB = Microsoft.VisualBasic.FileIO.FileSystem;
using VBUI = Microsoft.VisualBasic.FileIO.UIOption;
using VBRecycle = Microsoft.VisualBasic.FileIO.RecycleOption;

namespace SizeLS.Util;

public static class Shell
{
    public static void Open(FsPathItem item)
    {
        try
        {
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            MessageBox.Show($"Cannot open:\n{item.Path}\n\n{e.Message}", "SizeLS");
        }
    }

    /// <summary>Opens Explorer with the item selected, or the folder itself when it is a directory.</summary>
    public static void Reveal(FsPathItem item)
    {
        try
        {
            string arg = item.IsDirectory
                ? $"\"{item.Path}\""
                : $"/select,\"{item.Path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arg) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            MessageBox.Show($"Explorer failed: {e.Message}", "SizeLS");
        }
    }

    public static void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }

    // These run in the background and return what went wrong, or null when it worked, so
    // the caller only updates its list for things that really happened.

    /// <summary>Recycle Bin by default. Permanent delete is a separate, deliberate call.</summary>
    public static string? Delete(string path, bool isDirectory, bool permanent) => Try(() =>
    {
        var how = permanent ? VBRecycle.DeletePermanently : VBRecycle.SendToRecycleBin;
        if (isDirectory) VB.DeleteDirectory(path, VBUI.OnlyErrorDialogs, how);
        else VB.DeleteFile(path, VBUI.OnlyErrorDialogs, how);
    });

    public static string? Copy(string source, string targetDir) => Try(() =>
    {
        var dest = Path.Combine(targetDir, Path.GetFileName(source));
        if (Path.Exists(dest)) throw new IOException($"{dest} already exists.");
        if (Directory.Exists(source)) VB.CopyDirectory(source, dest, overwrite: false);
        else VB.CopyFile(source, dest, overwrite: false);
    });

    public static string? Move(string source, string targetDir) => Try(() =>
    {
        var dest = Path.Combine(targetDir, Path.GetFileName(source));
        if (Path.Exists(dest)) throw new IOException($"{dest} already exists.");
        if (Directory.Exists(source)) VB.MoveDirectory(source, dest, overwrite: false);
        else VB.MoveFile(source, dest, overwrite: false);
    });

    static string? Try(Action act)
    {
        try { act(); return null; }
        catch (Exception e) { return e.Message; }
    }

    public static void Properties(FsPathItem item)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(item.Path);
        sb.AppendLine($"Type: {(item.IsDirectory ? "Folder" : "File")}");
        sb.AppendLine($"Size: {Format.Size(item.Size)}  ({Format.Raw(item.Size)} bytes)");
        if (item.IsDirectory)
        {
            sb.AppendLine($"Files: {Format.Count(item.FileCount)}");
            sb.AppendLine($"Folders: {Format.Count(item.DirCount)}");
        }
        sb.AppendLine($"Created: {Format.Time(item.Created)}");
        sb.AppendLine($"Modified: {Format.Time(item.Modified)}");
        sb.AppendLine($"Accessed: {Format.Time(item.Accessed)}");
        sb.AppendLine($"Attributes: {item.Attr}");
        MessageBox.Show(sb.ToString(), "Properties");
    }
}

/// <summary>Flat view of a node for the shell helpers, so they never touch FsNode directly.</summary>
public readonly record struct FsPathItem(
    string Path, bool IsDirectory, long Size, int FileCount, int DirCount,
    DateTime Created, DateTime Modified, DateTime Accessed, FileAttributes Attr);
