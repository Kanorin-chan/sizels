namespace SizeLS.Model;

public sealed class ScanOptions
{
    /// <summary>false = folder sizes only. Much faster, less memory, no file rows.</summary>
    public bool IncludeFiles = true;

    public bool IncludeHidden = true;
    public bool IncludeSystem = true;

    /// <summary>0 = unlimited. Deeper levels are still measured, just not listed.</summary>
    public int MaxDepth = 0;

    /// <summary>Files under this size are counted into their folder but get no row of their own.</summary>
    public long MinFileBytes = 0;

    /// <summary>NTFS owner lookup. Accurate, noticeably slower: off unless asked for.</summary>
    public bool FetchOwner = false;

    /// <summary>Junctions and symlinks are skipped by default — following them loops forever.</summary>
    public bool FollowReparsePoints = false;

    public int Parallelism = Math.Clamp(Environment.ProcessorCount, 2, 16);

    /// <summary>A scan works on its own copy, so changing a setting cannot affect one already running.</summary>
    public ScanOptions Clone() => (ScanOptions)MemberwiseClone();
}

/// <summary>Live counters. The UI polls these on a timer instead of being spammed per file.</summary>
public sealed class ScanStats
{
    long _files, _dirs, _bytes, _errors;
    FsNode? _current;

    public void BumpFiles(long n = 1) => Interlocked.Add(ref _files, n);
    public void BumpDirs(long n = 1) => Interlocked.Add(ref _dirs, n);
    public void BumpBytes(long n) => Interlocked.Add(ref _bytes, n);
    public void BumpError() => Interlocked.Add(ref _errors, 1);
    public void SetCurrent(FsNode n) => Volatile.Write(ref _current, n);

    public long Files => Volatile.Read(ref _files);
    public long Dirs => Volatile.Read(ref _dirs);
    public long Bytes => Volatile.Read(ref _bytes);
    public long Errors => Volatile.Read(ref _errors);
    public string Current => Volatile.Read(ref _current)?.FullPath ?? "";
}
