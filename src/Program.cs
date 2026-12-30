using SizeLS.UI;
using SizeLS.Util;

namespace SizeLS;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // cmd\sizels.com is this same program marked as a console one, so a terminal waits
        // for the answer. Asked for the window, it hands over and gives the terminal back.
        string self = Environment.ProcessPath ?? "";
        if (args.Length == 0 && self.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.ChangeExtension(self, ".exe")) { UseShellExecute = true });
            return;
        }

        Admin.ReadEverything();   // only does something when started as administrator

        // "-window [folder]" is how the window starts itself again as administrator.
        string? open = null;
        if (args.Length > 0 && args[0] == MainForm.WindowFlag) open = args.ElementAtOrDefault(1) ?? "";
        else if (Cli.TryRun(args)) return;

        // A crash inside a message handler shows up as a modal "Microsoft .NET" dialog
        // that blocks the window and tells you nothing. Log the real exception where it
        // can be read, and say where that log is.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Crash(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));

        ApplicationConfiguration.Initialize();
        var window = new MainForm();
        if (!string.IsNullOrEmpty(open)) window.Shown += (_, _) => window.OpenPath(open);
        Application.Run(window);
    }

    static void Crash(Exception? e)
    {
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SizeLS", "error.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"\n=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n{e}\n");
        }
        catch { }

        MessageBox.Show(
            $"{e?.GetType().Name}: {e?.Message}\n\nFull stack: {path}",
            "SizeLS crashed", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
