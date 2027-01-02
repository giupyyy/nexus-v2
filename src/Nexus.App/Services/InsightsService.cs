using System.Globalization;
using System.Text;
using Nexus.App.Models;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

public sealed class InsightsMetrics
{
    public int Games { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Decided { get; set; }
    public double? WinRate { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public double? Kd { get; set; }
    public int PlaySeconds { get; set; }
}

public sealed class InsightsDelta
{
    public double? Games { get; set; }
    public double? Wins { get; set; }
    public double? Losses { get; set; }
    public double? WinRate { get; set; }
    public double? Kills { get; set; }
    public double? Deaths { get; set; }
    public double? Assists { get; set; }
    public double? Kd { get; set; }
    public double? PlaySeconds { get; set; }
}

public sealed class InsightsBestSession
{
    public string SessionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public int Games { get; set; }
    public int Wins { get; set; }
    public double? Kd { get; set; }
    public int Eliminations { get; set; }
}

public sealed class InsightsImprovedGame
{
    public string Game { get; set; } = string.Empty;
    public double CurrentWinRate { get; set; }
    public double PreviousWinRate { get; set; }
    public double Delta { get; set; }
    public int CurrentGames { get; set; }
    public int PreviousGames { get; set; }
}

public sealed class InsightsTopClip
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string? MatchLabel { get; set; }
    public bool IsFavorite { get; set; }
    public bool HasMatchLink { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
}

public sealed class InsightsReport
{
    public bool Ok { get; set; } = true;
    public string Period { get; set; } = "week";
    public string Label { get; set; } = "This week";
    public string PeriodStartUtc { get; set; } = string.Empty;
    public string PeriodEndUtc { get; set; } = string.Empty;
    public string PreviousStartUtc { get; set; } = string.Empty;
    public string PreviousEndUtc { get; set; } = string.Empty;
    public string GeneratedAtUtc { get; set; } = string.Empty;
    public InsightsMetrics Current { get; set; } = new();
    public InsightsMetrics Previous { get; set; } = new();
    public InsightsDelta Delta { get; set; } = new();
    public InsightsBestSession? BestSession { get; set; }
    public InsightsImprovedGame? MostImprovedGame { get; set; }
    public List<InsightsTopClip> TopClips { get; set; } = new();
    public bool HasData { get; set; }
}

/// <summary>Builds a local week/month comparison report from games already stored in NEXUS.</summary>
public sealed class InsightsService
{
    private const int MonthDays = 30;
    private const int WeekDays = 7;

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;

    public InsightsService(DatabaseService db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    private sealed class GameEntry
    {
        public string Game { get; set; } = "general";
        public string? SessionId { get; set; }
        public bool? Win { get; set; }
        public int Kills { get; set; }
        public int? Deaths { get; set; }
        public int Assists { get; set; }
        public int? DurationSeconds { get; set; }
        public int Eliminations { get; set; }
    }

    public InsightsReport Build(string? period, DateTime? nowUtc = null)
    {
        var key = string.Equals(period, "month", StringComparison.OrdinalIgnoreCase) ? "month" : "week";
        var days = key == "month" ? MonthDays : WeekDays;
        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        var start = now.AddDays(-days);
        var prevEnd = start;
        var prevStart = prevEnd.AddDays(-days);

        var sessions = _db.GetSessions();
        var sessionById = sessions
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var games = CollectGames(sessionById);

        var currentEntries = new List<GameEntry>();
        var previousEntries = new List<GameEntry>();
        foreach (var g in games)
        {
            if (g.WhenUtc >= start && g.WhenUtc <= now) currentEntries.Add(g.Entry);
            else if (g.WhenUtc >= prevStart && g.WhenUtc < prevEnd) previousEntries.Add(g.Entry);
        }

        var current = Sum(currentEntries);
        var previous = Sum(previousEntries);

        var report = new InsightsReport
        {
            Period = key,
            Label = key == "month" ? "This month" : "This week",
            PeriodStartUtc = start.ToString("O"),
            PeriodEndUtc = now.ToString("O"),
            PreviousStartUtc = prevStart.ToString("O"),
            PreviousEndUtc = prevEnd.ToString("O"),
            GeneratedAtUtc = now.ToString("O"),
            Current = current,
            Previous = previous,
            Delta = BuildDelta(current, previous),
            BestSession = BuildBestSession(currentEntries, sessionById),
            MostImprovedGame = BuildMostImproved(currentEntries, previousEntries),
            TopClips = BuildTopClips(start, now),
            HasData = current.Games > 0
        };
        return report;
    }

    private sealed class TimedEntry
    {
        public DateTime WhenUtc { get; set; }
        public GameEntry Entry { get; set; } = new();
    }

    private List<TimedEntry> CollectGames(Dictionary<string, SessionRecord> sessionById)
    {
        var result = new List<TimedEntry>();
        var archivedMatches = _db.GetMatches();
        var archivedHashes = new HashSet<string>(
            archivedMatches.Where(m => !string.IsNullOrWhiteSpace(m.FileHash)).Select(m => m.FileHash.Trim()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var m in archivedMatches)
        {
            var game = m.SessionId != null && sessionById.TryGetValue(m.SessionId, out var s) && !string.IsNullOrWhiteSpace(s.Game)
                ? s.Game
                : "general";
            bool? win = m.Placement.HasValue ? m.Placement.Value == 1 : (bool?)null;
            int? deaths = m.Deaths ?? (m.Placement.HasValue ? (m.Placement.Value == 1 ? 0 : 1) : (int?)null);
            var entry = new GameEntry
            {
                Game = game,
                SessionId = m.SessionId,
                Win = win,
                Kills = m.Eliminations ?? 0,
                Deaths = deaths,
                Assists = m.Assists ?? 0,
                DurationSeconds = m.DurationSeconds,
                Eliminations = m.Eliminations ?? 0
            };
            var when = ParseUtc(m.RecordedAtUtc);
            if (when != DateTime.MinValue) result.Add(new TimedEntry { WhenUtc = when, Entry = entry });
        }

        var tracked = new TrackingRepository(_db).GetTrackedMatches(null, 5000);
        foreach (var m in tracked)
        {
            // A Fortnite replay stored in the archive also has a tracked row with the same hash. Count it once.
            if (!string.IsNullOrWhiteSpace(m.ExternalId) && archivedHashes.Contains(m.ExternalId.Trim())) continue;
            var when = ParseUtc(m.StartedAtUtc);
            if (when == DateTime.MinValue) continue;
            bool? win = m.Win.HasValue ? m.Win.Value
                : m.Placement.HasValue ? m.Placement.Value == 1
                : (bool?)null;
            int? deaths = m.Deaths ?? (m.Placement.HasValue ? (m.Placement.Value == 1 ? 0 : 1) : (int?)null);
            var entry = new GameEntry
            {
                Game = string.IsNullOrWhiteSpace(m.Game) ? "general" : m.Game,
                SessionId = m.SessionId,
                Win = win,
                Kills = m.Kills ?? 0,
                Deaths = deaths,
                Assists = m.Assists ?? 0,
                DurationSeconds = m.DurationSeconds,
                Eliminations = m.Kills ?? 0
            };
            result.Add(new TimedEntry { WhenUtc = when, Entry = entry });
        }
        return result;
    }

    private static InsightsMetrics Sum(List<GameEntry> entries)
    {
        var metrics = new InsightsMetrics { Games = entries.Count };
        foreach (var e in entries)
        {
            if (e.Win == true) metrics.Wins++;
            else if (e.Win == false) metrics.Losses++;
            metrics.Kills += e.Kills;
            metrics.Deaths += e.Deaths ?? 0;
            metrics.Assists += e.Assists;
            metrics.PlaySeconds += e.DurationSeconds ?? 0;
        }
        metrics.Decided = metrics.Wins + metrics.Losses;
        metrics.WinRate = metrics.Decided > 0 ? Math.Round(metrics.Wins * 100.0 / metrics.Decided, 1) : null;
        metrics.Kd = metrics.Deaths > 0 ? Math.Round(metrics.Kills / (double)metrics.Deaths, 2) : null;
        return metrics;
    }

    private static InsightsDelta BuildDelta(InsightsMetrics cur, InsightsMetrics prev) => new()
    {
        Games = cur.Games - prev.Games,
        Wins = cur.Wins - prev.Wins,
        Losses = cur.Losses - prev.Losses,
        WinRate = cur.WinRate.HasValue && prev.WinRate.HasValue ? Math.Round(cur.WinRate.Value - prev.WinRate.Value, 1) : null,
        Kills = cur.Kills - prev.Kills,
        Deaths = cur.Deaths - prev.Deaths,
        Assists = cur.Assists - prev.Assists,
        Kd = cur.Kd.HasValue && prev.Kd.HasValue ? Math.Round(cur.Kd.Value - prev.Kd.Value, 2) : null,
        PlaySeconds = cur.PlaySeconds - prev.PlaySeconds
    };

    private static InsightsBestSession? BuildBestSession(List<GameEntry> current, Dictionary<string, SessionRecord> sessions)
    {
        var grouped = current
            .Where(e => !string.IsNullOrWhiteSpace(e.SessionId))
            .GroupBy(e => e.SessionId!, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var entries = g.ToList();
                var wins = entries.Count(e => e.Win == true);
                var kills = entries.Sum(e => e.Kills);
                var deaths = entries.Sum(e => e.Deaths ?? 0);
                double? kd = deaths > 0 ? Math.Round(kills / (double)deaths, 2) : null;
                sessions.TryGetValue(g.Key, out var session);
                return new InsightsBestSession
                {
                    SessionId = g.Key,
                    Name = session?.Name ?? g.Key,
                    Game = session?.Game ?? entries.FirstOrDefault()?.Game ?? "general",
                    Games = entries.Count,
                    Wins = wins,
                    Kd = kd,
                    Eliminations = entries.Sum(e => e.Eliminations)
                };
            })
            .OrderByDescending(s => s.Wins)
            .ThenByDescending(s => s.Kd ?? -1)
            .ThenByDescending(s => s.Games)
            .ThenByDescending(s => s.Eliminations)
            .FirstOrDefault();
        return grouped;
    }

    private static InsightsImprovedGame? BuildMostImproved(List<GameEntry> current, List<GameEntry> previous)
    {
        var curByGame = current
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Game) ? "general" : e.Game, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var prevByGame = previous
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Game) ? "general" : e.Game, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        InsightsImprovedGame? best = null;
        foreach (var kv in curByGame)
        {
            if (!prevByGame.TryGetValue(kv.Key, out var prevEntries)) continue;
            var cur = Sum(kv.Value);
            var prev = Sum(prevEntries);
            if (cur.Decided <= 0 || prev.Decided <= 0 || !cur.WinRate.HasValue || !prev.WinRate.HasValue) continue;
            var delta = Math.Round(cur.WinRate.Value - prev.WinRate.Value, 1);
            var candidate = new InsightsImprovedGame
            {
                Game = kv.Key,
                CurrentWinRate = cur.WinRate.Value,
                PreviousWinRate = prev.WinRate.Value,
                Delta = delta,
                CurrentGames = cur.Games,
                PreviousGames = prev.Games
            };
            if (best == null || candidate.Delta > best.Delta ||
                (candidate.Delta == best.Delta && candidate.CurrentWinRate > best.CurrentWinRate))
            {
                best = candidate;
            }
        }
        return best;
    }

    private List<InsightsTopClip> BuildTopClips(DateTime start, DateTime now)
    {
        var clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips());
        return clips
            .Where(c =>
            {
                var when = ParseUtc(c.CreatedAtUtc);
                return when != DateTime.MinValue && when >= start && when <= now;
            })
            .OrderByDescending(c => c.IsFavorite)
            .ThenByDescending(c => !string.IsNullOrWhiteSpace(c.MatchId) || !string.IsNullOrWhiteSpace(c.TrackedMatchId) || !string.IsNullOrWhiteSpace(c.SessionId))
            .ThenByDescending(c => ParseUtc(c.CreatedAtUtc))
            .Take(5)
            .Select(c => new InsightsTopClip
            {
                Id = c.Id,
                FileName = c.FileName,
                MatchLabel = !string.IsNullOrWhiteSpace(c.MatchLabel) ? c.MatchLabel
                    : !string.IsNullOrWhiteSpace(c.TrackedMatchLabel) ? c.TrackedMatchLabel : c.SessionName,
                IsFavorite = c.IsFavorite,
                HasMatchLink = !string.IsNullOrWhiteSpace(c.MatchId) || !string.IsNullOrWhiteSpace(c.TrackedMatchId) || !string.IsNullOrWhiteSpace(c.SessionId),
                CreatedAtUtc = c.CreatedAtUtc
            })
            .ToList();
    }

    public static string BuildCsv(InsightsReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Section,Metric,Current,Previous,Delta");
        void Row(string section, string metric, object? cur, object? prev, object? delta)
            => sb.AppendLine(string.Join(",", Csv(section), Csv(metric), Csv(Convert.ToString(cur, CultureInfo.InvariantCulture)),
                Csv(Convert.ToString(prev, CultureInfo.InvariantCulture)), Csv(Convert.ToString(delta, CultureInfo.InvariantCulture))));

        Row("Period", "Label", report.Label, "", "");
        Row("Period", "StartUTC", report.PeriodStartUtc, report.PreviousStartUtc, "");
        Row("Period", "EndUTC", report.PeriodEndUtc, report.PreviousEndUtc, "");
        Row("Overall", "Games", report.Current.Games, report.Previous.Games, report.Delta.Games);
        Row("Overall", "Wins", report.Current.Wins, report.Previous.Wins, report.Delta.Wins);
        Row("Overall", "Losses", report.Current.Losses, report.Previous.Losses, report.Delta.Losses);
        Row("Overall", "WinRatePercent", report.Current.WinRate, report.Previous.WinRate, report.Delta.WinRate);
        Row("Overall", "Kills", report.Current.Kills, report.Previous.Kills, report.Delta.Kills);
        Row("Overall", "Deaths", report.Current.Deaths, report.Previous.Deaths, report.Delta.Deaths);
        Row("Overall", "Assists", report.Current.Assists, report.Previous.Assists, report.Delta.Assists);
        Row("Overall", "KD", report.Current.Kd, report.Previous.Kd, report.Delta.Kd);
        Row("Overall", "PlaySeconds", report.Current.PlaySeconds, report.Previous.PlaySeconds, report.Delta.PlaySeconds);
        if (report.BestSession != null)
        {
            Row("BestSession", "Name", report.BestSession.Name, "", "");
            Row("BestSession", "Games", report.BestSession.Games, "", "");
            Row("BestSession", "Wins", report.BestSession.Wins, "", "");
            Row("BestSession", "Eliminations", report.BestSession.Eliminations, "", "");
        }
        if (report.MostImprovedGame != null)
        {
            Row("MostImprovedGame", "Game", report.MostImprovedGame.Game, "", "");
            Row("MostImprovedGame", "WinRateCurrent", report.MostImprovedGame.CurrentWinRate, report.MostImprovedGame.PreviousWinRate, report.MostImprovedGame.Delta);
        }
        foreach (var clip in report.TopClips)
        {
            Row("TopClip", clip.FileName, clip.MatchLabel ?? "", clip.IsFavorite ? "Favorite" : "", "");
        }
        return sb.ToString();
    }

    private static DateTime ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DateTime.MinValue;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : DateTime.MinValue;
    }

    private static string Csv(string? value)
    {
        var v = value ?? string.Empty;
        if (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }
}
