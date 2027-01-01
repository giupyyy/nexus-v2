using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace Nexus.App.Services;

public sealed class UpdateAsset
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public long Size { get; set; }
    // Lowercase hex SHA-256 from the GitHub release asset digest (empty when GitHub did not provide one).
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class UpdateCheckResult
{
    public bool Ok { get; set; }
    public bool HasUpdate { get; set; }
    // True when the user chose "Skip this version" for the newest release.
    public bool Skipped { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = string.Empty;
    public string ReleaseName { get; set; } = string.Empty;
    public string PublishedAt { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string CheckedAtUtc { get; set; } = string.Empty;
    // installer | portable: which package fits the running copy of NEXUS.
    public string InstallMode { get; set; } = "installer";
    public UpdateAsset? Installer { get; set; }
    public UpdateAsset? Portable { get; set; }
}

/// <summary>
/// Checks GitHub Releases for a newer NEXUS version. Read-only HTTPS request,
/// no user data is sent. Downloads and installs are handled by UpdateInstaller.
/// </summary>
public static class UpdateService
{
    public const string ReleasesPage = "https://github.com/giupyyy/nexus-v2/releases";
    private const string LatestReleaseApi = "https://api.github.com/repos/giupyyy/nexus-v2/releases/latest";
    private const string DownloadPrefix = "https://github.com/giupyyy/nexus-v2/releases/download/";
    private const string PortableAssetName = "NEXUS-win-x64.zip";

    private static HttpClient? _http;

    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var result = new UpdateCheckResult
        {
            CurrentVersion = CurrentVersion,
            CheckedAtUtc = DateTime.UtcNow.ToString("O"),
            InstallMode = UpdateInstaller.IsInstalledApp() ? "installer" : "portable"
        };
        try
        {
            _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            req.Headers.UserAgent.ParseAdd("NEXUS-Desktop-UpdateCheck");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);

            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                result.Ok = true;
                result.Message = "No published release found on GitHub yet. You are on the newest build.";
                return result;
            }
            if (!resp.IsSuccessStatusCode)
            {
                result.Message = $"GitHub returned {(int)resp.StatusCode}. Try again later.";
                return result;
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseReleaseJson(json, result.CurrentVersion);
            parsed.CheckedAtUtc = result.CheckedAtUtc;
            parsed.InstallMode = result.InstallMode;
            return parsed;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = $"Could not check for updates: {ex.Message}";
            return result;
        }
    }

    /// <summary>Parses the GitHub /releases/latest JSON. Pure function so it can be tested without network.</summary>
    public static UpdateCheckResult ParseReleaseJson(string json, string currentVersion)
    {
        var result = new UpdateCheckResult
        {
            CurrentVersion = currentVersion,
            CheckedAtUtc = DateTime.UtcNow.ToString("O")
        };
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? string.Empty) : string.Empty;
            result.LatestVersion = tag.TrimStart('v', 'V');
            result.ReleaseUrl = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? ReleasesPage) : ReleasesPage;
            if (string.IsNullOrWhiteSpace(result.ReleaseUrl)) result.ReleaseUrl = ReleasesPage;
            result.ReleaseName = root.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
            result.PublishedAt = root.TryGetProperty("published_at", out var p) ? (p.GetString() ?? string.Empty) : string.Empty;
            result.Notes = root.TryGetProperty("body", out var b) ? (b.GetString() ?? string.Empty) : string.Empty;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var parsed = ParseAsset(asset);
                    if (parsed == null) continue;
                    if (IsInstallerAsset(parsed.Name, result.LatestVersion))
                    {
                        // Prefer the installer whose name matches the release version.
                        var exact = parsed.Name.Equals($"NEXUS-Setup-{result.LatestVersion}.exe", StringComparison.OrdinalIgnoreCase);
                        if (result.Installer == null || exact) result.Installer = parsed;
                    }
                    else if (parsed.Name.Equals(PortableAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Portable = parsed;
                    }
                }
            }

            result.Ok = true;
            result.HasUpdate = IsNewerVersion(result.CurrentVersion, result.LatestVersion);
            result.Message = result.HasUpdate
                ? $"Version {result.LatestVersion} is available on GitHub."
                : "You are up to date.";
            return result;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = $"Could not read the release information: {ex.Message}";
            return result;
        }
    }

    private static UpdateAsset? ParseAsset(JsonElement asset)
    {
        try
        {
            var name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? string.Empty) : string.Empty;
            if (string.IsNullOrWhiteSpace(name) || !IsSafeDownloadUrl(url)) return null;
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
            var digest = asset.TryGetProperty("digest", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
            var sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].Trim() : string.Empty;
            if (sha.Length != 64) sha = string.Empty;
            return new UpdateAsset { Name = name, Url = url, Size = size, Sha256 = sha.ToLowerInvariant() };
        }
        catch
        {
            return null;
        }
    }

    private static bool IsInstallerAsset(string name, string latestVersion) =>
        name.Equals($"NEXUS-Setup-{latestVersion}.exe", StringComparison.OrdinalIgnoreCase) ||
        (name.StartsWith("NEXUS-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    private static bool IsSafeDownloadUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        url.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsNewerVersion(string? current, string? latest)
    {
        return TryParseVersion(latest, out var latestVersion) &&
               TryParseVersion(current, out var currentVersion) &&
               latestVersion > currentVersion;
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOfAny(new[] { '-', '+', ' ' });
        if (dash >= 0) clean = clean[..dash];
        return Version.TryParse(clean, out var parsed) && (version = parsed) != null;
    }
}
