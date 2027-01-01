using System.Net;
using System.Net.Http;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services.Tracking.Parsers;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Valorant: HenrikDev API (unofficial). Polls the player's recent matches while Valorant runs and
/// shortly after it closes. New matches are recorded once; delayed matches are retried via the pending table.
/// </summary>
public sealed class ValorantAdapter : GameAdapterBase
{
    public override string GameId => GameCatalog.Valorant;
    private static readonly HttpClient Http = new() { BaseAddress = new Uri("https://api.henrikdev.xyz/"), Timeout = TimeSpan.FromSeconds(20) };

    private Timer? _timer;
    private int _busy;
    private volatile bool _running;
    private DateTime _pollUntilUtc = DateTime.MinValue;
    private volatile string? _detail;
    private volatile string? _lastError;
    private const int MaxPendingAttempts = 10;

    public override string? Detail => _detail;
    public override string? LastError => _lastError;
    public override bool SupportsHistorySync => true;

    protected override void Initialize()
    {
        _detail = "Uses the HenrikDev API while Valorant is running";
        _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45));
    }

    public override void OnConfigChanged()
    {
        // Trigger a quick check when the user saves/enables.
        if (Runtime.Configs.GetRecord(GameId).Enabled) _ = Task.Run(TickAsync);
    }

    public override void OnGameStarted()
    {
        _running = true;
        _pollUntilUtc = DateTime.UtcNow.AddMinutes(5);
        _ = Task.Run(TickAsync);
    }

    public override void OnGameStopped()
    {
        _running = false;
        _pollUntilUtc = DateTime.UtcNow.AddMinutes(7);
        Runtime.ReportActivity(GameId, false, "Waiting for the API to publish the last matches…");
        _ = Task.Run(TickAsync);
    }

    private static bool Due(PendingTrackedMatch p) =>
        !DateTime.TryParse(p.NextTryUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) || t <= DateTime.UtcNow;

    private async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var rec = Runtime.Configs.GetRecord(GameId);
            if (!rec.Enabled) return;
            var cfg = Runtime.Configs.GetTyped<ValorantTrackingConfig>(GameId);
            var key = SecretProtector.Unprotect(rec.SecretProtected);
            if (string.IsNullOrWhiteSpace(cfg.RiotName) || string.IsNullOrWhiteSpace(cfg.RiotTag) || string.IsNullOrWhiteSpace(key)) return;

            var pending = Runtime.Store.GetPending(GameId);
            // Drop stale pending entries after too many retries.
            foreach (var p in pending.Where(p => p.Attempts >= MaxPendingAttempts)) Runtime.Store.DeletePending(GameId, p.ExternalId);
            pending = pending.Where(p => p.Attempts < MaxPendingAttempts).ToList();

            bool postWindow = DateTime.UtcNow < _pollUntilUtc;
            bool duePending = pending.Any(Due);
            if (!_running && !postWindow && !duePending) return;

            await SyncAsync(rec, cfg, key, pending, includeHistory: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            Runtime.ReportActivity(GameId, false, $"Sync error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>Manual history sync: imports the newest matches from the API, including matches before setup.</summary>
    public override async Task<HistorySyncResult> SyncHistoryAsync()
    {
        var rec = Runtime.Configs.GetRecord(GameId);
        var cfg = Runtime.Configs.GetTyped<ValorantTrackingConfig>(GameId);
        var key = SecretProtector.Unprotect(rec.SecretProtected);
        if (string.IsNullOrWhiteSpace(cfg.RiotName) || string.IsNullOrWhiteSpace(cfg.RiotTag) || string.IsNullOrWhiteSpace(key))
            return new HistorySyncResult { Ok = false, Message = "Finish the Valorant setup first (Riot ID + HenrikDev API key)." };
        if (Interlocked.Exchange(ref _busy, 1) == 1)
            return new HistorySyncResult { Ok = false, Message = "A sync is already running. Try again in a moment." };
        try
        {
            var pending = Runtime.Store.GetPending(GameId);
            var saved = await SyncAsync(rec, cfg, key, pending, includeHistory: true).ConfigureAwait(false);
            if (saved == null)
                return new HistorySyncResult { Ok = false, Message = _lastError ?? "History sync failed." };
            return new HistorySyncResult
            {
                Ok = true,
                Imported = saved.Value,
                Message = saved.Value > 0
                    ? $"History synced: {saved.Value} new match{(saved.Value == 1 ? string.Empty : "es")} imported."
                    : "History synced. No new matches to import."
            };
        }
        catch (Exception ex)
        {
            return new HistorySyncResult { Ok = false, Message = $"History sync failed: {ex.Message}" };
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private async Task<int?> SyncAsync(TrackingConfigRecord rec, ValorantTrackingConfig cfg, string key, List<PendingTrackedMatch> pending, bool includeHistory)
    {
        // Resolve PUUID once (used to find the player in every match).
        if (string.IsNullOrWhiteSpace(cfg.Puuid))
        {
            var acc = await GetAsync($"valorant/v2/account/{Uri.EscapeDataString(cfg.RiotName)}/{Uri.EscapeDataString(cfg.RiotTag)}", key).ConfigureAwait(false);
            if (!acc.Ok)
            {
                _lastError = acc.Error;
                Runtime.ReportActivity(GameId, _running && false, $"API error: {acc.Error}");
                _detail = $"API error: {acc.Error}";
                return null;
            }
            var info = ValorantParser.ParseAccount(acc.Body);
            if (info == null || string.IsNullOrWhiteSpace(info.Puuid))
            {
                _lastError = "Riot ID not found in the API response.";
                _detail = _lastError;
                Runtime.ReportActivity(GameId, false, _detail);
                return null;
            }
            cfg.Puuid = info.Puuid;
            rec.ConfigJson = JsonSerializer.Serialize(cfg, GameConfigService.JsonOpts);
            Runtime.Configs.Save(rec);
        }

        var affinity = string.IsNullOrWhiteSpace(cfg.Affinity) ? "eu" : cfg.Affinity.ToLowerInvariant();
        var platform = string.IsNullOrWhiteSpace(cfg.Platform) ? "pc" : cfg.Platform.ToLowerInvariant();
        var resp = await GetAsync($"valorant/v4/by-puuid/matches/{affinity}/{platform}/{Uri.EscapeDataString(cfg.Puuid)}?size=10", key).ConfigureAwait(false);
        if (!resp.Ok)
        {
            _lastError = resp.Error;
            _detail = $"API error: {resp.Error}";
            Runtime.ReportActivity(GameId, false, _detail);
            return null;
        }

        DateTime baseline = DateTime.MinValue;
        if (DateTime.TryParse(cfg.BaselineUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var b)) baseline = b.ToUniversalTime();

        int saved = 0;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(resp.Body);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in data.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var raw = el.GetRawText();
                    var matchId = ValorantParser.GetMatchId(raw);
                    if (string.IsNullOrWhiteSpace(matchId)) continue;
                    seenIds.Add(matchId);

                    if (Runtime.Store.TrackedMatchExists(GameId, matchId))
                    {
                        Runtime.Store.DeletePending(GameId, matchId);
                        continue;
                    }

                    var startedRaw = ValorantParser.GetStartedAt(raw);
                    DateTime? started = DateTime.TryParse(startedRaw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var st) ? st.ToUniversalTime() : null;
                    if (!includeHistory && baseline != DateTime.MinValue && started.HasValue && started.Value < baseline.AddHours(-3))
                    {
                        // Automatic sync: history from before setup is not imported. Manual history sync imports it.
                        Runtime.Store.DeletePending(GameId, matchId);
                        continue;
                    }

                    var existingPending = pending.FirstOrDefault(p => p.ExternalId == matchId);
                    if (existingPending != null && !Due(existingPending)) continue;

                    if (!ValorantParser.IsCompleted(raw))
                    {
                        SchedulePending(matchId, existingPending, "Match not completed yet");
                        continue;
                    }

                    var tracked = ValorantParser.ParseMatch(raw, cfg.Puuid, cfg.RiotName, cfg.RiotTag);
                    if (tracked == null)
                    {
                        SchedulePending(matchId, existingPending, "Player not in match data yet");
                        continue;
                    }

                    if (Runtime.SaveMatch(tracked)) saved++;
                    Runtime.Store.DeletePending(GameId, matchId);
                }
            }
        }
        catch (JsonException ex)
        {
            _lastError = $"Invalid API response: {ex.Message}";
            _detail = _lastError;
            Runtime.ReportActivity(GameId, false, _detail);
            return null;
        }

        // Pending matches that are no longer in the newest list cannot be resolved by this sync.
        foreach (var p in pending.Where(p => !seenIds.Contains(p.ExternalId) && p.Attempts >= MaxPendingAttempts - 1))
            Runtime.Store.DeletePending(GameId, p.ExternalId);

        _lastError = null;
        _detail = $"Last API check {DateTime.Now:HH:mm}" + (saved > 0 ? $" · {saved} new match saved" : string.Empty);
        Runtime.ReportActivity(GameId, false, _detail);
        return saved;
    }

    private void SchedulePending(string matchId, PendingTrackedMatch? existing, string reason)
    {
        var attempts = (existing?.Attempts ?? 0) + 1;
        var delay = TimeSpan.FromSeconds(Math.Min(600, 45 * attempts));
        Runtime.Store.UpsertPending(new PendingTrackedMatch
        {
            Game = GameId,
            ExternalId = matchId,
            Reason = reason,
            Attempts = attempts,
            NextTryUtc = DateTime.UtcNow.Add(delay).ToString("O"),
            CreatedAtUtc = existing?.CreatedAtUtc ?? DateTime.UtcNow.ToString("O")
        });
        Runtime.ReportActivity(GameId, false, "Waiting for the API to finish the match…");
    }

    private sealed record ApiResponse(bool Ok, string Body, string Error);

    private static async Task<ApiResponse> GetAsync(string relativeUrl, string key)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            req.Headers.TryAddWithoutValidation("Authorization", key);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var res = await Http.SendAsync(req).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (res.IsSuccessStatusCode) return new ApiResponse(true, body, string.Empty);
            var apiMsg = ValorantParser.ExtractErrorMessage(body);
            var msg = res.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "API key rejected",
                HttpStatusCode.TooManyRequests => "Rate limited — will retry",
                HttpStatusCode.NotFound => "Riot ID not found",
                _ => $"HTTP {(int)res.StatusCode}"
            };
            if (!string.IsNullOrWhiteSpace(apiMsg)) msg += $" ({apiMsg})";
            return new ApiResponse(false, body, msg);
        }
        catch (TaskCanceledException)
        {
            return new ApiResponse(false, string.Empty, "Request timed out");
        }
        catch (HttpRequestException ex)
        {
            return new ApiResponse(false, string.Empty, $"Network error: {ex.Message}");
        }
    }

    public override async Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        ValorantTrackingConfig typed;
        try { typed = JsonSerializer.Deserialize<ValorantTrackingConfig>(string.IsNullOrWhiteSpace(cfg.ConfigJson) ? "{}" : cfg.ConfigJson, GameConfigService.JsonOpts) ?? new(); }
        catch { typed = new(); }

        if (string.IsNullOrWhiteSpace(typed.RiotName) || string.IsNullOrWhiteSpace(typed.RiotTag))
            return new TestResult { Ok = false, Message = "Enter your Riot ID name and tag first." };
        if (string.IsNullOrWhiteSpace(secret))
            return new TestResult { Ok = false, Message = "Enter your HenrikDev API key first." };

        var resp = await GetAsync($"valorant/v2/account/{Uri.EscapeDataString(typed.RiotName.Trim())}/{Uri.EscapeDataString(typed.RiotTag.Trim())}", secret.Trim()).ConfigureAwait(false);
        if (!resp.Ok) return new TestResult { Ok = false, Message = $"Connection test failed: {resp.Error}" };

        var info = ValorantParser.ParseAccount(resp.Body);
        if (info == null) return new TestResult { Ok = false, Message = "The API answered, but no account matched that Riot ID." };
        return new TestResult
        {
            Ok = true,
            Message = $"Connected as {info.Name}#{info.Tag}.",
            Detail = $"Region: {info.Region.ToUpperInvariant()}. New matches are recorded automatically while Valorant runs."
        };
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
