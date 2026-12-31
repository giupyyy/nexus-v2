using System.Globalization;
using Nexus.App.Models;

namespace Nexus.App.Services.Tracking;

/// <summary>Bedrock for every game adapter (one adapter per game).</summary>
public abstract class GameAdapterBase : IDisposable
{
    public abstract string GameId { get; }
    protected TrackingRuntime Runtime { get; private set; } = null!;

    public void Attach(TrackingRuntime runtime)
    {
        Runtime = runtime;
        Initialize();
    }

    protected virtual void Initialize() { }
    public virtual void OnConfigChanged() { }
    public virtual void OnGameStarted() { }
    public virtual void OnGameStopped() { }
    public abstract Task<TestResult> TestAsync(TrackingConfigRecord cfg, string secret);
    public virtual bool IsListening => false;
    public virtual string? Detail => null;
    public virtual string? LastError => null;
    /// <summary>True when the game's API exposes a match-history endpoint NEXUS may read.</summary>
    public virtual bool SupportsHistorySync => false;
    public virtual Task<HistorySyncResult> SyncHistoryAsync() =>
        Task.FromResult(new HistorySyncResult { Ok = false, Message = "This game source has no history API." });
    public virtual void Dispose() { }
}

/// <summary>Shared services handed to adapters by AutoTrackingService.</summary>
public sealed class TrackingRuntime
{
    public TrackingRepository Store { get; }
    public GameConfigService Configs { get; }
    public DatabaseService Db { get; }
    private readonly Func<string, string?> _currentSessionId;
    private readonly Action<string, bool, string?> _setGameActivity;

    public event Action<TrackedMatch>? MatchSaved;

    public TrackingRuntime(
        TrackingRepository store,
        GameConfigService configs,
        DatabaseService db,
        Func<string, string?> currentSessionId,
        Action<string, bool, string?> setGameActivity)
    {
        Store = store;
        Configs = configs;
        Db = db;
        _currentSessionId = currentSessionId;
        _setGameActivity = setGameActivity;
    }

    public string? CurrentSessionId(string game) => _currentSessionId(game);

    /// <summary>Reports transient adapter state (e.g. "match in progress") for the status card.</summary>
    public void ReportActivity(string game, bool recording, string? detail = null) => _setGameActivity(game, recording, detail);

    /// <summary>Saves a tracked match (deduplicated by game + external id). Returns true when it was new.</summary>
    public bool SaveMatch(TrackedMatch match)
    {
        if (string.IsNullOrWhiteSpace(match.ExternalId)) return false;
        match.Id = string.IsNullOrWhiteSpace(match.Id) ? Guid.NewGuid().ToString("N") : match.Id;
        match.CreatedAtUtc = DateTime.UtcNow.ToString("O");
        if (string.IsNullOrWhiteSpace(match.SessionId)) match.SessionId = _currentSessionId(match.Game);
        if (string.IsNullOrWhiteSpace(match.SessionId)) match.SessionId = FindSessionForMatch(match);
        if (!Store.InsertTrackedMatch(match)) return false;

        // Fortnite also feeds the existing replay archive (matches table) so existing views and profile stats get the values.
        if (match.Game == GameCatalog.Fortnite)
        {
            try
            {
                var archived = Db.GetMatches().FirstOrDefault(m => m.FileHash == match.ExternalId);
                if (archived != null)
                {
                    if (match.Placement.HasValue) archived.Placement = match.Placement;
                    if (match.Kills.HasValue) archived.Eliminations = match.Kills;
                    if (match.Assists.HasValue) archived.Assists = match.Assists;
                    if (match.Deaths.HasValue) archived.Deaths = match.Deaths;
                    else if (!archived.Deaths.HasValue) archived.Deaths = GameStatsCalculator.ResolveDeaths(GameCatalog.Fortnite, null, archived.Placement);
                    if (match.Damage.HasValue) archived.DamageDealt = match.Damage;
                    if (match.DurationSeconds.HasValue && !archived.DurationSeconds.HasValue) archived.DurationSeconds = match.DurationSeconds;
                    if (!string.IsNullOrWhiteSpace(match.Notes)) archived.Notes = string.IsNullOrWhiteSpace(archived.Notes) ? match.Notes : archived.Notes;
                    Db.UpdateMatchStats(archived);
                }
            }
            catch { }
        }

        MatchSaved?.Invoke(match);
        return true;
    }

    // Matches saved after the game closed (post-game API polling, deferred replay parsing) still belong
    // to the auto session that was open when the match started.
    private string? FindSessionForMatch(TrackedMatch match)
    {
        if (!DateTime.TryParse(match.StartedAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var started))
            return null;
        try
        {
            foreach (var s in Db.GetSessions())
            {
                if (!string.Equals(s.Source, "auto", StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(s.Game) && !string.Equals(s.Game, match.Game, StringComparison.OrdinalIgnoreCase)) continue;
                if (!DateTime.TryParse(s.StartedAtUtc, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start)) continue;
                if (started < start.AddMinutes(-2)) continue;
                if (!string.IsNullOrWhiteSpace(s.EndedAtUtc))
                {
                    if (DateTime.TryParse(s.EndedAtUtc, CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var end) &&
                        started > end.AddMinutes(2)) continue;
                }
                else if (started > DateTime.UtcNow.AddMinutes(5)) continue;
                return s.Id;
            }
        }
        catch { }
        return null;
    }
}
