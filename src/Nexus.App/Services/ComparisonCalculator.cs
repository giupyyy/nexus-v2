using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

public sealed class ComparisonInputMatch
{
    public string Game { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public double? Kills { get; set; }
    public double? Deaths { get; set; }
    public double? Damage { get; set; }
    public double? Placement { get; set; }
    public bool? Win { get; set; }
}

public sealed class ComparisonSide
{
    public string Type { get; set; } = "period"; // session | period
    public string? SessionId { get; set; }
    public string Preset { get; set; } = "30d"; // 7d | 30d | 90d | all | prev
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

public sealed class ComparisonTrend
{
    public List<string> Labels { get; set; } = new();
    public List<double?> A { get; set; } = new();
    public List<double?> B { get; set; } = new();
}

public sealed class ComparisonGameResult
{
    public string Game { get; set; } = string.Empty;
    public ComparisonMetrics A { get; set; } = new();
    public ComparisonMetrics B { get; set; } = new();
    public List<ComparisonMetricDelta> Deltas { get; set; } = new();
    public ComparisonTrend Trend { get; set; } = new();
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
        public string Label = string.Empty;
        public string? SessionId;
        public DateTime FromUtc = DateTime.MinValue;
        public DateTime ToUtc = DateTime.MaxValue;

        public bool Contains(ComparisonInputMatch m)
        {
            if (!Valid) return false;
            if (SessionId != null) return string.Equals(m.SessionId, SessionId, StringComparison.OrdinalIgnoreCase);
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
            var inA = winA.Valid
                ? all.Where(m => Same(m.Game, game) && winA.Contains(m)).OrderBy(m => m.StartedAtUtc).ToList()
                : new List<ComparisonInputMatch>();
            var inB = winB.Valid
                ? all.Where(m => Same(m.Game, game) && winB.Contains(m)).OrderBy(m => m.StartedAtUtc).ToList()
                : new List<ComparisonInputMatch>();
            if (inA.Count == 0 && inB.Count == 0) continue;

            var metricsA = Compute(inA);
            var metricsB = Compute(inB);
            result.Games.Add(new ComparisonGameResult
            {
                Game = game,
                A = metricsA,
                B = metricsB,
                Deltas = BuildDeltas(metricsA, metricsB),
                Trend = BuildTrend(inA, inB)
            });
        }
        return result;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static SideWindow Resolve(ComparisonSide side, ComparisonSide? baseSide, DateTime nowUtc)
    {
        if (string.Equals(side.Type, "session", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(side.SessionId))
                return new SideWindow { Valid = false, Label = side.Label ?? "Session" };
            return new SideWindow { Valid = true, SessionId = side.SessionId, Label = side.Label ?? "Session" };
        }

        var preset = (side.Preset ?? "30d").ToLowerInvariant();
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
                Label = $"Previous {baseDays} days",
                FromUtc = nowUtc.AddDays(-baseDays * 2),
                ToUtc = nowUtc.AddDays(-baseDays)
            };
        }

        if (preset == "all")
        {
            return new SideWindow { Valid = true, Label = side.Label ?? PresetLabel("all"), FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue };
        }

        var d = days > 0 ? days : 30;
        return new SideWindow { Valid = true, Label = side.Label ?? PresetLabel(preset == "7d" || preset == "90d" ? preset : "30d"), FromUtc = nowUtc.AddDays(-d), ToUtc = DateTime.MaxValue };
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

    private static ComparisonTrend BuildTrend(List<ComparisonInputMatch> a, List<ComparisonInputMatch> b)
    {
        const int take = 12;
        var ta = a.Skip(Math.Max(0, a.Count - take)).ToList();
        var tb = b.Skip(Math.Max(0, b.Count - take)).ToList();
        var n = Math.Max(ta.Count, tb.Count);
        var trend = new ComparisonTrend();
        for (int i = 0; i < n; i++)
        {
            trend.Labels.Add((i + 1).ToString());
            trend.A.Add(i < ta.Count ? ta[i].Kills : null);
            trend.B.Add(i < tb.Count ? tb[i].Kills : null);
        }
        return trend;
    }
}
