using System.Globalization;
using Nexus.App.Models;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

/// <summary>
/// Builds the player's career view from all recorded matches: tracked matches from every game
/// plus archived replay rows that have no tracked copy. Pure data, no invented values.
/// </summary>
public sealed class CareerService
{
    public const int ActivityDayCount = 112; // 16 weeks
    private readonly DatabaseService _db;
    private readonly TrackingRepository _store;

    public CareerService(DatabaseService db, TrackingRepository store)
    {
        _db = db;
        _store = store;
    }

    private sealed class CareerEvent
    {
        public string Game { get; init; } = string.Empty;
        public DateTime AtUtc { get; init; }
        public int? Kills { get; init; }
        public int? Deaths { get; init; }
        public int? Assists { get; init; }
        public int? Placement { get; init; }
        public int? DurationSeconds { get; init; }
        public bool? Win { get; init; }
        public string Detail { get; init; } = string.Empty;
    }

    public CareerStats GetCareer(AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        var tracked = _store.GetTrackedMatches(null, 5000);
        var archived = _db.GetMatches();
        var sessions = _db.GetSessions().ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        var archivedHashes = new HashSet<string>(
            archived.Where(m => !string.IsNullOrWhiteSpace(m.FileHash)).Select(m => m.FileHash),
            StringComparer.OrdinalIgnoreCase);

        var events = new List<CareerEvent>();

        // Tracked matches that do not have an archived copy (archive rows carry the same stats for replays).
        foreach (var tm in tracked)
        {
            if (!string.IsNullOrWhiteSpace(tm.ExternalId) && archivedHashes.Contains(tm.ExternalId)) continue;
            events.Add(new CareerEvent
            {
                Game = NormalizeGame(tm.Game),
                AtUtc = ParseUtc(tm.StartedAtUtc),
                Kills = tm.Kills,
                Deaths = tm.Deaths,
                Assists = tm.Assists,
                Placement = tm.Placement,
                DurationSeconds = tm.DurationSeconds,
                Win = tm.Win,
                Detail = JoinDetail(tm.Map, tm.Agent, tm.Mode)
            });
        }

        // Archived replay rows (for example imported replays, or Fortnite replays without a tracked row).
        foreach (var am in archived)
        {
            string game = "general";
            if (!string.IsNullOrEmpty(am.SessionId) && sessions.TryGetValue(am.SessionId, out var session))
                game = NormalizeGame(session.Game);
            bool? win = am.Placement.HasValue ? am.Placement.Value == 1 : null;
            events.Add(new CareerEvent
            {
                Game = game,
                AtUtc = ParseUtc(am.RecordedAtUtc),
                Kills = am.Eliminations,
                Deaths = am.Deaths,
                Assists = am.Assists,
                Placement = am.Placement,
                DurationSeconds = am.DurationSeconds,
                Win = win,
                Detail = JoinDetail(am.DropSpot, am.Mode)
            });
        }

        var ordered = events.OrderBy(e => e.AtUtc).ToList();
        var decided = ordered.Where(e => e.Win.HasValue).ToList();
        int wins = decided.Count(e => e.Win == true);
        int losses = decided.Count(e => e.Win == false);

        int bestWinStreak = 0;
        int winRun = 0;
        foreach (var e in decided)
        {
            if (e.Win == true)
            {
                winRun++;
                if (winRun > bestWinStreak) bestWinStreak = winRun;
            }
            else
            {
                winRun = 0;
            }
        }

        int currentStreak = 0;
        if (decided.Count > 0)
        {
            bool lastWin = decided[^1].Win == true;
            for (int i = decided.Count - 1; i >= 0 && decided[i].Win == lastWin; i--) currentStreak++;
            if (!lastWin) currentStreak = -currentStreak;
        }

        var today = DateTime.UtcNow.Date;
        var dayCounts = new Dictionary<DateTime, (int matches, int wins)>();
        foreach (var e in ordered)
        {
            if (e.AtUtc == DateTime.MinValue) continue;
            var day = e.AtUtc.Date;
            dayCounts.TryGetValue(day, out var cur);
            dayCounts[day] = (cur.matches + 1, cur.wins + (e.Win == true ? 1 : 0));
        }

        var activity = new List<CareerDay>(ActivityDayCount);
        for (int i = ActivityDayCount - 1; i >= 0; i--)
        {
            var day = today.AddDays(-i);
            dayCounts.TryGetValue(day, out var c);
            activity.Add(new CareerDay
            {
                Date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Matches = c.matches,
                Wins = c.wins
            });
        }

        int currentDayStreak = 0;
        var cursor = dayCounts.ContainsKey(today) ? today : today.AddDays(-1);
        while (dayCounts.ContainsKey(cursor))
        {
            currentDayStreak++;
            cursor = cursor.AddDays(-1);
        }
        var bestDay = dayCounts.OrderByDescending(kv => kv.Value.matches).ThenByDescending(kv => kv.Key).FirstOrDefault();

        // Current week starts on Monday 00:00 UTC.
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var weekEvents = ordered.Where(e => e.AtUtc != DateTime.MinValue && e.AtUtc >= weekStart && e.AtUtc < weekStart.AddDays(7)).ToList();
        int weekMatches = weekEvents.Count;
        int weekWins = weekEvents.Count(e => e.Win == true);

        var games = events
            .GroupBy(e => e.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var dec = g.Where(e => e.Win.HasValue).ToList();
                int w = dec.Count(e => e.Win == true);
                return new CareerGameStat
                {
                    Game = g.Key,
                    Matches = g.Count(),
                    Wins = w,
                    WinRate = dec.Count > 0 ? Math.Round(100.0 * w / dec.Count, 1) : null
                };
            })
            .OrderByDescending(g => g.Matches)
            .ThenByDescending(g => g.WinRate ?? -1)
            .ThenBy(g => g.Game, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var mostElims = events
            .Where(e => e.Kills.HasValue && e.Kills.Value > 0)
            .OrderByDescending(e => e.Kills!.Value)
            .ThenByDescending(e => e.AtUtc)
            .FirstOrDefault();

        var bestKd = events
            .Where(e => e.Kills.HasValue && e.Deaths.HasValue && (e.Kills.Value > 0 || e.Deaths.Value > 0))
            .Select(e => new { ev = e, kd = e.Kills!.Value / (double)Math.Max(1, e.Deaths!.Value) })
            .OrderByDescending(x => x.kd)
            .ThenByDescending(x => x.ev.Kills)
            .FirstOrDefault();

        var stats = new CareerStats
        {
            TotalMatches = events.Count,
            Wins = wins,
            Losses = losses,
            Decided = decided.Count,
            WinRate = decided.Count > 0 ? Math.Round(100.0 * wins / decided.Count, 1) : null,
            TotalElims = events.Sum(e => e.Kills ?? 0),
            TotalDurationSeconds = events.Sum(e => (long)(e.DurationSeconds ?? 0)),
            CurrentStreak = currentStreak,
            BestWinStreak = bestWinStreak,
            ActiveDays = dayCounts.Count,
            CurrentDayStreak = currentDayStreak,
            BestDayMatches = bestDay.Value.matches,
            BestDayDate = bestDay.Value.matches > 0 ? bestDay.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty,
            TopGame = games.FirstOrDefault()?.Game,
            WeeklyMatchGoal = Math.Max(0, settings.WeeklyMatchGoal),
            WeeklyWinGoal = Math.Max(0, settings.WeeklyWinGoal),
            WeekMatches = weekMatches,
            WeekWins = weekWins,
            Games = games,
            Activity = activity,
            MostElims = mostElims == null ? null : new CareerRecord
            {
                Label = "Most eliminations",
                Value = mostElims.Kills!.Value.ToString(CultureInfo.InvariantCulture),
                Game = mostElims.Game,
                Detail = mostElims.Detail,
                AtUtc = Iso(mostElims.AtUtc)
            },
            BestKd = bestKd == null ? null : new CareerRecord
            {
                Label = "Best K/D",
                Value = bestKd.kd.ToString("0.00", CultureInfo.InvariantCulture),
                Game = bestKd.ev.Game,
                Detail = bestKd.ev.Detail,
                AtUtc = Iso(bestKd.ev.AtUtc)
            }
        };

        stats.Achievements = BuildAchievements(stats);
        return stats;
    }

    private static List<CareerAchievement> BuildAchievements(CareerStats s)
    {
        var list = new List<CareerAchievement>();
        void Add(string id, string title, string desc, string icon, int progress, int target)
        {
            list.Add(new CareerAchievement
            {
                Id = id,
                Title = title,
                Description = desc,
                Icon = icon,
                Target = target,
                Progress = Math.Min(Math.Max(progress, 0), target),
                Unlocked = progress >= target
            });
        }

        Add("first_match", "First Match", "Finish 1 tracked match", "play", s.TotalMatches, 1);
        Add("ten_matches", "Warming Up", "Finish 10 matches", "target", s.TotalMatches, 10);
        Add("fifty_matches", "Regular", "Finish 50 matches", "matches", s.TotalMatches, 50);
        Add("hundred_matches", "Centurion", "Finish 100 matches", "trophy", s.TotalMatches, 100);
        Add("streak_3", "Hot Streak", "Win 3 matches in a row", "flame", s.BestWinStreak, 3);
        Add("streak_5", "Unstoppable", "Win 5 matches in a row", "zap", s.BestWinStreak, 5);
        Add("streak_10", "Legend", "Win 10 matches in a row", "star", s.BestWinStreak, 10);
        Add("elims_100", "Eliminator", "Reach 100 eliminations", "radar", s.TotalElims, 100);
        Add("elims_1000", "Machine", "Reach 1,000 eliminations", "sparkles", s.TotalElims, 1000);
        Add("three_games", "Multi-Gamer", "Play 3 different games", "layout", s.Games.Count, 3);
        Add("playtime_24h", "Marathon", "Play for 24 hours", "monitor", (int)Math.Min(int.MaxValue, s.TotalDurationSeconds / 3600), 24);
        Add("days_7", "Week Warrior", "Play on 7 different days", "trendUp", s.ActiveDays, 7);

        return list
            .OrderByDescending(a => a.Unlocked)
            .ThenByDescending(a => a.Target > 0 ? (double)a.Progress / a.Target : 0)
            .ThenBy(a => a.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static string NormalizeGame(string? game)
    {
        var g = (game ?? string.Empty).Trim().ToLowerInvariant();
        return g.Length > 0 ? g : "general";
    }

    private static string JoinDetail(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    private static DateTime ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DateTime.MinValue;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? dt
            : DateTime.MinValue;
    }

    private static string Iso(DateTime dt) =>
        dt == DateTime.MinValue ? string.Empty : dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
