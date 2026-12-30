using System.Text.Json;

namespace SizeLS.Util;

/// <summary>What the window remembers between runs.</summary>
public sealed class AppSettings
{
    /// <summary>Folders scanned before, newest last. Drives are always listed, so they are not kept here.</summary>
    public List<string> Folders { get; set; } = new();
    public string Theme { get; set; } = "Windows";
    public string Unit { get; set; } = "Auto";
    public string View { get; set; } = "List";
    public string Columns { get; set; } = "";

    public bool IncludeFiles { get; set; } = true;
    public bool IncludeHidden { get; set; } = true;
    public bool IncludeSystem { get; set; } = true;
    public bool FollowReparsePoints { get; set; }
    public bool FetchOwner { get; set; }
    public int MaxDepth { get; set; }
    public long MinFileBytes { get; set; }
    public int ReportLimit { get; set; } = 2000;

    /// <summary>Window size at 100% scaling, so it opens the same on any screen.</summary>
    public int WindowWidth { get; set; } = 1040;
    public int WindowHeight { get; set; } = 660;
    public bool Maximized { get; set; }

    public static string StorePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SizeLS", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(StorePath)) ?? new AppSettings();
        }
        catch { return new AppSettings(); }   // a broken settings file must never stop the app opening
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
