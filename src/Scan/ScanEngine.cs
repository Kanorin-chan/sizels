using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.ExceptionServices;
using SizeLS.Model;

namespace SizeLS.Scan;

/// <summary>
/// Parallel directory walk, then a bottom-up size pass.
///
/// Workers share one stack of folders still to read. Nobody waits for a "level" to
/// finish, so one huge folder does not hold up the rest of the drive. Each folder is
/// read in a single pass that returns names, sizes and dates together.
/// Sizes cannot be known during the walk (a folder's total needs its children), so
/// they are summed afterwards from the deepest folder upward.
/// </summary>
public sealed class ScanEngine : IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly ScanOptions _opt;
    int _nextId;

    public ScanStats Stats { get; } = new();
    public CancellationToken Token => _cts.Token;

    public ScanEngine(ScanOptions opt) => _opt = opt;

    public void Cancel() => _cts.Cancel();

    public FsNode Scan(string rootPath)
    {
        rootPath = NormaliseRoot(rootPath);
        var root = new FsNode { Id = NewId(), Name = rootPath, IsDirectory = true, Depth = 0 };
        root.SetRootPath(rootPath);
        TryFillMetadata(root);

        WalkFolders(root, node =>
        {
            node.Children = ReadChildren(node);
            return node.Children;
        });

        Retotal(root);
        return root;
    }

    /// <summary>
    /// Quick rescan of a tree already in memory.
    ///
    /// Every folder is probed (one enumeration, no nodes built) and only the ones whose
    /// contents changed are rebuilt. Probing every folder is needed: a folder's write
    /// time moves only when something directly inside it is added, removed or renamed,
    /// so a change deep down leaves every ancestor's timestamp untouched.
    ///
    /// The probe also adds up the file sizes, so a file that only grew is noticed too.
    /// If the rescan is cancelled, the tree goes back to how it was.
    /// </summary>
    public int Rescan(FsNode root)
    {
        int refreshed = 0;
        var undo = new ConcurrentBag<Before>();

        try
        {
            WalkFolders(root, node =>
            {
                if (!Changed(node)) return node.Children;

                undo.Add(new Before(node));
                var old = node.Children;
                var kids = ReadChildren(node);
                KeepKnownFolders(old, kids);
                node.Children = kids;
                Interlocked.Increment(ref refreshed);
                return kids;
            });
        }
        catch
        {
            foreach (var b in undo) b.Restore();
            throw;
        }

        Retotal(root);
        return refreshed;
    }

    /// <summary>What a folder looked like before a rescan rebuilt it.</summary>
    readonly struct Before(FsNode n)
    {
        readonly List<FsNode>? _children = n.Children;
        readonly DateTime _stamp = n.ScanStamp;
        readonly int _entries = n.EntryCount, _foldedFiles = n.FoldedFiles;
        readonly long _foldedBytes = n.FoldedBytes;
        readonly bool _error = n.Error;

        public void Restore()
        {
            n.Children = _children;
            n.ScanStamp = _stamp;
            n.EntryCount = _entries;
            n.FoldedFiles = _foldedFiles;
            n.FoldedBytes = _foldedBytes;
            n.Error = _error;
        }
    }

    /// <summary>
    /// A folder that is still there keeps its old node, so one new file at the top of a
    /// drive does not throw away everything already known below it.
    /// </summary>
    static void KeepKnownFolders(List<FsNode>? old, List<FsNode> kids)
    {
        if (old is null) return;
        var known = new Dictionary<string, FsNode>(StringComparer.Ordinal);
        foreach (var o in old) if (o.IsDirectory && !o.Capped) known[o.Name] = o;
        for (int i = 0; i < kids.Count; i++)
        {
            var k = kids[i];
            if (!k.IsDirectory || k.Capped || !known.TryGetValue(k.Name, out var o)) continue;
            o.Attr = k.Attr;
            o.Created = k.Created;
            o.Modified = k.Modified;
            o.Accessed = k.Accessed;
            o.Owner = k.Owner;
            kids[i] = o;
        }
    }

    /// <summary>Visit every folder once, many at a time. [visit] returns the folder's entries.</summary>
    void WalkFolders(FsNode root, Func<FsNode, List<FsNode>?> visit)
    {
        using var work = new BlockingCollection<FsNode>(new ConcurrentStack<FsNode>());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Exception? failure = null;
        int pending = 1;
        work.Add(root);

        void Worker()
        {
            try
            {
                foreach (var node in work.GetConsumingEnumerable(stop.Token))
                {
                    stop.Token.ThrowIfCancellationRequested();
                    Stats.SetCurrent(node);
                    var kids = visit(node);
                    if (kids is not null)
                        for (int i = 0; i < kids.Count; i++)
                        {
                            // A capped folder was already measured; going into it would
                            // ignore MaxDepth entirely.
                            if (!kids[i].IsDirectory || kids[i].Capped) continue;
                            Interlocked.Increment(ref pending);
                            work.Add(kids[i]);
                        }
                    if (Interlocked.Decrement(ref pending) == 0) work.CompleteAdding();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Interlocked.CompareExchange(ref failure, e, null);
                stop.Cancel();
            }
        }

        var threads = new Thread[Math.Max(1, _opt.Parallelism)];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(Worker) { IsBackground = true, Name = "scan" };
            threads[i].Start();
        }
        foreach (var t in threads) t.Join();

        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
        Token.ThrowIfCancellationRequested();
    }

    readonly record struct Entry(string Name, FileAttributes Attr, long Length,
        DateTime Created, DateTime Modified, DateTime Accessed)
    {
        public bool IsDirectory => (Attr & FileAttributes.Directory) != 0;
    }

    static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        BufferSize = 64 * 1024,
    };

    /// <summary>Everything the options allow in one folder. The scan and the probe both use
    /// this, so they can never disagree about what counts.</summary>
    IEnumerable<Entry> Entries(string path)
    {
        var all = new FileSystemEnumerable<Entry>(path,
            (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), e.Attributes,
                e.IsDirectory ? 0 : e.Length,
                e.CreationTimeUtc.LocalDateTime, e.LastWriteTimeUtc.LocalDateTime, e.LastAccessTimeUtc.LocalDateTime),
            Everything)
        {
            // Junctions are skipped by default: one pointing at its own parent never ends.
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                Accept(e.Attributes)
                && (_opt.FollowReparsePoints || (e.Attributes & FileAttributes.ReparsePoint) == 0)
                && !e.FileName.StartsWith("$MFT", StringComparison.OrdinalIgnoreCase),
        };
        return all;
    }

    /// <summary>Has this folder's own contents changed since it was scanned?</summary>
    bool Changed(FsNode node)
    {
        if (node.Children is null || node.Capped || node.Error) return true;
        try
        {
            if (Directory.GetLastWriteTime(node.FullPath) != node.ScanStamp) return true;

            long known = node.FoldedBytes;
            for (int i = 0; i < node.Children.Count; i++)
                if (!node.Children[i].IsDirectory) known += node.Children[i].Size;

            int count = 0;
            long bytes = 0;
            foreach (var e in Entries(node.FullPath))
            {
                bytes += e.Length;
                if (!e.IsDirectory && !_opt.IncludeFiles) continue;   // counted, but not an entry
                count++;
                if (count > node.EntryCount) return true;
            }
            return count != node.EntryCount || bytes != known;
        }
        catch { return true; }   // cannot tell -> walk it
    }

    /// <summary>Sum every folder from the deepest upward. One pass, no recursion.</summary>
    static void Retotal(FsNode root)
    {
        var dirs = new List<FsNode>();
        var stack = new Stack<FsNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            dirs.Add(n);
            if (n.Children is null) continue;
            for (int i = 0; i < n.Children.Count; i++)
                if (n.Children[i].IsDirectory) stack.Push(n.Children[i]);
        }

        // Parents are always listed before their children, so backwards is bottom-up.
        for (int i = dirs.Count - 1; i >= 0; i--)
        {
            var d = dirs[i];
            if (d.Capped) continue;   // already measured by the node-free walk

            long size = d.FoldedBytes;   // files counted but deliberately given no row
            int files = d.FoldedFiles, subdirs = 0;
            if (d.Children is not null)
                for (int c = 0; c < d.Children.Count; c++)
                {
                    var k = d.Children[c];
                    size += k.Size;
                    if (k.IsDirectory) { files += k.FileCount; subdirs += k.DirCount + 1; }
                    else files++;
                }
            d.Size = size;
            d.FileCount = files;
            d.DirCount = subdirs;
        }
    }

    List<FsNode> ReadChildren(FsNode node)
    {
        var list = new List<FsNode>();
        int level = node.Depth + 1;
        long foldedBytes = 0, bytes = 0;
        int foldedFiles = 0, files = 0, dirs = 0;
        node.Error = false;
        try
        {
            // The folder's OWN write time, measured the way Changed() will measure it.
            // The copy in its parent's listing can lag by a few milliseconds.
            node.ScanStamp = Directory.GetLastWriteTime(node.FullPath);

            foreach (var e in Entries(node.FullPath))
            {
                if (!e.IsDirectory)
                {
                    if (!_opt.IncludeFiles)
                    {
                        // Folder sizes only: the bytes still count, there is just no row.
                        foldedBytes += e.Length;
                        foldedFiles++;
                        files++;
                        bytes += e.Length;
                        continue;
                    }
                    files++;
                    bytes += e.Length;
                    if (_opt.MinFileBytes > 0 && e.Length < _opt.MinFileBytes)
                    {
                        foldedBytes += e.Length;
                        foldedFiles++;
                        continue;
                    }
                }
                else dirs++;

                var child = new FsNode
                {
                    Id = NewId(),
                    Name = e.Name,
                    Parent = node,
                    IsDirectory = e.IsDirectory,
                    Depth = level,
                    Size = e.Length,
                    Attr = e.Attr,
                    Created = e.Created,
                    Modified = e.Modified,
                    Accessed = e.Accessed,
                };

                if (e.IsDirectory && _opt.MaxDepth > 0 && level >= _opt.MaxDepth)
                {
                    // Listed but not opened up: measured without building nodes, so the
                    // parent's total is still honest.
                    child.Capped = true;
                    Measure(child);
                }

                if (_opt.FetchOwner) child.Owner = OwnerOf(child.FullPath, e.IsDirectory);
                list.Add(child);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            node.Error = true;
            Stats.BumpError();
        }

        node.FoldedBytes = foldedBytes;
        node.FoldedFiles = foldedFiles;
        node.EntryCount = list.Count + (_opt.IncludeFiles ? foldedFiles : 0);
        Stats.BumpFiles(files);
        Stats.BumpDirs(dirs);
        Stats.BumpBytes(bytes);
        return list;
    }

    /// <summary>Size and counts of a subtree without building any nodes. Used by MaxDepth.</summary>
    void Measure(FsNode capped)
    {
        var todo = new Stack<string>();
        todo.Push(capped.FullPath);
        while (todo.Count > 0)
        {
            Token.ThrowIfCancellationRequested();
            string dir = todo.Pop();
            long bytes = 0;
            int files = 0, dirs = 0;
            try
            {
                foreach (var e in Entries(dir))
                {
                    if (e.IsDirectory) { dirs++; todo.Push(Path.Combine(dir, e.Name)); }
                    else { files++; bytes += e.Length; }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { Stats.BumpError(); }
            capped.Size += bytes;
            capped.FileCount += files;
            capped.DirCount += dirs;
            Stats.BumpFiles(files);
            Stats.BumpDirs(dirs);
            Stats.BumpBytes(bytes);
        }
    }

    bool Accept(FileAttributes a)
    {
        if (!_opt.IncludeHidden && (a & FileAttributes.Hidden) != 0) return false;
        if (!_opt.IncludeSystem && (a & FileAttributes.System) != 0) return false;
        return true;
    }

    static string OwnerOf(string path, bool isDir)
    {
        try
        {
            var sections = System.Security.AccessControl.AccessControlSections.Owner;
            var sec = isDir
                ? (System.Security.AccessControl.FileSystemSecurity)new DirectoryInfo(path).GetAccessControl(sections)
                : new FileInfo(path).GetAccessControl(sections);
            var sid = sec.GetOwner(typeof(System.Security.Principal.SecurityIdentifier));
            if (sid is null) return "";
            try { return sid.Translate(typeof(System.Security.Principal.NTAccount)).ToString(); }
            catch { return sid.ToString(); }   // an account that no longer exists
        }
        catch { return ""; }
    }

    static void TryFillMetadata(FsNode node)
    {
        try
        {
            var di = new DirectoryInfo(node.FullPath);
            node.Attr = di.Attributes;
            node.Created = di.CreationTime;
            node.Modified = di.LastWriteTime;
            node.Accessed = di.LastAccessTime;
        }
        catch { node.Error = true; }
    }

    int NewId() => Interlocked.Increment(ref _nextId);

    /// <summary>One spelling per folder: full path, backslashes, no trailing slash except on a drive root.</summary>
    public static string NormaliseRoot(string path)
    {
        path = path.Trim().Trim('"').Replace('/', '\\');
        if (path.Length == 0) return "";
        if (path.Length == 2 && path[1] == ':') path += "\\";
        try { path = Path.GetFullPath(path); } catch { return path; }
        return path.EndsWith(":\\") ? path : path.TrimEnd('\\');
    }

    public void Dispose() => _cts.Dispose();
}
