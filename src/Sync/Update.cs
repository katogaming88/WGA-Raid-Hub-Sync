using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sync;

/// <summary>
/// Finds and installs a newer Sync from this repository's GitHub releases (sync #45). The download
/// address is built from the version alone, so nothing in the answer chooses what gets run.
/// </summary>
internal sealed class Update(HttpClient http, string folder)
{
    private const string Repo = "katogaming88/WGA-Raid-Hub-Sync";
    private const string SetupName = "WGA-Raid-Hub-Sync-Setup.exe";

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WGA Raid Hub Sync", "update");

    /// <summary>The release tag's version when it's newer than this one, else null.</summary>
    internal static Version? Newer(string? tag, string current) =>
        Version.TryParse(tag?.TrimStart('v'), out var latest) && Version.TryParse(current, out var mine) && latest > mine
            ? latest : null;

    /// <summary>The newer version if there is one. Failed is true when GitHub couldn't be asked.</summary>
    public async Task<(Version? Newer, bool Failed)> CheckAsync(string current, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            request.Headers.UserAgent.ParseAdd("WGA-Raid-Hub-Sync"); // GitHub refuses a request without one.
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return (null, true);
            var release = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            // A release is listed before its files finish uploading: nothing to offer until the setup is there.
            var ready = release.GetProperty("assets").EnumerateArray().Any(a => a.GetProperty("name").GetString() == SetupName);
            return (ready ? Newer(release.GetProperty("tag_name").GetString(), current) : null, false);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException
            or NotSupportedException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, true);
        }
    }

    /// <summary>Downloads that version's setup program and returns its path, or null when it couldn't.</summary>
    public async Task<string?> DownloadAsync(Version version, CancellationToken ct)
    {
        var path = Path.Combine(folder, SetupName);
        try
        {
            Directory.CreateDirectory(folder);
            using var response = await http.GetAsync($"https://github.com/{Repo}/releases/download/v{version}/{SetupName}", ct);
            if (!response.IsSuccessStatusCode) return null;
            await File.WriteAllBytesAsync(path, await response.Content.ReadAsByteArrayAsync(ct), ct);
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Starts the setup program; it waits for Sync to close, installs over it and reopens it.</summary>
    public static bool Install(string setup)
    {
        try
        {
            Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE") { UseShellExecute = false });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }
}
