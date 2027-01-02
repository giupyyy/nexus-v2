using Nexus.App.Models;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

public sealed class TrackingHealthTotals
{
    public int Enabled { get; set; }
    public int Configured { get; set; }
    public int Pending { get; set; }
    public int Problems { get; set; }
    public int Warnings { get; set; }
}

public sealed class TrackingGameHealth
{
    public string Game { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public bool Recording { get; set; }
    public bool Running { get; set; }
    public string State { get; set; } = "off";
    public string StatusText { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? LastError { get; set; }
    public string? LastMatchAtUtc { get; set; }
    public bool SupportsHistorySync { get; set; }
    public bool NeedsApiKey { get; set; }
    public bool HasApiKey { get; set; }
    public int PendingCount { get; set; }
    public string PendingReason { get; set; } = string.Empty;
    public List<string> Issues { get; set; } = new();
    public string Severity { get; set; } = "ok"; // ok | warning | error
    public string Recommendation { get; set; } = string.Empty;
}

public sealed class TrackingHealthReport
{
    public string Overall { get; set; } = "ok"; // ok | warning | error
    public string GeneratedAtUtc { get; set; } = string.Empty;
    public int PendingCount { get; set; }
    public TrackingHealthTotals Totals { get; set; } = new();
    public List<TrackingGameHealth> Games { get; set; } = new();
}

/// <summary>
/// One clear health view for automatic tracking: what is off, incomplete, failing, pending or working.
/// Reads the existing tracking config, overview and pending table without touching game data.
/// </summary>
public sealed class TrackingHealthService
{
    private readonly DatabaseService _db;
    private readonly AutoTrackingService _tracking;

    public TrackingHealthService(DatabaseService db, AutoTrackingService tracking)
    {
        _db = db;
        _tracking = tracking;
    }

    public TrackingHealthReport Build()
    {
        var overview = _tracking.CurrentOverview;
        if (overview.Games == null || overview.Games.Count == 0)
        {
            try
            {
                _tracking.RefreshOverview();
                overview = _tracking.CurrentOverview;
            }
            catch { }
        }

        List<PendingTrackedMatch> pendingAll;
        try { pendingAll = _tracking.Store.GetPending(); }
        catch { pendingAll = new List<PendingTrackedMatch>(); }
        var pendingByGame = pendingAll
            .GroupBy(p => p.Game, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var statuses = (overview.Games ?? new List<TrackingGameStatus>())
            .GroupBy(g => g.Game, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var def in GameCatalog.All)
            if (!statuses.ContainsKey(def.Id))
                statuses[def.Id] = new TrackingGameStatus { Game = def.Id, Name = def.Name, Source = def.Source, State = "off", StatusText = "Off" };

        var report = new TrackingHealthReport { GeneratedAtUtc = DateTime.UtcNow.ToString("O") };
        foreach (var def in GameCatalog.All)
        {
            var status = statuses[def.Id];
            TrackingConfigRecord rec;
            try { rec = _tracking.Configs.GetRecord(def.Id) ?? new TrackingConfigRecord { Game = def.Id }; }
            catch { rec = new TrackingConfigRecord { Game = def.Id }; }
            var hasSecret = false;
            try { hasSecret = !string.IsNullOrWhiteSpace(rec.SecretProtected) && SecretProtector.CanUnprotect(rec.SecretProtected); }
            catch { }
            pendingByGame.TryGetValue(def.Id, out var pending);
            pending ??= new List<PendingTrackedMatch>();

            var health = new TrackingGameHealth
            {
                Game = def.Id,
                Name = string.IsNullOrWhiteSpace(status.Name) ? def.Name : status.Name,
                Source = string.IsNullOrWhiteSpace(status.Source) ? def.Source : status.Source,
                Enabled = status.Enabled || rec.Enabled,
                Configured = status.Configured,
                Recording = status.Recording,
                Running = status.Running,
                State = string.IsNullOrWhiteSpace(status.State) ? (status.Enabled ? "ready" : "off") : status.State,
                StatusText = status.StatusText ?? string.Empty,
                Detail = status.Detail ?? string.Empty,
                LastError = status.LastError,
                LastMatchAtUtc = status.LastMatchAtUtc,
                SupportsHistorySync = status.SupportsHistorySync,
                NeedsApiKey = def.NeedsApiKey,
                HasApiKey = hasSecret,
                PendingCount = pending.Count,
                PendingReason = pending.OrderByDescending(p => p.CreatedAtUtc).Select(p => p.Reason).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)) ?? string.Empty
            };

            var errors = new List<string>();
            var warnings = new List<string>();

            if (health.Enabled && !health.Configured)
                errors.Add("Setup is not complete. Open Setup and fill in the required fields.");
            if (health.Enabled && health.NeedsApiKey && !health.HasApiKey && health.Configured)
                errors.Add("API key is missing.");
            if (string.Equals(health.State, "error", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(health.LastError))
                errors.Add(!string.IsNullOrWhiteSpace(health.LastError) ? health.LastError!.Trim() : (!string.IsNullOrWhiteSpace(health.Detail) ? health.Detail : "The game source reported an error."));
            if (health.PendingCount > 0)
            {
                var reason = string.IsNullOrWhiteSpace(health.PendingReason) ? string.Empty : $" Latest reason: {health.PendingReason}";
                warnings.Add($"{health.PendingCount} match{(health.PendingCount == 1 ? string.Empty : "es")} waiting for the game API.{reason}");
            }
            if (health.Enabled && health.Configured && !health.Recording && string.IsNullOrWhiteSpace(health.LastMatchAtUtc) && errors.Count == 0)
                warnings.Add("No matches recorded yet. Start a session and play one match to test tracking.");

            health.Issues = errors.Concat(warnings).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            health.Severity = errors.Count > 0 ? "error" : warnings.Count > 0 ? "warning" : "ok";

            if (!health.Enabled)
                health.Recommendation = "Off. Turn it on when you want matches for this game.";
            else if (!health.Configured)
                health.Recommendation = "Open Setup and finish the required fields.";
            else if (errors.Count > 0)
                health.Recommendation = "Open Setup and run Test connection.";
            else if (health.PendingCount > 0)
                health.Recommendation = health.SupportsHistorySync ? "Use Sync history to retry delayed matches." : "NEXUS retries delayed matches automatically.";
            else if (string.IsNullOrWhiteSpace(health.LastMatchAtUtc))
                health.Recommendation = "Start a session and play one match.";
            else
                health.Recommendation = "Tracking looks healthy.";

            if (health.Enabled) report.Totals.Enabled++;
            if (health.Enabled && health.Configured) report.Totals.Configured++;
            if (health.Severity == "error" && health.Enabled) report.Totals.Problems++;
            if (health.Severity == "warning" && health.Enabled) report.Totals.Warnings++;
            report.Games.Add(health);
        }

        report.PendingCount = pendingAll.Count;
        report.Totals.Pending = pendingAll.Count;
        report.Overall = report.Games.Any(g => g.Enabled && g.Severity == "error")
            ? "error"
            : report.Games.Any(g => g.Enabled && g.Severity == "warning")
                ? "warning"
                : "ok";
        return report;
    }
}
