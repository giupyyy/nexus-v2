using System.Net;
using System.Net.Http;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services.Tracking.Parsers;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// PUBG: official PUBG API (free key). Polls the player's current season matches while PUBG runs and
/// shortly after it closes. Delayed match data is retried through the pending table.
/// </summary>
public sealed class PubgAdapter : GameAdapterBase
{
    public override string GameId => GameCatalog.Pubg;
    private static readonly HttpClient Http = new() { BaseAddress = new Uri("https://api.pubg.com/"), Timeout = TimeSpan.FromSeconds(25) };

    private Timer? _timer;
    private int _busy;
    private volatile bool _running;
    private DateTime _pollUntilUtc = DateTime.MinValue;
    private volatile string? _detail;
    private volatile string? _lastError;
    private string _seasonShard = string.Empty;
    private string _seasonId = string.Empty;
    private DateTime _seasonFetchedUtc = DateTime.MinValue;
    private const int MaxPendingAttempts = 8;

    public override string? Detail => _detail;
    public override string? LastError => _lastError;
    public override bool SupportsHistorySync => true;

    protected override void Initialize()
    {
        _detail = "Uses the official PUBG API while PUBG is running";
        _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60));
    }

    public override void OnConfigChanged()
    {
        _seasonId = string.Empty;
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
        _pollUntilUtc = DateTime.UtcNow.AddMinutes(6);
        Runtime.ReportActivity(GameId, false, "Waiting for the PUBG API to publish the last matches…");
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
            var cfg = Runtime.Configs.GetTyped<PubgTrackingConfig>(GameId);
            var key = SecretProtector.Unprotect(rec.SecretProtected);
            if (string.IsNullOrWhiteSpace(cfg.PlayerName) || string.IsNullOrWhiteSpace(key)) return;

            var pending = Runtime.Store.GetPending(GameId);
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
            _detail = $"Sync error: {ex.Message}";
            Runtime.ReportActivity(GameId, false, _detail);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>Manual history sync: imports the newest season matches from the official API, including matches before setup.</summary>
    public override async Task<HistorySyncResult> SyncHistoryAsync()
    {
        var rec = Runtime.Configs.GetRecord(GameId);
        var cfg = Runtime.Configs.GetTyped<PubgTrackingConfig>(GameId);
        var key = SecretProtector.Unprotect(rec.SecretProtected);
        if (string.IsNullOrWhiteSpace(cfg.PlayerName) || string.IsNullOrWhiteSpace(key))
            return new HistorySyncResult { Ok = false, Message = "Finish the PUBG setup first (player name + API key)." };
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

    private async Task<int?> SyncAsync(TrackingConfigRecord rec, PubgTrackingConfig cfg, string key, List<PendingTrackedMatch> pending, bool includeHistory)
    {
        var shard = string.IsNullOrWhiteSpace(cfg.Shard) ? "steam" : cfg.Shard.ToLowerInvariant();
        if (shard is not ("steam" or "kakao" or "psn" or "xbox")) shard = "steam";
        var playerName = cfg.PlayerName.Trim();

        // Resolve the account id once.
        if (string.IsNullOrWhiteSpace(cfg.PlayerId))
        {
            var pr = await GetAsync($"shards/{shard}/players?filter[playerNames]={Uri.EscapeDataString(playerName)}", key).ConfigureAwait(false);
            if (!pr.Ok) { SetError($"API error: {pr.Error}"); return null; }
            var info = PubgParser.ParsePlayer(pr.Body, playerName);
            if (info == null) { SetError("Player name not found on this shard."); return null; }
            cfg.PlayerId = info.Id;
            rec.ConfigJson = JsonSerializer.Serialize(cfg, GameConfigService.JsonOpts);
            Runtime.Configs.Save(rec);
        }

        // Current season (cached for 6 hours).
        if (string.IsNullOrWhiteSpace(_seasonId) || _seasonShard != shard || (DateTime.UtcNow - _seasonFetchedUtc) > TimeSpan.FromHours(6))
        {
            var sr = await GetAsync($"shards/{shard}/seasons", key).ConfigureAwait(false);
            if (!sr.Ok) { SetError($"API error: {sr.Error}"); return null; }
            var seasonId = PubgParser.ParseCurrentSeasonId(sr.Body);
            if (string.IsNullOrWhiteSpace(seasonId)) { SetError("Current season not found in the API response."); return null; }
            _seasonId = seasonId!;
            _seasonShard = shard;
            _seasonFetchedUtc = DateTime.UtcNow;
        }

        var listResp = await GetAsync($"shards/{shard}/players/{Uri.EscapeDataString(cfg.PlayerId)}/seasons/{Uri.EscapeDataString(_seasonId)}", key).ConfigureAwait(false);
        if (!listResp.Ok) { SetError($"API error: {listResp.Error}"); return null; }
        var matchIds = PubgParser.ParseSeasonMatchIds(listResp.Body);

        DateTime baseline = DateTime.MinValue;
        if (DateTime.TryParse(cfg.BaselineUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var b)) baseline = b.ToUniversalTime();

        int saved = 0;
        foreach (var matchId in matchIds.Take(10))
        {
            if (Runtime.Store.TrackedMatchExists(GameId, matchId))
            {
                Runtime.Store.DeletePending(GameId, matchId);
                continue;
            }
            var existingPending = pending.FirstOrDefault(p => p.ExternalId == matchId);
            if (existingPending != null && !Due(existingPending)) continue;

            // Match endpoint: no rate limit, no auth required (we still send the key header).
            var mr = await GetAnonymousAsync($"shards/{shard}/matches/{Uri.EscapeDataString(matchId)}").ConfigureAwait(false);
            if (!mr.Ok) { SchedulePending(matchId, existingPending, $"Match fetch failed: {mr.Error}"); continue; }

            var matchType = PubgParser.ParseMatchType(mr.Body) ?? string.Empty;
            if (matchType is "training" or "airoyale" or "war") { Runtime.Store.DeletePending(GameId, matchId); continue; }

            var tracked = PubgParser.ParseMatch(mr.Body, cfg.PlayerId, playerName);
            if (tracked == null) { SchedulePending(matchId, existingPending, "Player not in match data yet"); continue; }

            if (!includeHistory && baseline != DateTime.MinValue && DateTime.TryParse(tracked.EndedAtUtc ?? tracked.StartedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var ended) && ended.ToUniversalTime() < baseline)
            {
                Runtime.Store.DeletePending(GameId, matchId);
                continue;
            }
            if (tracked.Mode.StartsWith("training", StringComparison.OrdinalIgnoreCase)) { Runtime.Store.DeletePending(GameId, matchId); continue; }

            if (Runtime.SaveMatch(tracked)) saved++;
            Runtime.Store.DeletePending(GameId, matchId);
        }

        _lastError = null;
        _detail = $"Last API check {DateTime.Now:HH:mm}" + (saved > 0 ? $" · {saved} new match saved" : string.Empty);
        Runtime.ReportActivity(GameId, false, _detail);
        return saved;
    }

    private void SetError(string text)
    {
        _lastError = text;
        _detail = text;
        Runtime.ReportActivity(GameId, false, text);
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
        Runtime.ReportActivity(GameId, false, "Waiting for the PUBG API to finish the match…");
    }

    private sealed record ApiResponse(bool Ok, string Body, string Error);

    private static async Task<ApiResponse> GetAsync(string relativeUrl, string key)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.api+json");
            using var res = await Http.SendAsync(req).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (res.IsSuccessStatusCode) return new ApiResponse(true, body, string.Empty);
            return new ApiResponse(false, body, DescribeStatus(res.StatusCode));
        }
        catch (TaskCanceledException) { return new ApiResponse(false, string.Empty, "Request timed out"); }
        catch (HttpRequestException ex) { return new ApiResponse(false, string.Empty, $"Network error: {ex.Message}"); }
    }

    private static async Task<ApiResponse> GetAnonymousAsync(string relativeUrl)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.api+json");
            using var res = await Http.SendAsync(req).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (res.IsSuccessStatusCode) return new ApiResponse(true, body, string.Empty);
            return new ApiResponse(false, body, DescribeStatus(res.StatusCode));
        }
        catch (TaskCanceledException) { return new ApiResponse(false, string.Empty, "Request timed out"); }
        catch (HttpRequestException ex) { return new ApiResponse(false, string.Empty, $"Network error: {ex.Message}"); }
    }

    private static string DescribeStatus(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "API key rejected",
        HttpStatusCode.TooManyRequests => "Rate limited — will retry",
        HttpStatusCode.NotFound => "Not found",
        _ => $"HTTP {(int)code}"
    };

    public override async Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret)
    {
        PubgTrackingConfig typed;
        try { typed = JsonSerializer.Deserialize<PubgTrackingConfig>(string.IsNullOrWhiteSpace(cfg.ConfigJson) ? "{}" : cfg.ConfigJson, GameConfigService.JsonOpts) ?? new(); }
        catch { typed = new(); }

        var name = typed.PlayerName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name)) return new TestResult { Ok = false, Message = "Enter your PUBG player name first." };
        if (string.IsNullOrWhiteSpace(secret)) return new TestResult { Ok = false, Message = "Enter your PUBG API key first." };
        var shard = string.IsNullOrWhiteSpace(typed.Shard) ? "steam" : typed.Shard.ToLowerInvariant();
        if (shard is not ("steam" or "kakao" or "psn" or "xbox")) shard = "steam";

        var resp = await GetAsync($"shards/{shard}/players?filter[playerNames]={Uri.EscapeDataString(name)}", secret.Trim()).ConfigureAwait(false);
        if (!resp.Ok) return new TestResult { Ok = false, Message = $"Connection test failed: {resp.Error}" };
        var info = PubgParser.ParsePlayer(resp.Body, name);
        if (info == null) return new TestResult { Ok = false, Message = $"Player \"{name}\" was not found on shard {shard}." };
        return new TestResult
        {
            Ok = true,
            Message = $"Connected as {info.Name} on shard {shard}.",
            Detail = "New matches are recorded automatically while PUBG runs."
        };
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
