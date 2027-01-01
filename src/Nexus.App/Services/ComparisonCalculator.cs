using System.Globalization;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

public sealed class ComparisonInputMatch
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public double? Kills { get; set; }
    public double? Deaths { get; set; }
    public double? Damage { get; set; }
    public double? Placement { get; set; }
    public bool? Win { get; set; }
    public string Map { get; set; } = string.Empty;
    public string Agent { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public double? Assists { get; set; }
    public double? Score { get; set; }
    public double? DurationSeconds { get; set; }
    // Raw per-game stats stored with the match (headshots, CS, GPM, saves, accuracy...).
    public Dictionary<string, double> Extra { get; set; } = new();
}

public sealed class ComparisonMatchLine
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Map { get; set; } = string.Empty;
    public string Agent { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    public double? Kills { get; set; }
    public double? Deaths { get; set; }
    public double? Assists { get; set; }
    public double? Damage { get; set; }
    public double? Score { get; set; }
    public double? Placement { get; set; }
    public bool? Win { get; set; }
    public double? DurationSeconds { get; set; }
}

public sealed class ComparisonSide
{
    public string Type { get; set; } = "period"; // session | match | period
    public string? SessionId { get; set; }
    public string? MatchId { get; set; }
    public string Preset { get; set; } = "30d"; // last10 | prev10 | 7d | 30d | 90d | all | prev
    public string? Label { get; set; }
}

public sealed class ComparisonMetrics
{
    public int Matches { get; set; }
    public double? Kd { get; set; }
    public double? Kda { get; set; }
    public double? Kills { get; set; }
    public double? Deaths { get; set; }
    public double? Assists { get; set; }
    public double? Damage { get; set; }
    public double? Score { get; set; }
    public double? Placement { get; set; }
    public double? DurationSeconds { get; set; }
    public double? WinRate { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Decided { get; set; }
    public double? TotalKills { get; set; }
    public double? TotalDeaths { get; set; }
    public double? TotalAssists { get; set; }
    public double? TotalDamage { get; set; }
    public double? TotalScore { get; set; }
    public string BestMatchLabel { get; set; } = string.Empty;
}

public sealed class ComparisonMetricDelta
{
    public string Key { get; set; } = string.Empty;
    public double? A { get; set; }
    public double? B { get; set; }
    public double? Delta { get; set; }
    public int Direction { get; set; } = 1; // 1 = higher is better, -1 = lower is better
    public string Better { get; set; } = "na"; // a | b | even | na
}

public sealed class ComparisonExtraMetric
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Hint { get; set; } = string.Empty;
    public string Unit { get; set; } = "num1"; // int | num1 | num2 | pct | m1 | meters | duration
    public double? A { get; set; }
    public double? B { get; set; }
    public double? Delta { get; set; }
    public int Direction { get; set; } = 1; // 1 = higher is better, -1 = lower is better
    public string Better { get; set; } = "na"; // a | b | even | na
}

public sealed class ComparisonTrendSeries
{
    public List<double?> A { get; set; } = new();
    public List<double?> B { get; set; } = new();
}

public sealed class ComparisonTrend
{
    public List<string> Labels { get; set; } = new();
    public List<double?> A { get; set; } = new();
    public List<double?> B { get; set; } = new();
    // Per-metric trend lines: kills | kd | damage | placement | winRate
    public Dictionary<string, ComparisonTrendSeries> Metrics { get; set; } = new();
}

public sealed class ComparisonStreak
{
    public string CurrentType { get; set; } = string.Empty; // W | L | ""
    public int CurrentLength { get; set; }
    public int BestWinStreak { get; set; }
    public int BestLossStreak { get; set; }
}

public sealed class ComparisonRecords
{
    public int? MostKills { get; set; }
    public string MostKillsWhen { get; set; } = string.Empty;
    public double? BestKd { get; set; }
    public string BestKdWhen { get; set; } = string.Empty;
    public int? BestPlacement { get; set; }
    public string BestPlacementWhen { get; set; } = string.Empty;
    public int? MostDamage { get; set; }
    public string MostDamageWhen { get; set; } = string.Empty;
    public int LongestWinStreak { get; set; }
}

public sealed class ComparisonBreakdownRow
{
    public string Dimension { get; set; } = "map"; // map | agent
    public string Name { get; set; } = string.Empty;
    public ComparisonMetrics A { get; set; } = new();
    public ComparisonMetrics B { get; set; } = new();
}

public sealed class ComparisonGameResult
{
    public string Game { get; set; } = string.Empty;
    public ComparisonMetrics A { get; set; } = new();
    public ComparisonMetrics B { get; set; } = new();
    public List<ComparisonMetricDelta> Deltas { get; set; } = new();
    public List<ComparisonExtraMetric> Extras { get; set; } = new();
    public ComparisonTrend Trend { get; set; } = new();
    public ComparisonStreak StreakA { get; set; } = new();
    public ComparisonStreak StreakB { get; set; } = new();
    public ComparisonRecords Records { get; set; } = new();
    public List<ComparisonBreakdownRow> Breakdown { get; set; } = new();
    public List<ComparisonMatchLine> MatchesA { get; set; } = new();
    public List<ComparisonMatchLine> MatchesB { get; set; } = new();
}

public sealed class ComparisonResult
{
    public string LabelA { get; set; } = "A";
    public string LabelB { get; set; } = "B";
    public bool AAvailable { get; set; }
    public bool BAvailable { get; set; }
    public ComparisonMetrics OverallA { get; set; } = new();
    public ComparisonMetrics OverallB { get; set; } = new();
    public List<ComparisonGameResult> Games { get; set; } = new();
}

/// <summary>
/// Pure comparison math for the Compare tab. Only real tracked values are used; missing data stays null (N/A).
/// </summary>
public static class ComparisonCalculator
{
    public static readonly (string Key, string Label, int Direction)[] MetricDefs =
    {
        ("kd", "K/D", 1),
        ("kda", "K/D/A ratio", 1),
        ("kills", "Kills / match", 1),
        ("deaths", "Deaths / match", -1),
        ("assists", "Assists / match", 1),
        ("damage", "Damage / match", 1),
        ("score", "Score / match", 1),
        ("winRate", "Win rate", 1),
        ("placement", "Avg placement", -1)
    };

    private sealed class SideWindow
    {
        public bool Valid;
        public string Kind = "time"; // session | match | time | last10 | prev10
        public string Label = string.Empty;
        public string? SessionId;
        public string? MatchId;
        public DateTime FromUtc = DateTime.MinValue;
        public DateTime ToUtc = DateTime.MaxValue;

        public bool Contains(ComparisonInputMatch m)
        {
            if (!Valid) return false;
            return m.StartedAtUtc >= FromUtc && m.StartedAtUtc < ToUtc;
        }
    }

    public static string PresetLabel(string preset) => preset switch
    {
        "7d" => "Last 7 days",
        "30d" => "Last 30 days",
        "90d" => "Last 90 days",
        "all" => "All time",
        "prev" => "Previous period",
        "last10" => "Last 10 matches",
        "prev10" => "Previous 10 matches",
        _ => "Last 30 days"
    };

    public static ComparisonResult Run(IReadOnlyList<ComparisonInputMatch> all, ComparisonSide sideA, ComparisonSide sideB, DateTime nowUtc, string? gameFilter = null)
    {
        var winA = Resolve(sideA, null, nowUtc);
        var winB = Resolve(sideB, sideA, nowUtc);

        var result = new ComparisonResult
        {
            LabelA = winA.Label,
            LabelB = winB.Label,
            AAvailable = winA.Valid,
            BAvailable = winB.Valid
        };

        var games = new List<string>();
        foreach (var def in GameCatalog.All)
        {
            if (!string.IsNullOrEmpty(gameFilter) && !string.Equals(def.Id, gameFilter, StringComparison.OrdinalIgnoreCase)) continue;
            games.Add(def.Id);
        }
        foreach (var extra in all.Select(m => m.Game).Where(g => !string.IsNullOrWhiteSpace(g)))
        {
            if (!string.IsNullOrEmpty(gameFilter) && !string.Equals(extra, gameFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (!games.Contains(extra, StringComparer.OrdinalIgnoreCase)) games.Add(extra.ToLowerInvariant());
        }

        var overallA = new List<ComparisonInputMatch>();
        var overallB = new List<ComparisonInputMatch>();
        foreach (var game in games)
        {
            var gameAll = all.Where(m => Same(m.Game, game)).OrderBy(m => m.StartedAtUtc).ToList();
            var inA = winA.Valid ? Select(gameAll, winA) : new List<ComparisonInputMatch>();
            var inB = winB.Valid ? Select(gameAll, winB) : new List<ComparisonInputMatch>();
            if (inA.Count == 0 && inB.Count == 0) continue;
            overallA.AddRange(inA);
            overallB.AddRange(inB);

            var metricsA = Compute(inA);
            var metricsB = Compute(inB);
            result.Games.Add(new ComparisonGameResult
            {
                Game = game,
                A = metricsA,
                B = metricsB,
                Deltas = BuildDeltas(metricsA, metricsB),
                Extras = BuildExtras(inA, inB),
                Trend = BuildTrend(inA, inB),
                StreakA = BuildStreak(inA),
                StreakB = BuildStreak(inB),
                Records = BuildRecords(gameAll),
                Breakdown = BuildBreakdown(inA, inB),
                MatchesA = inA.TakeLast(30).Select(ToLine).ToList(),
                MatchesB = inB.TakeLast(30).Select(ToLine).ToList()
            });
        }
        result.OverallA = Compute(overallA);
        result.OverallB = Compute(overallB);
        return result;
    }

    private static ComparisonMatchLine ToLine(ComparisonInputMatch m) => new()
    {
        Id = m.Id,
        Label = m.Label,
        Game = m.Game,
        Mode = m.Mode,
        Map = m.Map,
        Agent = m.Agent,
        StartedAtUtc = m.StartedAtUtc,
        Kills = m.Kills,
        Deaths = m.Deaths,
        Assists = m.Assists,
        Damage = m.Damage,
        Score = m.Score,
        Placement = m.Placement,
        Win = m.Win,
        DurationSeconds = m.DurationSeconds
    };

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static SideWindow Resolve(ComparisonSide side, ComparisonSide? baseSide, DateTime nowUtc)
    {
        var type = (side.Type ?? "period").ToLowerInvariant();
        if (type == "session")
        {
            if (string.IsNullOrWhiteSpace(side.SessionId))
                return new SideWindow { Valid = false, Kind = "session", Label = side.Label ?? "Session" };
            return new SideWindow { Valid = true, Kind = "session", SessionId = side.SessionId, Label = side.Label ?? "Session" };
        }
        if (type == "match")
        {
            if (string.IsNullOrWhiteSpace(side.MatchId))
                return new SideWindow { Valid = false, Kind = "match", Label = side.Label ?? "Match" };
            return new SideWindow { Valid = true, Kind = "match", MatchId = side.MatchId, Label = side.Label ?? "Match" };
        }

        var preset = (side.Preset ?? "30d").ToLowerInvariant();

        if (preset == "last10")
            return new SideWindow { Valid = true, Kind = "last10", Label = "Last 10 matches" };

        if (preset == "prev10")
        {
            bool baseIsLast10 = baseSide != null
                && string.Equals(baseSide.Type, "period", StringComparison.OrdinalIgnoreCase)
                && string.Equals((baseSide.Preset ?? string.Empty).ToLowerInvariant(), "last10", StringComparison.OrdinalIgnoreCase);
            if (!baseIsLast10)
                return new SideWindow { Valid = false, Kind = "prev10", Label = "Previous 10 matches" };
            return new SideWindow { Valid = true, Kind = "prev10", Label = "Previous 10 matches" };
        }

        var days = preset switch { "7d" => 7, "30d" => 30, "90d" => 90, _ => 0 };

        if (preset == "prev")
        {
            int baseDays = 0;
            if (baseSide != null && string.Equals(baseSide.Type, "period", StringComparison.OrdinalIgnoreCase))
            {
                baseDays = (baseSide.Preset ?? string.Empty).ToLowerInvariant() switch { "7d" => 7, "30d" => 30, "90d" => 90, _ => 0 };
            }
            if (baseDays <= 0)
                return new SideWindow { Valid = false, Label = "Previous period" };
            return new SideWindow
            {
                Valid = true,
                Kind = "time",
                Label = $"Previous {baseDays} days",
                FromUtc = nowUtc.AddDays(-baseDays * 2),
                ToUtc = nowUtc.AddDays(-baseDays)
            };
        }

        if (preset == "all")
        {
            return new SideWindow { Valid = true, Kind = "time", Label = side.Label ?? PresetLabel("all"), FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue };
        }

        var d = days > 0 ? days : 30;
        return new SideWindow
        {
            Valid = true,
            Kind = "time",
            Label = side.Label ?? PresetLabel(preset == "7d" || preset == "90d" ? preset : "30d"),
            FromUtc = nowUtc.AddDays(-d),
            ToUtc = DateTime.MaxValue
        };
    }

    private static List<ComparisonInputMatch> Select(List<ComparisonInputMatch> gameAll, SideWindow win)
    {
        switch (win.Kind)
        {
            case "session":
                return gameAll.Where(m => Same(m.SessionId, win.SessionId)).ToList();
            case "match":
                return gameAll.Where(m => Same(m.Id, win.MatchId)).ToList();
            case "last10":
                return gameAll.TakeLast(10).ToList();
            case "prev10":
            {
                var lastCount = Math.Min(10, gameAll.Count);
                var before = gameAll.Take(gameAll.Count - lastCount).ToList();
                return before.TakeLast(10).ToList();
            }
            case "time":
                return gameAll.Where(win.Contains).ToList();
            default:
                return new List<ComparisonInputMatch>();
        }
    }

    public static ComparisonMetrics Compute(IReadOnlyList<ComparisonInputMatch> matches)
    {
        var m = new ComparisonMetrics { Matches = matches.Count };
        if (matches.Count == 0) return m;

        double? Avg(Func<ComparisonInputMatch, double?> pick)
        {
            double sum = 0; int n = 0;
            foreach (var x in matches) { var v = pick(x); if (v.HasValue) { sum += v.Value; n++; } }
            return n > 0 ? sum / n : null;
        }

        double? Sum(Func<ComparisonInputMatch, double?> pick)
        {
            double sum = 0; int n = 0;
            foreach (var x in matches) { var v = pick(x); if (v.HasValue) { sum += v.Value; n++; } }
            return n > 0 ? sum : null;
        }

        m.Kills = Round(Avg(x => x.Kills), 2);
        m.Deaths = Round(Avg(x => x.Deaths), 2);
        m.Assists = Round(Avg(x => x.Assists), 2);
        m.Damage = Round(Avg(x => x.Damage), 1);
        m.Placement = Round(Avg(x => x.Placement), 2);
        m.Score = Round(Avg(x => x.Score), 1);
        m.DurationSeconds = Round(Avg(x => x.DurationSeconds), 1);
        m.TotalKills = Sum(x => x.Kills);
        m.TotalDeaths = Sum(x => x.Deaths);
        m.TotalAssists = Sum(x => x.Assists);
        m.TotalDamage = Sum(x => x.Damage);
        m.TotalScore = Sum(x => x.Score);

        double sumKills = 0, sumDeaths = 0, sumAssists = 0; int kdPairs = 0; bool hasAssists = false;
        foreach (var x in matches)
        {
            if (x.Kills.HasValue && x.Deaths.HasValue)
            {
                sumKills += x.Kills.Value;
                sumDeaths += x.Deaths.Value;
                kdPairs++;
                if (x.Assists.HasValue) { sumAssists += x.Assists.Value; hasAssists = true; }
            }
        }
        m.Kd = kdPairs > 0 && sumDeaths > 0 ? Math.Round(sumKills / sumDeaths, 2) : null;
        m.Kda = kdPairs > 0 && sumDeaths > 0 && hasAssists ? Math.Round((sumKills + sumAssists) / sumDeaths, 2) : null;

        int wins = 0, decided = 0;
        foreach (var x in matches)
        {
            bool hasWin = x.Win.HasValue || x.Placement.HasValue;
            if (!hasWin) continue;
            decided++;
            if (x.Win == true || (x.Win == null && x.Placement == 1)) wins++;
        }
        m.Decided = decided;
        m.Wins = wins;
        m.Losses = decided - wins;
        m.WinRate = decided > 0 ? Math.Round(wins * 100.0 / decided, 1) : null;

        ComparisonInputMatch? best = null;
        foreach (var x in matches)
        {
            if (!HasAnyStat(x)) continue;
            if (best == null || BetterMatch(x, best)) best = x;
        }
        if (best != null) m.BestMatchLabel = DescribeMatch(best);
        return m;
    }

    private static bool HasAnyStat(ComparisonInputMatch m) =>
        m.Kills.HasValue || m.Deaths.HasValue || m.Assists.HasValue || m.Damage.HasValue ||
        m.Placement.HasValue || m.Score.HasValue || m.Win.HasValue;

    private static bool BetterMatch(ComparisonInputMatch x, ComparisonInputMatch best)
    {
        if (x.Placement.HasValue != best.Placement.HasValue) return x.Placement.HasValue;
        if (x.Placement.HasValue && best.Placement.HasValue && x.Placement != best.Placement)
            return x.Placement < best.Placement;
        var xk = x.Kills ?? -1; var bk = best.Kills ?? -1;
        if (xk != bk) return xk > bk;
        var xd = x.Damage ?? -1; var bd = best.Damage ?? -1;
        if (xd != bd) return xd > bd;
        return (x.Score ?? -1) > (best.Score ?? -1);
    }

    private static string DescribeMatch(ComparisonInputMatch m)
    {
        var title = new List<string>();
        if (!string.IsNullOrWhiteSpace(m.Map)) title.Add(m.Map.Trim());
        if (!string.IsNullOrWhiteSpace(m.Agent)) title.Add(m.Agent.Trim());
        if (title.Count == 0 && !string.IsNullOrWhiteSpace(m.Label)) title.Add(m.Label.Trim());
        var stats = new List<string>();
        if (m.Placement.HasValue) stats.Add($"#{m.Placement.Value}");
        else if (m.Win.HasValue) stats.Add(m.Win.Value ? "Win" : "Loss");
        if (m.Kills.HasValue && m.Deaths.HasValue && m.Assists.HasValue)
            stats.Add($"{m.Kills.Value:0}/{m.Deaths.Value:0}/{m.Assists.Value:0}");
        else
        {
            if (m.Kills.HasValue) stats.Add($"{m.Kills.Value:0} K");
            if (m.Deaths.HasValue) stats.Add($"{m.Deaths.Value:0} D");
            if (m.Assists.HasValue) stats.Add($"{m.Assists.Value:0} A");
        }
        if (stats.Count == 0 && m.Damage.HasValue) stats.Add($"{m.Damage.Value:0} dmg");
        var head = title.Count > 0 ? string.Join(" · ", title) : "Match";
        return stats.Count > 0 ? $"{head} — {string.Join(" · ", stats)}" : head;
    }

    private static double? Round(double? v, int digits) => v.HasValue ? Math.Round(v.Value, digits) : null;

    public static double? MetricValue(ComparisonMetrics m, string key) => key switch
    {
        "kd" => m.Kd,
        "kda" => m.Kda,
        "kills" => m.Kills,
        "deaths" => m.Deaths,
        "assists" => m.Assists,
        "damage" => m.Damage,
        "score" => m.Score,
        "placement" => m.Placement,
        "winRate" => m.WinRate,
        _ => null
    };

    private static List<ComparisonMetricDelta> BuildDeltas(ComparisonMetrics a, ComparisonMetrics b)
    {
        var list = new List<ComparisonMetricDelta>();
        foreach (var (key, _, direction) in MetricDefs)
        {
            var va = MetricValue(a, key);
            var vb = MetricValue(b, key);
            var delta = new ComparisonMetricDelta { Key = key, Direction = direction, A = va, B = vb };
            if (va.HasValue && vb.HasValue)
            {
                var diff = Math.Round(va.Value - vb.Value, 2);
                delta.Delta = diff;
                if (Math.Abs(diff) < 0.005) delta.Better = "even";
                else delta.Better = ((diff > 0) == (direction > 0)) ? "a" : "b";
            }
            else
            {
                delta.Better = "na";
            }
            list.Add(delta);
        }
        return list;
    }

    private sealed record ExtraDef(string Key, string Label, string Hint, string Unit, int Direction, Func<IReadOnlyList<ComparisonInputMatch>, double?> Calc);

    private static readonly ExtraDef[] ExtraDefs =
    {
        new("hsPct", "Headshot %", "Headshots ÷ total shots · higher is better", "pct", 1, HeadshotPct),
        new("headshots", "Headshots / match", "Average headshots per match · higher is better", "num1", 1, l => ExtraAvg(l, "headshots")),
        new("damageTaken", "Damage taken / match", "Average damage received · lower is better", "int", -1, l => ExtraAvg(l, "damageTaken")),
        new("adr", "ADR", "Damage per round · higher is better", "num1", 1, l => RoundsRatio(l, m => m.Damage, GameCatalog.Valorant)),
        new("acs", "ACS", "Score per round · higher is better", "int", 1, l => RoundsRatio(l, m => m.Score, GameCatalog.Valorant)),
        new("kpr", "Kills / round", "Average kills per round · higher is better", "num2", 1, l => RoundsRatio(l, m => m.Kills)),
        new("mvps", "MVPs / match", "Average MVPs per match · higher is better", "num2", 1, l => ExtraAvg(l, "mvps")),
        new("cs", "CS / match", "Average creep score per match · higher is better", "num1", 1, l => ExtraAvg(l, "cs")),
        new("csMin", "CS / min", "Creep score per minute · higher is better", "num1", 1, CsPerMinute),
        new("wards", "Wards / match", "Average ward score per match · higher is better", "num1", 1, l => ExtraAvg(l, "wards")),
        new("gpm", "GPM", "Gold per minute · higher is better", "int", 1, l => ExtraAvg(l, "gpm")),
        new("xpm", "XPM", "Experience per minute · higher is better", "int", 1, l => ExtraAvg(l, "xpm")),
        new("lastHits", "Last hits / match", "Average last hits per match · higher is better", "num1", 1, l => ExtraAvg(l, "lastHits")),
        new("denies", "Denies / match", "Average denies per match · higher is better", "num1", 1, l => ExtraAvg(l, "denies")),
        new("heroLevel", "Hero level", "Average hero level · higher is better", "num1", 1, l => ExtraAvg(l, "heroLevel")),
        new("netWorth", "Net worth", "Average net worth · higher is better", "int", 1, l => ExtraAvg(l, "netWorth")),
        new("dbnos", "DBNOs / match", "Enemies knocked down per match · higher is better", "num1", 1, l => ExtraAvg(l, "dbnos")),
        new("headshotKills", "Headshot kills / match", "Average headshot kills per match · higher is better", "num1", 1, l => ExtraAvg(l, "headshotKills")),
        new("hsKillPct", "Headshot kill %", "Headshot kills ÷ kills · higher is better", "pct", 1, HeadshotKillPct),
        new("killStreaks", "Kill streaks / match", "Average kill streaks per match · higher is better", "num1", 1, l => ExtraAvg(l, "killStreaks")),
        new("longestKill", "Longest kill", "Average longest kill distance · higher is better", "m1", 1, l => ExtraAvg(l, "longestKill")),
        new("killPlace", "Avg kill place", "Average placement by kills (1 = most kills) · lower is better", "num1", -1, l => ExtraAvg(l, "killPlace")),
        new("boosts", "Boosts / match", "Average boosts used per match · higher is better", "num1", 1, l => ExtraAvg(l, "boosts")),
        new("heals", "Heals / match", "Average heals used per match · higher is better", "num1", 1, l => ExtraAvg(l, "heals")),
        new("revives", "Revives / match", "Average teammates revived per match · higher is better", "num1", 1, l => ExtraAvg(l, "revives")),
        new("distance", "Distance travelled / match", "Walking + riding + swimming · higher is better", "meters", 1, l => ExtraAvg(l, "distance")),
        new("timeSurvived", "Time survived / match", "Average time alive per match · higher is better", "duration", 1, l => ExtraAvg(l, "timeSurvived")),
        new("weaponsAcquired", "Weapons acquired / match", "Average weapons picked up per match · higher is better", "num1", 1, l => ExtraAvg(l, "weaponsAcquired")),
        new("vehicleDestroys", "Vehicles destroyed / match", "Average vehicles destroyed per match · higher is better", "num1", 1, l => ExtraAvg(l, "vehicleDestroys")),
        new("roadKills", "Road kills / match", "Average road kills per match · higher is better", "num1", 1, l => ExtraAvg(l, "roadKills")),
        new("teamKills", "Team kills / match", "Average team kills per match · lower is better", "num1", -1, l => ExtraAvg(l, "teamKills")),
        new("saves", "Saves / match", "Average saves per match · higher is better", "num1", 1, l => ExtraAvg(l, "saves")),
        new("shots", "Shots / match", "Average shots per match · higher is better", "num1", 1, l => ExtraAvg(l, "shots")),
        new("shotPct", "Shooting %", "Goals ÷ shots × 100 · higher is better", "pct", 1, ShootingPct),
        new("demos", "Demos / match", "Average demos per match · higher is better", "num1", 1, l => ExtraAvg(l, "demos")),
        new("accuracy", "Accuracy %", "Shot accuracy from the replay · higher is better", "pct", 1, l => ExtraAvg(l, "accuracy")),
        new("players", "Players in match", "Average lobby size · higher is better", "num1", 1, l => ExtraAvg(l, "players"))
    };

    private static double? ExtraAvg(IReadOnlyList<ComparisonInputMatch> list, string key)
    {
        double sum = 0; int n = 0;
        foreach (var m in list)
        {
            if (m.Extra == null) continue;
            if (m.Extra.TryGetValue(key, out var v) && double.IsFinite(v)) { sum += v; n++; }
        }
        return n > 0 ? sum / n : null;
    }

    private static double? RoundsFor(ComparisonInputMatch m)
    {
        if (m.Extra == null) return null;
        if (m.Extra.TryGetValue("rounds", out var r) && r > 0) return r;
        if (m.Extra.TryGetValue("roundsWon", out var w) && m.Extra.TryGetValue("roundsLost", out var l) && w + l > 0) return w + l;
        return null;
    }

    private static double? RoundsRatio(IReadOnlyList<ComparisonInputMatch> list, Func<ComparisonInputMatch, double?> pick, string? onlyGame = null)
    {
        double num = 0, rounds = 0;
        foreach (var m in list)
        {
            if (onlyGame != null && !string.Equals(m.Game, onlyGame, StringComparison.OrdinalIgnoreCase)) continue;
            var r = RoundsFor(m);
            var v = pick(m);
            if (r.HasValue && r.Value > 0 && v.HasValue) { num += v.Value; rounds += r.Value; }
        }
        return rounds > 0 ? num / rounds : null;
    }

    private static double? HeadshotPct(IReadOnlyList<ComparisonInputMatch> list)
    {
        double hs = 0, shots = 0; int n = 0;
        foreach (var m in list)
        {
            if (m.Extra == null) continue;
            bool hasAny = false;
            foreach (var key in new[] { "headshots", "bodyshots", "legshots" })
            {
                if (m.Extra.TryGetValue(key, out var v) && double.IsFinite(v) && v >= 0)
                {
                    hasAny = true;
                    shots += v;
                    if (key == "headshots") hs += v;
                }
            }
            if (hasAny) n++;
        }
        return n > 0 && shots > 0 ? hs / shots * 100.0 : null;
    }

    private static double? HeadshotKillPct(IReadOnlyList<ComparisonInputMatch> list)
    {
        double hs = 0, kills = 0; int n = 0;
        foreach (var m in list)
        {
            if (m.Extra != null && m.Extra.TryGetValue("headshotKills", out var h) && m.Kills.HasValue)
            {
                hs += h; kills += m.Kills.Value; n++;
            }
        }
        return n > 0 && kills > 0 ? hs / kills * 100.0 : null;
    }

    private static double? CsPerMinute(IReadOnlyList<ComparisonInputMatch> list)
    {
        double cs = 0, minutes = 0;
        foreach (var m in list)
        {
            if (m.Extra != null && m.Extra.TryGetValue("cs", out var c) && m.DurationSeconds.HasValue && m.DurationSeconds.Value > 0)
            {
                cs += c;
                minutes += m.DurationSeconds.Value / 60.0;
            }
        }
        return minutes > 0 ? cs / minutes : null;
    }

    private static double? ShootingPct(IReadOnlyList<ComparisonInputMatch> list)
    {
        double goals = 0, shots = 0;
        foreach (var m in list)
        {
            if (m.Extra != null && m.Extra.TryGetValue("shots", out var s) && s > 0 && m.Kills.HasValue)
            {
                shots += s;
                goals += m.Kills.Value;
            }
        }
        return shots > 0 ? goals / shots * 100.0 : null;
    }

    private static List<ComparisonExtraMetric> BuildExtras(IReadOnlyList<ComparisonInputMatch> a, IReadOnlyList<ComparisonInputMatch> b)
    {
        var list = new List<ComparisonExtraMetric>();
        foreach (var def in ExtraDefs)
        {
            var va = Round(def.Calc(a), 2);
            var vb = Round(def.Calc(b), 2);
            if (!va.HasValue && !vb.HasValue) continue;
            var metric = new ComparisonExtraMetric
            {
                Key = def.Key,
                Label = def.Label,
                Hint = def.Hint,
                Unit = def.Unit,
                Direction = def.Direction,
                A = va,
                B = vb
            };
            if (va.HasValue && vb.HasValue)
            {
                var diff = Math.Round(va.Value - vb.Value, 2);
                metric.Delta = diff;
                if (Math.Abs(diff) < 0.005) metric.Better = "even";
                else metric.Better = ((diff > 0) == (def.Direction > 0)) ? "a" : "b";
            }
            list.Add(metric);
        }
        return list;
    }

    private static bool? Decided(ComparisonInputMatch m)
    {
        if (m.Win.HasValue) return m.Win.Value;
        if (m.Placement.HasValue) return m.Placement.Value == 1;
        return null;
    }

    private static ComparisonStreak BuildStreak(List<ComparisonInputMatch> matches)
    {
        var s = new ComparisonStreak();
        int winRun = 0, lossRun = 0, cur = 0;
        string curType = string.Empty;
        foreach (var m in matches)
        {
            var r = Decided(m);
            if (!r.HasValue) continue;
            if (r.Value)
            {
                winRun++; lossRun = 0;
                if (winRun > s.BestWinStreak) s.BestWinStreak = winRun;
            }
            else
            {
                lossRun++; winRun = 0;
                if (lossRun > s.BestLossStreak) s.BestLossStreak = lossRun;
            }
            var t = r.Value ? "W" : "L";
            if (curType == t) cur++; else { curType = t; cur = 1; }
        }
        s.CurrentType = curType;
        s.CurrentLength = cur;
        return s;
    }

    private static string ShortDate(DateTime dt) =>
        dt == DateTime.MinValue ? string.Empty : dt.ToString("MMM d", CultureInfo.InvariantCulture);

    private static ComparisonRecords BuildRecords(List<ComparisonInputMatch> all)
    {
        var rec = new ComparisonRecords();
        foreach (var m in all)
        {
            if (m.Kills.HasValue && (!rec.MostKills.HasValue || m.Kills.Value > rec.MostKills.Value))
            {
                rec.MostKills = (int)Math.Round(m.Kills.Value);
                rec.MostKillsWhen = ShortDate(m.StartedAtUtc);
            }
            if (m.Kills.HasValue && m.Deaths.HasValue && m.Deaths.Value > 0)
            {
                var kd = Math.Round(m.Kills.Value / m.Deaths.Value, 2);
                if (!rec.BestKd.HasValue || kd > rec.BestKd.Value)
                {
                    rec.BestKd = kd;
                    rec.BestKdWhen = ShortDate(m.StartedAtUtc);
                }
            }
            if (m.Placement.HasValue && (!rec.BestPlacement.HasValue || m.Placement.Value < rec.BestPlacement.Value))
            {
                rec.BestPlacement = (int)Math.Round(m.Placement.Value);
                rec.BestPlacementWhen = ShortDate(m.StartedAtUtc);
            }
            if (m.Damage.HasValue && (!rec.MostDamage.HasValue || m.Damage.Value > rec.MostDamage.Value))
            {
                rec.MostDamage = (int)Math.Round(m.Damage.Value);
                rec.MostDamageWhen = ShortDate(m.StartedAtUtc);
            }
        }
        rec.LongestWinStreak = BuildStreak(all).BestWinStreak;
        return rec;
    }

    private static List<ComparisonBreakdownRow> BuildBreakdown(List<ComparisonInputMatch> a, List<ComparisonInputMatch> b)
    {
        var rows = new List<ComparisonBreakdownRow>();

        void AddDimension(string dimension, Func<ComparisonInputMatch, string> pick)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Collect(IEnumerable<ComparisonInputMatch> list)
            {
                foreach (var m in list)
                {
                    var n = (pick(m) ?? string.Empty).Trim();
                    if (n.Length == 0) continue;
                    if (seen.Add(n)) names.Add(n);
                }
            }
            Collect(a);
            Collect(b);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names)
            {
                var inA = a.Where(m => string.Equals((pick(m) ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
                var inB = b.Where(m => string.Equals((pick(m) ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
                rows.Add(new ComparisonBreakdownRow
                {
                    Dimension = dimension,
                    Name = name,
                    A = Compute(inA),
                    B = Compute(inB)
                });
            }
        }

        AddDimension("map", m => m.Map);
        AddDimension("agent", m => m.Agent);
        return rows;
    }

    private static ComparisonTrend BuildTrend(List<ComparisonInputMatch> a, List<ComparisonInputMatch> b)
    {
        const int take = 12;
        var ta = a.TakeLast(take).ToList();
        var tb = b.TakeLast(take).ToList();
        var n = Math.Max(ta.Count, tb.Count);
        var trend = new ComparisonTrend();
        for (int i = 0; i < n; i++) trend.Labels.Add((i + 1).ToString());

        double? Kd(ComparisonInputMatch m) =>
            m.Kills.HasValue && m.Deaths.HasValue && m.Deaths.Value > 0
                ? Math.Round(m.Kills.Value / m.Deaths.Value, 2)
                : null;

        double? WinValue(ComparisonInputMatch m)
        {
            var r = Decided(m);
            return r.HasValue ? (r.Value ? 100 : 0) : null;
        }

        void AddSeries(string key, Func<ComparisonInputMatch, double?> pick)
        {
            var serie = new ComparisonTrendSeries();
            for (int i = 0; i < n; i++)
            {
                serie.A.Add(i < ta.Count ? pick(ta[i]) : null);
                serie.B.Add(i < tb.Count ? pick(tb[i]) : null);
            }
            trend.Metrics[key] = serie;
        }

        AddSeries("kills", m => m.Kills);
        AddSeries("kd", Kd);
        AddSeries("assists", m => m.Assists);
        AddSeries("damage", m => m.Damage);
        AddSeries("score", m => m.Score);
        AddSeries("placement", m => m.Placement);
        AddSeries("winRate", WinValue);

        if (trend.Metrics.TryGetValue("kills", out var kills))
        {
            trend.A = kills.A;
            trend.B = kills.B;
        }
        return trend;
    }
}
