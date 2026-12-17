using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using Quattromani.Core;

namespace Quattromani.App;

/// <summary>
/// Backup of unsaved work: every few seconds, if a document changed, it writes a copy of it in
/// ~/.quattromani/recovery. It is deleted when the document is saved or closed on purpose; if the app is interrupted
/// (error, freeze, shutdown) it stays there and at the next start the user is offered to restore it.
/// </summary>
sealed class Recovery
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".quattromani", "recovery");
    static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    static readonly TimeSpan KeepStale = TimeSpan.FromDays(14);

    sealed record Meta(string? Path, DateTime SavedAt);

    readonly Workspace _workspace;
    readonly object _write = new();
    string CopyFile(DocSession s) => Path.Combine(Dir, $"{Environment.ProcessId}-{s.Seq}.quattromani");

    public Recovery(Workspace workspace) => _workspace = workspace;

    public void Start()
    {
        foreach (var s in _workspace.Sessions) Track(s);
        _workspace.SessionAdded += Track;
        _workspace.SessionRemoved += Delete; // closed on purpose (saved or discarded): nothing to recover
        new DispatcherTimer(Interval, DispatcherPriority.Background, (_, _) => Tick()).Start();
    }

    // Saved or opened: the backup is no longer needed.
    void Track(DocSession s) => s.Files.StateChanged += () => { if (!s.Files.IsDirty) Delete(s); };

    void Tick()
    {
        foreach (var s in _workspace.Sessions)
        {
            if (!s.Files.IsDirty || s.Bus.Version == s.RecoveryVersion) continue;
            _ = Task.Run(() => Write(s)); // serializing a document with images must not freeze the interface
        }
    }

    /// <summary>Writes the copies of all the modified documents now.</summary>
    public void WriteAll()
    {
        foreach (var s in _workspace.Sessions) Write(s);
    }

    /// <summary>Writes the copy now; false if there was nothing to save or the write failed.</summary>
    public bool Write(DocSession s)
    {
        lock (_write)
        {
            try
            {
                if (!s.Files.IsDirty) return false;
                var (json, version) = s.Bus.Read(d => (DocumentFile.Save(d), d.Version));
                Directory.CreateDirectory(Dir);
                var copy = CopyFile(s);
                var tmp = copy + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, copy, overwrite: true);
                File.WriteAllText(Path.ChangeExtension(copy, ".json"), JsonSerializer.Serialize(new Meta(s.Files.CurrentPath, DateTime.Now)));
                s.RecoveryVersion = version;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false; // this is a courtesy save: if it fails, try again next round
            }
        }
    }

    public void Delete(DocSession s)
    {
        lock (_write)
        {
            s.RecoveryVersion = -1;
            var copy = CopyFile(s);
            try { File.Delete(copy); File.Delete(Path.ChangeExtension(copy, ".json")); File.Delete(copy + ".tmp"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The copies left by instances that no longer exist, most recent first.</summary>
    public static List<(string File, string? OriginalPath, DateTime SavedAt)> FindStale()
    {
        var found = new List<(string File, string? Path, DateTime At)>();
        if (!Directory.Exists(Dir)) return [];
        foreach (var file in Directory.EnumerateFiles(Dir, "*.quattromani"))
        {
            // "<pid>-<n>" (an older version wrote just "<pid>").
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file).Split('-')[0], out var pid) || IsRunning(pid)) continue;
            var at = File.GetLastWriteTime(file);
            if (DateTime.Now - at > KeepStale) { Discard(file); continue; }
            string? path = null;
            try { path = JsonSerializer.Deserialize<Meta>(File.ReadAllText(Path.ChangeExtension(file, ".json")), JsonOptions)?.Path; }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            found.Add((file, path, at));
        }
        return found.OrderByDescending(f => f.At).ToList();
    }

    /// <summary>Removes a restored or discarded copy.</summary>
    public static void Discard(string file)
    {
        TryDelete(file);
        TryDelete(Path.ChangeExtension(file, ".json"));
    }

    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool IsRunning(int pid)
    {
        try { return Process.GetProcessById(pid).ProcessName.Contains("Quattromani", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }
}

/// <summary>Log of unexpected errors: ~/.quattromani/crash.log (kept under 1 MB).</summary>
static class CrashLog
{
    static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".quattromani", "crash.log");

    public static void Write(string where, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 1_000_000) File.Delete(FilePath);
            File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where} (v{typeof(CrashLog).Assembly.GetName().Version?.ToString(3)}, {Environment.OSVersion})\n{ex}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Console.Error.WriteLine($"{where}: {ex}");
    }
}
