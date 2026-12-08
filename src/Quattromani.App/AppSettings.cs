using System.Text.Json;

namespace Quattromani.App;

/// <summary>Small user preferences, in ~/.quattromani/settings.json.</summary>
static class AppSettings
{
    static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".quattromani", "settings.json");

    sealed class Data
    {
        /// <summary>Id of the terminal used by "Launch agent" (see <see cref="AgentLauncher.Terminals"/>); null = system default.</summary>
        public string? Terminal { get; set; }
        /// <summary>Look for a newer release at startup (see <see cref="UpdateChecker"/>).</summary>
        public bool CheckForUpdates { get; set; } = true;
        public DateTime? LastUpdateCheck { get; set; }
        /// <summary>Version the user chose to skip in the "update available" dialog.</summary>
        public string? SkippedVersion { get; set; }
    }

    static Data Load()
    {
        try { return JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    static void Update(Action<Data> change)
    {
        var data = Load();
        change(data);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // a preference is not worth an error
    }

    public static string? Terminal
    {
        get => Load().Terminal;
        set => Update(d => d.Terminal = value);
    }

    public static bool CheckForUpdates
    {
        get => Load().CheckForUpdates;
        set => Update(d => d.CheckForUpdates = value);
    }

    public static DateTime? LastUpdateCheck
    {
        get => Load().LastUpdateCheck;
        set => Update(d => d.LastUpdateCheck = value);
    }

    public static string? SkippedVersion
    {
        get => Load().SkippedVersion;
        set => Update(d => d.SkippedVersion = value);
    }
}
