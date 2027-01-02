namespace Nexus.App.Models;

// ---------- Per-game configuration (stored as JSON in tracking_config, never contains API keys) ----------

public sealed class FortniteTrackingConfig
{
    // Tournament option: hold replay parsing until the session (with a linked tournament) ends.
    public bool TournamentParseOnly { get; set; } = true;
}

public sealed class ValorantTrackingConfig
{
    public string RiotName { get; set; } = string.Empty;
    public string RiotTag { get; set; } = string.Empty;
    public string Affinity { get; set; } = "eu";
    public string Platform { get; set; } = "pc";
    public string Puuid { get; set; } = string.Empty;
    // Matches that started before this time are not imported (history before setup).
    public string BaselineUtc { get; set; } = string.Empty;
}

public sealed class Cs2TrackingConfig
{
    public string ConfigPath { get; set; } = string.Empty;
    public string AuthToken { get; set; } = string.Empty;
}

public sealed class LolTrackingConfig
{
    public string BaselineUtc { get; set; } = string.Empty;
}

public sealed class Dota2TrackingConfig
{
    public string ConfigPath { get; set; } = string.Empty;
    public string AuthToken { get; set; } = string.Empty;
}

public sealed class RocketLeagueTrackingConfig
{
    public string ConfigPath { get; set; } = string.Empty;
    // Exact in-game player name used to find your row in the Stats API player list.
    public string PlayerName { get; set; } = string.Empty;
}

public sealed class PubgTrackingConfig
{
    public string PlayerName { get; set; } = string.Empty;
    public string Shard { get; set; } = "steam";
    public string PlayerId { get; set; } = string.Empty;
    public string BaselineUtc { get; set; } = string.Empty;
}

// ---------- Storage records ----------

public sealed class TrackingConfigRecord
{
    public string Game { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string ConfigJson { get; set; } = "{}";
    // DPAPI-protected secret (base64). Never leaves the backend.
    public string SecretProtected { get; set; } = string.Empty;
    public string UpdatedAtUtc { get; set; } = string.Empty;
}

public sealed class TrackedMatch
{
    public string Id { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string Mode { get; set; } = string.Empty;
    public string Map { get; set; } = string.Empty;
    public string Agent { get; set; } = string.Empty;
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? Damage { get; set; }
    public int? Placement { get; set; }
    public int? Score { get; set; }
    // Extra per-game stats from the source (raw numbers only): headshots, CS, GPM, saves, accuracy...
    public Dictionary<string, double> Extra { get; set; } = new();
    public bool? Win { get; set; }
    public int? DurationSeconds { get; set; }
    public string StartedAtUtc { get; set; } = string.Empty;
    public string? EndedAtUtc { get; set; }
    public string Source { get; set; } = "auto";
    public string Label { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public bool Corrected { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
}

public sealed class PendingTrackedMatch
{
    public string Game { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string NextTryUtc { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
}

// ---------- Public status / overview ----------

public sealed class TrackingGameStatus
{
    public string Game { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public bool Running { get; set; }
    public bool Recording { get; set; }
    // off | needs_setup | ready | running | needs_session | error
    public string State { get; set; } = "off";
    public string StatusText { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public string? LastError { get; set; }
    public string? LastMatchAtUtc { get; set; }
    public bool SupportsHistorySync { get; set; }
}

public sealed class TrackingOverview
{
    public List<TrackingGameStatus> Games { get; set; } = new();
    public string? ActiveGame { get; set; }
    public string? ActiveGameName { get; set; }
    public string? ActiveSinceUtc { get; set; }
    public string? ActiveSessionId { get; set; }
    public string? ActiveSessionName { get; set; }
    public int PendingCount { get; set; }
    public bool Watching { get; set; }
    public bool CloseToTray { get; set; }
    public bool StartWithWindows { get; set; }
    public bool NotifyOnMatchSaved { get; set; }
    // False (default): NEXUS records only during an open session. True: enabled games are recorded automatically.
    public bool TrackAllGamesWhenEnabled { get; set; }
    // Enabled game that is running right now while no session is open (session-required mode).
    public string? WaitingGame { get; set; }
    public string? WaitingGameName { get; set; }
    // Open session, even when no game is being recorded yet.
    public string? OpenSessionId { get; set; }
    public string? OpenSessionName { get; set; }
    public string? OpenSessionGame { get; set; }
}

public sealed class TestResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Detail { get; set; }
}

public sealed class HistorySyncResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = string.Empty;
    public int Imported { get; set; }
}

public sealed class TrackingGameConfigView
{
    public string Game { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public object? Config { get; set; }
    public bool HasSecret { get; set; }
    public TrackingGameStatus? Status { get; set; }
    public string? ConfigFilePath { get; set; }
    public bool ConfigFileExists { get; set; }
}

// ---------- Stats ----------

public sealed class TrendPoint
{
    public string Label { get; set; } = string.Empty;
    public string AtUtc { get; set; } = string.Empty;
    public double? Value { get; set; }
}

public sealed class GameStatsSummary
{
    public string Game { get; set; } = string.Empty;
    public int Matches { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Decided { get; set; }
    public double? WinRate { get; set; }
    public double? AvgKills { get; set; }
    public double? AvgDeaths { get; set; }
    public double? AvgAssists { get; set; }
    public double? AvgDamage { get; set; }
    public double? Kd { get; set; }
    public double? AvgPlacement { get; set; }
    public int? BestPlacement { get; set; }
    public double? AvgDurationSeconds { get; set; }
    public double? TotalKills { get; set; }
    public TrackedMatch? BestMatch { get; set; }
    public string? BestMatchLabel { get; set; }
    public List<TrendPoint> Trend { get; set; } = new();
    // What the source really provides for this game (UI hides unsupported metrics).
    public bool ProvidesDeaths { get; set; }
    public bool ProvidesDamage { get; set; }
    public bool ProvidesPlacement { get; set; }
    public bool ProvidesWin { get; set; }
}

public sealed class TrackingStatsBundle
{
    public GameStatsSummary All { get; set; } = new();
    public Dictionary<string, GameStatsSummary> ByGame { get; set; } = new();
    public List<TrackedMatch> Recent { get; set; } = new();
    public List<PendingTrackedMatch> Pending { get; set; } = new();
}
