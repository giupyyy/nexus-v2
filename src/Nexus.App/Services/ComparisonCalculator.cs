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
    public double? Kills { get; set; }
    public double? Deaths { get; set; }
    public double? Damage { get; set; }
    public double? Placement { get; set; }
    public double? WinRate { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Decided { get; set; }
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
    public ComparisonTrend Trend { get; set; } = new();
    public ComparisonStreak StreakA { get; set; } = new();
    public ComparisonStreak StreakB { get; set; } = new();
    public ComparisonRecords Records { get; set; } = new();
    public List<ComparisonBreakdownRow> Breakdown { get; set; } = new();
}

public sealed class ComparisonResult
{
    public string LabelA { get; set; } = "A";
    public string LabelB { get; set; } = "B";
    public bool AAvailable { get; set; }
    public bool BAvailable { get; set; }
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
        ("kills", "Kills", 1),
        ("deaths", "Deaths", -1),
        ("damage", "Damage", 1),
        ("placement", "Placement", -1),
        ("winRate", "Win rate", 1)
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

        foreach (var game in games)
        {
            var gameAll = all.Where(m => Same(m.Game, game)).OrderBy(m => m.StartedAtUtc).ToList();
            var inA = winA.Valid ? Select(gameAll, winA) : new List<ComparisonInputMatch>();
            var inB = winB.Valid ? Select(gameAll, winB) : new List<ComparisonInputMatch>();
            if (inA.Count == 0 && inB.Count == 0) continue;

            var metricsA = Compute(inA);
            var metricsB = Compute(inB);
            result.Games.Add(new ComparisonGameResult
            {
                Game = game,
                A = metricsA,
                B = metricsB,
                Deltas = BuildDeltas(metricsA, metricsB),
                Trend = BuildTrend(inA, inB),
                StreakA = BuildStreak(inA),
                StreakB = BuildStreak(inB),
                Records = BuildRecords(gameAll),
                Breakdown = BuildBreakdown(inA, inB)
            });
        }
        return result;
    }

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

        m.Kills = Round(Avg(x => x.Kills), 2);
        m.Deaths = Round(Avg(x => x.Deaths), 2);
        m.Damage = Round(Avg(x => x.Damage), 1);
        m.Placement = Round(Avg(x => x.Placement), 2);

        double sumKills = 0, sumDeaths = 0; int kdPairs = 0;
        foreach (var x in matches)
        {
            if (x.Kills.HasValue && x.Deaths.HasValue) { sumKills += x.Kills.Value; sumDeaths += x.Deaths.Value; kdPairs++; }
        }
        m.Kd = kdPairs > 0 && sumDeaths > 0 ? Math.Round(sumKills / sumDeaths, 2) : null;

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
        return m;
    }

    private static double? Round(double? v, int digits) => v.HasValue ? Math.Round(v.Value, digits) : null;

    public static double? MetricValue(ComparisonMetrics m, string key) => key switch
    {
        "kd" => m.Kd,
        "kills" => m.Kills,
        "deaths" => m.Deaths,
        "damage" => m.Damage,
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
        AddSeries("damage", m => m.Damage);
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
