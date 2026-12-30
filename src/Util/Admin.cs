using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SizeLS.Util;

/// <summary>Running with administrator rights: whether we do, and starting again with them.</summary>
public static class Admin
{
    public static bool Is => Environment.IsPrivilegedProcess;

    /// <summary>Starts this program again as administrator; Windows asks first.
    /// null = started, "" = the person said no, otherwise what went wrong.</summary>
    public static string? Restart(IEnumerable<string> args)
    {
        const int Cancelled = 1223;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = Process.Start(start);
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == Cancelled) { return ""; }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>
    /// An administrator is still refused by folders such as System Volume Information. Backup
    /// programs read them with a right that administrators have but that starts switched off.
    /// This switches it on. False when we do not have it.
    /// </summary>
    public static bool ReadEverything()
    {
        if (!Is) return false;
        const uint AdjustAndQuery = 0x20 | 0x8, Enabled = 2;
        if (!OpenProcessToken(GetCurrentProcess(), AdjustAndQuery, out var token)) return false;
        try
        {
            var want = new Privilege { Count = 1, Attributes = Enabled };
            return LookupPrivilegeValue(null, "SeBackupPrivilege", out want.Id)
                && AdjustTokenPrivileges(token, false, ref want, 0, 0, 0)
                && Marshal.GetLastPInvokeError() == 0;   // it "succeeds" even when nothing was switched on
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Privilege { public int Count; public long Id; public uint Attributes; }

    [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string? system, string name, out long id);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(nint token, bool disableAll, ref Privilege want, int size, nint before, nint beforeSize);
}
