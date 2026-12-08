using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using FastEdit.Models;
using FastEdit.Services.Interfaces;

namespace FastEdit.Services;

public class UpdateService : IUpdateService
{
    private static readonly HttpClient _httpClient = CreateHttpClient();
    private const string ReleasesUrl = "https://api.github.com/repos/gumuller/fastedit/releases/latest";

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Add("User-Agent", "FastEdit-UpdateChecker");
        client.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");
        return client;
    }

    public async Task<UpdateInfo?> CheckForUpdatesAsync()
    {
        try
        {
            using var response = await _httpClient.GetAsync(ReleasesUrl);
            if (!response.IsSuccessStatusCode)
                return null;

            var json = await response.Content.ReadFromJsonAsync<JsonElement>();

            var tagName = json.GetProperty("tag_name").GetString() ?? "";
            var latestVersion = ParseVersion(tagName);
            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

            if (!IsNewerVersion(latestVersion, currentVersion))
                return null;

            var htmlUrl = json.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? "" : "";
            var releaseNotes = json.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
            var downloadUrl = SelectDownloadUrl(json, RuntimeInformation.ProcessArchitecture, htmlUrl);

            return new UpdateInfo
            {
                Version = tagName,
                ReleaseNotes = releaseNotes,
                DownloadUrl = downloadUrl,
                HtmlUrl = htmlUrl
            };
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsNewerVersion(Version latest, Version current)
    {
        var normLatest = new Version(
            Math.Max(0, latest.Major),
            Math.Max(0, latest.Minor),
            Math.Max(0, latest.Build));
        var normCurrent = new Version(
            Math.Max(0, current.Major),
            Math.Max(0, current.Minor),
            Math.Max(0, current.Build));
        return normLatest > normCurrent;
    }

    internal static string SelectDownloadUrl(
        JsonElement releaseJson,
        Architecture architecture,
        string fallbackUrl)
    {
        if (!releaseJson.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            return fallbackUrl;
        }

        var archToken = architecture == Architecture.Arm64 ? "arm64" : "x64";
        string? setupMatch = null;
        string? portableMatch = null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? "" : "";
            var url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url))
                continue;

            if (!name.Contains(archToken, StringComparison.OrdinalIgnoreCase))
                continue;

            if (name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase))
                setupMatch ??= url;
            else if (name.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase))
                portableMatch ??= url;
        }

        return setupMatch ?? portableMatch ?? fallbackUrl;
    }

    private static Version ParseVersion(string tag)
    {
        var versionString = tag.TrimStart('v', 'V');
        return Version.TryParse(versionString, out var version) ? version : new Version(0, 0, 0);
    }
}
