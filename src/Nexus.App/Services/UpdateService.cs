using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace Nexus.App.Services;

public sealed class UpdateCheckResult
{
    public bool Ok { get; set; }
    public bool HasUpdate { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = string.Empty;
    public string ReleaseName { get; set; } = string.Empty;
    public string PublishedAt { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string CheckedAtUtc { get; set; } = string.Empty;
}

/// <summary>
/// Checks GitHub Releases for a newer NEXUS version. Read-only HTTPS request,
/// no data is sent and the app never downloads or installs anything by itself.
/// </summary>
public static class UpdateService
{
    public const string ReleasesPage = "https://github.com/giupyyy/nexus-v2/releases";
    private const string LatestReleaseApi = "https://api.github.com/repos/giupyyy/nexus-v2/releases/latest";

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
            CheckedAtUtc = DateTime.UtcNow.ToString("O")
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
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? string.Empty) : string.Empty;
            result.LatestVersion = tag.TrimStart('v', 'V');
            result.ReleaseUrl = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? string.Empty) : ReleasesPage;
            result.ReleaseName = root.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
            result.PublishedAt = root.TryGetProperty("published_at", out var p) ? (p.GetString() ?? string.Empty) : string.Empty;
            result.Ok = true;

            if (TryParseVersion(result.LatestVersion, out var latest) && TryParseVersion(result.CurrentVersion, out var current))
            {
                result.HasUpdate = latest > current;
            }
            result.Message = result.HasUpdate
                ? $"Version {result.LatestVersion} is available on GitHub."
                : "You are up to date.";
            return result;
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = $"Could not check for updates: {ex.Message}";
            return result;
        }
    }

    private static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOfAny(new[] { '-', '+', ' ' });
        if (dash >= 0) clean = clean[..dash];
        return Version.TryParse(clean, out var parsed) && (version = parsed) != null;
    }
}
