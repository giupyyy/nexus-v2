using Nexus.App.Models;

namespace Nexus.App.Services.Tracking;

/// <summary>
/// Computes per-game aggregates from tracked matches, using only values the source provides.
/// Missing values stay null (shown as "N/A" in the UI) and are never guessed.
/// </summary>
public static class GameStatsCalculator
{
    public sealed record Capabilities(bool ProvidesDeaths, bool ProvidesDamage, bool ProvidesPlacement, bool ProvidesWin);

    public static Capabilities CapabilitiesFor(string game) => game switch
    {
        GameCatalog.Fortnite => new(true, true, true, true),
        GameCatalog.Valorant => new(true, true, true, true),
        GameCatalog.Cs2 => new(true, false, false, true),
        GameCatalog.Lol => new(true, false, false, true),
        GameCatalog.Dota2 => new(true, true, false, true),
        GameCatalog.Pubg => new(true, true, true, true),
        GameCatalog.RocketLeague => new(false, false, false, true),
        _ => new(false, false, false, false)
    };

    public static GameStatsSummary Compute(string game, IEnumerable<TrackedMatch> matches, int trendPoints = 12)
    {
        var list = matches
            .Where(m => string.IsNullOrEmpty(game) || string.Equals(m.Game, game, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.StartedAtUtc, StringComparer.Ordinal)
            .ToList();

        // For "all games" the capabilities are the union of the games present.
        Capabilities caps;
        if (string.IsNullOrEmpty(game))
        {
            var games = list.Select(m => m.Game).Distinct().ToList();
            if (games.Count == 0) caps = new Capabilities(false, false, false, false);
            else
            {
                var c = games.Select(CapabilitiesFor).ToList();
                caps = new Capabilities(c.Any(x => x.ProvidesDeaths), c.Any(x => x.ProvidesDamage), c.Any(x => x.ProvidesPlacement), c.Any(x => x.ProvidesWin));
            }
        }
        else caps = CapabilitiesFor(game);

        var summary = new GameStatsSummary
        {
            Game = game,
            Matches = list.Count,
            ProvidesDeaths = caps.ProvidesDeaths,
            ProvidesDamage = caps.ProvidesDamage,
            ProvidesPlacement = caps.ProvidesPlacement,
            ProvidesWin = caps.ProvidesWin
        };

        if (list.Count == 0) return summary;

        var wins = list.Count(m => m.Win == true);
        var losses = list.Count(m => m.Win == false);
        summary.Wins = wins;
        summary.Losses = losses;
        summary.Decided = wins + losses;
        summary.WinRate = summary.Decided > 0 ? Math.Round(100.0 * wins / summary.Decided, 1) : null;

        summary.AvgKills = Avg(list.Select(m => m.Kills));
        summary.AvgDeaths = Avg(list.Select(m => ResolveDeaths(m.Game, m.Deaths, m.Placement)));
        summary.AvgAssists = Avg(list.Select(m => m.Assists));
        summary.AvgDamage = Avg(list.Select(m => m.Damage));
        summary.AvgPlacement = Avg(list.Select(m => m.Placement.HasValue ? (double?)m.Placement.Value : null));
        summary.AvgDurationSeconds = Avg(list.Select(m => m.DurationSeconds.HasValue ? (double?)m.DurationSeconds.Value : null));
        summary.TotalKills = Sum(list.Select(m => m.Kills));

        // K/D uses only matches that have both kills and deaths. N/A when deaths are unknown or zero.
        var kdMatches = list
            .Select(m => new { m.Kills, Deaths = ResolveDeaths(m.Game, m.Deaths, m.Placement) })
            .Where(x => x.Kills.HasValue && x.Deaths.HasValue)
            .ToList();
        var totalDeaths = kdMatches.Sum(x => x.Deaths!.Value);
        summary.Kd = kdMatches.Count > 0 && totalDeaths > 0
            ? Math.Round(kdMatches.Sum(x => (double)x.Kills!.Value) / totalDeaths, 2)
            : null;

        var placements = list.Where(m => m.Placement.HasValue).ToList();
        if (placements.Count > 0)
        {
            summary.BestPlacement = placements.Min(m => m.Placement!.Value);
            var best = placements.OrderBy(m => m.Placement).ThenByDescending(m => m.Kills ?? -1).First();
            summary.BestMatch = best;
            summary.BestMatchLabel = Describe(best);
        }
        else
        {
            // No placement data (CS2 / LoL / Dota 2): best match = most kills, then most damage.
            var byKills = list.Where(m => m.Kills.HasValue).OrderByDescending(m => m.Kills).ThenByDescending(m => m.Damage ?? -1).ToList();
            if (byKills.Count > 0)
            {
                summary.BestMatch = byKills[0];
                summary.BestMatchLabel = Describe(byKills[0]);
            }
        }

        // Trend: last N matches (chronological). Use one metric for the whole line so values
        // are comparable: kills when available, else damage, else score.
        var trendSource = list.TakeLast(Math.Max(1, trendPoints)).ToList();
        var trendMetric = trendSource.Any(m => m.Kills.HasValue) ? "kills"
            : trendSource.Any(m => m.Damage.HasValue) ? "damage"
            : "score";
        foreach (var m in trendSource)
        {
            double? val = trendMetric == "kills" ? m.Kills : trendMetric == "damage" ? m.Damage : m.Score;
            summary.Trend.Add(new TrendPoint
            {
                AtUtc = m.StartedAtUtc,
                Label = FormatShortDate(m.StartedAtUtc),
                Value = val
            });
        }

        return summary;
    }

    public static string Describe(TrackedMatch m)
    {
        var parts = new List<string>();
        var game = GameCatalog.Get(m.Game)?.Name ?? m.Game;
        if (!string.IsNullOrWhiteSpace(game)) parts.Add(game);
        if (!string.IsNullOrWhiteSpace(m.Agent)) parts.Add(m.Agent);
        if (!string.IsNullOrWhiteSpace(m.Map)) parts.Add(m.Map);
        var head = string.Join(" · ", parts);
        var stats = new List<string>();
        if (m.Placement.HasValue) stats.Add($"#{m.Placement}");
        else if (m.Win.HasValue) stats.Add(m.Win.Value ? "Win" : "Loss");
        if (m.Kills.HasValue) stats.Add($"{m.Kills} K");
        var deaths = ResolveDeaths(m.Game, m.Deaths, m.Placement);
        if (deaths.HasValue) stats.Add($"{deaths} D");
        if (m.Assists.HasValue) stats.Add($"{m.Assists} A");
        return stats.Count > 0 ? $"{head} ({string.Join(" / ", stats)})" : head;
    }

    /// <summary>
    /// Fortnite replays, archive records and PUBG participants do not store deaths. A battle royale
    /// match the player did not win ends with the player's death, and a win has zero deaths, so placement fills it in.
    /// </summary>
    public static int? ResolveDeaths(string game, int? deaths, int? placement)
    {
        if (deaths.HasValue) return deaths;
        if ((string.Equals(game, GameCatalog.Fortnite, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(game, GameCatalog.Pubg, StringComparison.OrdinalIgnoreCase)) &&
            placement.HasValue && placement.Value > 0)
            return placement.Value == 1 ? 0 : 1;
        return null;
    }

    private static double? Avg(IEnumerable<int?> values)
    {
        var nums = values.Where(v => v.HasValue).Select(v => (double)v!.Value).ToList();
        return nums.Count > 0 ? Math.Round(nums.Average(), 1) : null;
    }

    private static double? Avg(IEnumerable<double?> values)
    {
        var nums = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return nums.Count > 0 ? Math.Round(nums.Average(), 1) : null;
    }

    private static double? Sum(IEnumerable<int?> values)
    {
        var nums = values.Where(v => v.HasValue).Select(v => (double)v!.Value).ToList();
        return nums.Count > 0 ? nums.Sum() : null;
    }

    private static string FormatShortDate(string iso)
    {
        if (DateTime.TryParse(iso, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToLocalTime().ToString("MMM d");
        return string.Empty;
    }
}
