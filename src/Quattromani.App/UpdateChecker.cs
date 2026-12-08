using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Quattromani.App;

/// <summary>Looks for a newer release on GitHub and tells the user. It never downloads or installs anything.</summary>
static class UpdateChecker
{
    const string LatestUrl = "https://api.github.com/repos/cbuzi/quattromani-draw/releases/latest";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static Version Current => typeof(UpdateChecker).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    public sealed record Release(Version Version, string Url);

    /// <summary>The latest release, or null if it cannot be determined (offline, rate limited, bad answer...).</summary>
    public static async Task<Release?> LatestAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            request.Headers.UserAgent.ParseAdd($"Quattromani-Draw/{Current}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var tag = json.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v');
            var url = json.RootElement.GetProperty("html_url").GetString();
            return Version.TryParse(tag, out var version) && url != null ? new Release(version, url) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>Automatic check at startup: at most once a day, silent unless a newer version (not skipped) exists.</summary>
    public static async Task CheckAtStartupAsync()
    {
        if (!AppSettings.CheckForUpdates || Current == new Version(0, 0, 0)) return;
        if (AppSettings.LastUpdateCheck is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(24)) return;
        var release = await LatestAsync();
        if (release == null) return; // not recorded: the next start tries again
        AppSettings.LastUpdateCheck = DateTime.UtcNow;
        if (release.Version <= Current || release.Version.ToString() == AppSettings.SkippedVersion) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
            App.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner } ? PromptAsync(owner, release) : Task.CompletedTask);
    }

    /// <summary>The "update available" dialog: Download opens the release page, Skip silences this version.</summary>
    static async Task PromptAsync(Window owner, Release release)
    {
        var choice = await ConfirmWindow.ShowAsync(owner, $"Quattromani Draw {release.Version} is available",
            $"You are using version {Current}. Download the new version from the release page and replace the app.",
            saveText: "Download", discardText: "Skip this version", cancelText: "Later");
        if (choice == ConfirmWindow.Choice.Save) OpenUrl(release.Url);
        else if (choice == ConfirmWindow.Choice.Discard) AppSettings.SkippedVersion = release.Version.ToString();
    }

    /// <summary>Manual check (About window): ignores the daily limit and skipped versions. Returns a one-line result.</summary>
    public static async Task<string> CheckNowAsync(Window owner)
    {
        var release = await LatestAsync();
        AppSettings.LastUpdateCheck = release == null ? AppSettings.LastUpdateCheck : DateTime.UtcNow;
        if (release == null) return "Couldn't reach GitHub.";
        if (release.Version <= Current) return "You're up to date.";
        await PromptAsync(owner, release);
        return $"Version {release.Version} is available.";
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
