using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ComparisonTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private static ComparisonInputMatch M(string game, string? session, double? kills, double? deaths, double? damage = null, double? placement = null, bool? win = null, int daysAgo = 1, string? id = null, string? map = null, string? agent = null, double? assists = null, double? score = null, double? durationSeconds = null, Dictionary<string, double>? extra = null) => new()
    {
        Id = id ?? string.Empty,
        Game = game,
        SessionId = session,
        StartedAtUtc = Now.AddDays(-daysAgo),
        Kills = kills,
        Deaths = deaths,
        Assists = assists,
        Damage = damage,
        Placement = placement,
        Score = score,
        DurationSeconds = durationSeconds,
        Win = win,
        Map = map ?? string.Empty,
        Agent = agent ?? string.Empty,
        Extra = extra ?? new Dictionary<string, double>()
    };

    private static ComparisonSide Session(string id) => new() { Type = "session", SessionId = id, Label = id };
    private static ComparisonSide Period(string preset) => new() { Type = "period", Preset = preset };

    [Fact]
    public void Kd_IsNa_WhenDeathsMissingOrZero()
    {
        var noDeaths = ComparisonCalculator.Compute(new[] { M("valorant", "s", 20, null) });
        Assert.Null(noDeaths.Kd);
        Assert.Equal(20, noDeaths.Kills);

        var zeroDeaths = ComparisonCalculator.Compute(new[] { M("valorant", "s", 20, 0) });
        Assert.Null(zeroDeaths.Kd);
    }

    [Fact]
    public void Kd_UsesTotals_NotAverageOfRatios()
    {
        var m = ComparisonCalculator.Compute(new[]
        {
            M("cs2", "s", 20, 10),
            M("cs2", "s", 10, 5)
        });
        // 30 kills / 15 deaths = 2.0 (average of 2.0 and 2.0 would be the same; add uneven pair)
        Assert.Equal(2.0, m.Kd);
        Assert.Equal(15.0, m.Kills);
        Assert.Equal(7.5, m.Deaths);
    }

    [Fact]
    public void WinRate_UsesWinFlagAndPlacementWinner()
    {
        var m = ComparisonCalculator.Compute(new[]
        {
            M("fortnite", "s", 5, null, placement: 1),   // win by placement
            M("fortnite", "s", 3, null, placement: 4),   // loss by placement
            M("fortnite", "s", 1, null),                 // no result -> ignored
            M("fortnite", "s", 2, null, placement: 2, win: true)  // explicit win wins over placement
        });
        Assert.Equal(4, m.Matches);
        Assert.Equal(3, m.Decided);
        Assert.Equal(2, m.Wins);
        Assert.Equal(1, m.Losses);
        Assert.Equal(66.7, m.WinRate);
    }

    [Fact]
    public void WinRate_IsNa_WhenNoWinOrPlacementData()
    {
        var m = ComparisonCalculator.Compute(new[] { M("lol", "s", 10, 2) });
        Assert.Null(m.WinRate);
        Assert.Equal(0, m.Decided);
    }

    [Fact]
    public void Deltas_MarkHigherOrLowerAsBetter()
    {
        var a = ComparisonCalculator.Compute(new[] { M("cs2", "s", 20, 10, placement: 2) });
        var b = ComparisonCalculator.Compute(new[] { M("cs2", "s", 14, 14, placement: 5) });
        var result = ComparisonCalculator.Run(new[]
        {
            M("cs2", "s", 20, 10, placement: 2),
            M("cs2", "t", 14, 14, placement: 5)
        }, Session("s"), Session("t"), Now);

        var g = Assert.Single(result.Games);
        var kd = g.Deltas.Single(d => d.Key == "kd");
        Assert.Equal("a", kd.Better);
        var deaths = g.Deltas.Single(d => d.Key == "deaths");
        Assert.Equal("a", deaths.Better); // fewer deaths is better
        var placement = g.Deltas.Single(d => d.Key == "placement");
        Assert.Equal(-3, placement.Delta);
        Assert.Equal("a", placement.Better); // lower placement is better
        var winRate = g.Deltas.Single(d => d.Key == "winRate");
        Assert.Equal("even", winRate.Better); // both sides lost their only placement-decided match (0% vs 0%)
    }

    [Fact]
    public void Deltas_AreNa_WhenOneSideIsMissingTheMetric()
    {
        var result = ComparisonCalculator.Run(new[]
        {
            M("valorant", "s", 20, 10, damage: null, win: true),
            M("valorant", "t", 12, 9, damage: 1400, win: false)
        }, Session("s"), Session("t"), Now);

        var deltas = Assert.Single(result.Games).Deltas;
        var damage = deltas.Single(d => d.Key == "damage");
        Assert.Null(damage.Delta);
        Assert.Equal("na", damage.Better);
        var winRate = deltas.Single(d => d.Key == "winRate");
        Assert.Equal(100, winRate.A);
        Assert.Equal(0, winRate.B);
        Assert.Equal("a", winRate.Better);
        var kd = deltas.Single(d => d.Key == "kd");
        Assert.Equal(2.0, kd.A);
        Assert.Equal(1.33, kd.B);
        Assert.Equal(0.67, kd.Delta);
    }

    [Fact]
    public void SessionSide_FiltersBySessionId_AndKeepsGameSeparate()
    {
        var data = new[]
        {
            M("cs2", "s", 20, 10),
            M("lol", "s", 8, 4),
            M("cs2", "t", 10, 10)
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        Assert.Equal(2, result.Games.Count);
        var cs2 = result.Games.Single(g => g.Game == "cs2");
        Assert.Equal(1, cs2.A.Matches);
        Assert.Equal(1, cs2.B.Matches);
        var lol = result.Games.Single(g => g.Game == "lol");
        Assert.Equal(1, lol.A.Matches);
        Assert.Equal(0, lol.B.Matches);
        Assert.Null(lol.B.Kd);
        Assert.Equal("na", lol.Deltas.Single(d => d.Key == "kd").Better);
    }

    [Fact]
    public void Period_Last7Days_And_PreviousPeriodWindows()
    {
        var data = new[]
        {
            M("cs2", null, 10, 5, daysAgo: 2),    // last 7 days
            M("cs2", null, 30, 10, daysAgo: 9),   // previous 7 days
            M("cs2", null, 5, 5, daysAgo: 40)     // outside both
        };
        var result = ComparisonCalculator.Run(data, Period("7d"), Period("prev"), Now);
        var cs2 = Assert.Single(result.Games);
        Assert.Equal("Last 7 days", result.LabelA);
        Assert.Equal("Previous 7 days", result.LabelB);
        Assert.Equal(1, cs2.A.Matches);
        Assert.Equal(2.0, cs2.A.Kd);
        Assert.Equal(1, cs2.B.Matches);
        Assert.Equal(3.0, cs2.B.Kd);
        Assert.Equal("b", cs2.Deltas.Single(d => d.Key == "kd").Better);
    }

    [Fact]
    public void PreviousPeriod_IsUnavailable_WhenSideAIsNotAPeriod()
    {
        var result = ComparisonCalculator.Run(new[] { M("cs2", "s", 10, 5) }, Session("s"), Period("prev"), Now);
        Assert.True(result.AAvailable);
        Assert.False(result.BAvailable);
        Assert.Empty(result.Games[0].B.Kd is null ? new List<double>() : new List<double> { result.Games[0].B.Kd!.Value });
    }

    [Fact]
    public void GameFilter_RestrictsResultToThatGame()
    {
        var data = new[]
        {
            M("cs2", "s", 20, 10),
            M("cs2", "t", 14, 14),
            M("lol", "s", 8, 4),
            M("lol", "t", 2, 9)
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now, "cs2");
        var g = Assert.Single(result.Games);
        Assert.Equal("cs2", g.Game);
        Assert.Equal(20, g.A.Kills);
        Assert.Equal(14, g.B.Kills);
    }

    [Fact]
    public void Averages_IgnoreMissingValues()
    {
        var m = ComparisonCalculator.Compute(new[]
        {
            M("cs2", "s", 20, 10, damage: 1500),
            M("cs2", "s", 10, 6, damage: null)
        });
        Assert.Equal(15.0, m.Kills);
        Assert.Equal(1500.0, m.Damage);
        Assert.Equal(1.88, m.Kd!.Value, 2); // 30 kills / 16 deaths, rounded to 2 decimals
    }

    [Fact]
    public void Last10_Vs_Previous10_Splits_The_Twenty_Newest_Matches_Per_Game()
    {
        var data = new List<ComparisonInputMatch>();
        // 25 CS2 matches: newest 10 have kills 100..109, the 10 before have kills 0..9, 5 oldest have kills 500.
        for (int i = 0; i < 25; i++)
        {
            double kills = i < 5 ? 500 : i < 15 ? (i - 5) : (90 + i);
            data.Add(M("cs2", null, kills, 10, daysAgo: 100 - i));
        }
        // A different game is split on its own matches.
        data.Add(M("lol", null, 3, 1, win: true, daysAgo: 2));
        data.Add(M("lol", null, 7, 2, win: false, daysAgo: 1));

        var a = new ComparisonSide { Type = "period", Preset = "last10" };
        var b = new ComparisonSide { Type = "period", Preset = "prev10" };
        var result = ComparisonCalculator.Run(data, a, b, Now);

        Assert.Equal("Last 10 matches", result.LabelA);
        Assert.Equal("Previous 10 matches", result.LabelB);
        Assert.True(result.AAvailable);
        Assert.True(result.BAvailable);

        var cs2 = result.Games.Single(g => g.Game == "cs2");
        Assert.Equal(10, cs2.A.Matches);
        Assert.Equal(10, cs2.B.Matches);
        Assert.Equal(109.5, cs2.A.Kills); // i=15..24 -> 105..114
        Assert.Equal(4.5, cs2.B.Kills);   // i=5..14 -> 0..9
    }

    [Fact]
    public void Single_Match_Side_Filters_By_MatchId()
    {
        var data = new[]
        {
            M("valorant", "s", 20, 10, win: true, id: "m1", map: "Ascent", agent: "Jett"),
            M("valorant", "s", 5, 12, win: false, id: "m2", map: "Haven", agent: "Omen")
        };
        var a = new ComparisonSide { Type = "match", MatchId = "m1" };
        var b = new ComparisonSide { Type = "match", MatchId = "m2" };
        var result = ComparisonCalculator.Run(data, a, b, Now);
        var g = Assert.Single(result.Games);
        Assert.Equal(1, g.A.Matches);
        Assert.Equal(20, g.A.Kills);
        Assert.Equal(1, g.B.Matches);
        Assert.Equal(5, g.B.Kills);
        Assert.Equal("a", g.Deltas.Single(d => d.Key == "kd").Better);
    }

    [Fact]
    public void AllTime_Vs_Last30Days_Uses_Full_History_And_Recent_Window()
    {
        var data = new[]
        {
            M("cs2", "old", 10, 10, daysAgo: 60),
            M("cs2", "recent", 30, 10, daysAgo: 5),
            M("cs2", "recent", 20, 10, daysAgo: 10)
        };
        var result = ComparisonCalculator.Run(data,
            new ComparisonSide { Type = "period", Preset = "all" },
            new ComparisonSide { Type = "period", Preset = "30d" }, Now);
        var g = Assert.Single(result.Games);
        Assert.Equal(3, g.A.Matches);
        Assert.Equal(2, g.B.Matches);
        Assert.Equal(2.0, g.A.Kd);
        Assert.Equal(2.5, g.B.Kd);
        Assert.Equal("b", g.Deltas.Single(d => d.Key == "kd").Better);
    }

    [Fact]
    public void Streaks_And_Records_Are_Computed_From_Results()
    {
        var data = new[]
        {
            M("lol", "s", 12, 3, win: true, daysAgo: 6),
            M("lol", "s", 4, 8, win: false, daysAgo: 5),
            M("lol", "s", 9, 2, win: true, daysAgo: 4),
            M("lol", "s", 15, 1, win: true, daysAgo: 3),
            M("lol", "t", 2, 9, win: false, daysAgo: 2),
            M("lol", "t", 8, 4, win: false, daysAgo: 1)
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        var g = Assert.Single(result.Games);

        // Side A: W L W W -> current W2, best win streak 2, best loss streak 1.
        Assert.Equal("W", g.StreakA.CurrentType);
        Assert.Equal(2, g.StreakA.CurrentLength);
        Assert.Equal(2, g.StreakA.BestWinStreak);
        Assert.Equal(1, g.StreakA.BestLossStreak);
        // Side B: L L -> current L2.
        Assert.Equal("L", g.StreakB.CurrentType);
        Assert.Equal(2, g.StreakB.CurrentLength);
        Assert.Equal(2, g.StreakB.BestLossStreak);

        // Records use all matches of the game.
        Assert.Equal(15, g.Records.MostKills);
        Assert.Equal(15.0, g.Records.BestKd);
        Assert.Equal(2, g.Records.LongestWinStreak);
    }

    [Fact]
    public void Breakdown_Groups_By_Map_And_Agent_For_Both_Sides()
    {
        var data = new[]
        {
            M("valorant", "s", 20, 10, win: true, id: "m1", map: "Ascent", agent: "Jett"),
            M("valorant", "s", 10, 10, win: false, id: "m2", map: "Haven", agent: "Jett"),
            M("valorant", "t", 12, 12, win: false, id: "m3", map: "Ascent", agent: "Omen")
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        var g = Assert.Single(result.Games);

        var mapRows = g.Breakdown.Where(r => r.Dimension == "map").ToList();
        Assert.Equal(2, mapRows.Count);
        var ascent = mapRows.Single(r => r.Name == "Ascent");
        Assert.Equal(1, ascent.A.Matches);
        Assert.Equal(1, ascent.B.Matches);
        Assert.Equal(2.0, ascent.A.Kd);
        Assert.Equal(1.0, ascent.B.Kd);
        var haven = mapRows.Single(r => r.Name == "Haven");
        Assert.Equal(1, haven.A.Matches);
        Assert.Equal(0, haven.B.Matches);

        var agentRows = g.Breakdown.Where(r => r.Dimension == "agent").ToList();
        var jett = agentRows.Single(r => r.Name == "Jett");
        Assert.Equal(2, jett.A.Matches);
        Assert.Equal(1.5, jett.A.Kd); // 30 kills / 20 deaths
        Assert.Equal(0, jett.B.Matches);
    }

    [Fact]
    public void Trend_Contains_All_Metric_Series()
    {
        var data = new[]
        {
            M("cs2", "s", 20, 10, damage: 1500, win: true, daysAgo: 2),
            M("cs2", "s", 10, 5, damage: 900, win: false, daysAgo: 1),
            M("cs2", "t", 8, 8, damage: 700, win: false, daysAgo: 1)
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        var g = Assert.Single(result.Games);
        foreach (var key in new[] { "kills", "kd", "damage", "placement", "winRate" })
        {
            Assert.True(g.Trend.Metrics.ContainsKey(key), $"missing trend series {key}");
            Assert.Equal(2, g.Trend.Metrics[key].A.Count);
            Assert.Equal(2, g.Trend.Metrics[key].B.Count);
        }
        Assert.Equal(new double?[] { 20, 10 }, g.Trend.Metrics["kills"].A);
        Assert.Equal(new double?[] { 8, null }, g.Trend.Metrics["kills"].B);
        Assert.Equal(new double?[] { 2.0, 2.0 }, g.Trend.Metrics["kd"].A);
        Assert.Equal(new double?[] { 100, 0 }, g.Trend.Metrics["winRate"].A);
        Assert.Equal(2, g.Trend.Labels.Count);
        Assert.True(g.Trend.Metrics.ContainsKey("assists"));
        Assert.True(g.Trend.Metrics.ContainsKey("score"));
    }

    [Fact]
    public void Rich_Metrics_Include_Assists_Kda_Score_Totals_And_BestMatch()
    {
        var m = ComparisonCalculator.Compute(new[]
        {
            M("valorant", "s", 20, 10, damage: 2000, win: true, daysAgo: 2, map: "Ascent", agent: "Jett", assists: 5, score: 5000, durationSeconds: 1800),
            M("valorant", "s", 10, 10, damage: 1200, win: false, daysAgo: 1, map: "Bind", agent: "Raze", assists: 2, score: 3000, durationSeconds: 1500)
        });
        Assert.Equal(3.5, m.Assists);
        Assert.Equal(1.85, m.Kda); // (30 kills + 7 assists) / 20 deaths
        Assert.Equal(4000.0, m.Score);
        Assert.Equal(1650.0, m.DurationSeconds);
        Assert.Equal(30.0, m.TotalKills);
        Assert.Equal(20.0, m.TotalDeaths);
        Assert.Equal(7.0, m.TotalAssists);
        Assert.Equal(3200.0, m.TotalDamage);
        Assert.Equal(8000.0, m.TotalScore);
        Assert.Contains("Ascent", m.BestMatchLabel);
        Assert.Contains("Jett", m.BestMatchLabel);
        Assert.Contains("20/10/5", m.BestMatchLabel);
    }

    [Fact]
    public void Kda_IsNa_When_Assists_Missing()
    {
        var m = ComparisonCalculator.Compute(new[] { M("cs2", "s", 10, 5) });
        Assert.Null(m.Kda);
        Assert.Equal(2.0, m.Kd);
    }

    [Fact]
    public void Fortnite_Match_With_Deaths_Computes_Kd_And_Best_Match()
    {
        var m = ComparisonCalculator.Compute(new[]
        {
            M("fortnite", "s", 5, 1, damage: 1300, placement: 8, assists: 1, win: null)
        });
        Assert.Equal(5.0, m.Kd);
        Assert.Equal(6.0, m.Kda);
        Assert.Contains("#8", m.BestMatchLabel);
        Assert.Contains("5/1/1", m.BestMatchLabel);
    }

    [Fact]
    public void Extras_Compute_Valorant_Ratios_Averages_And_Directions()
    {
        var data = new[]
        {
            M("valorant", "s", 20, 10, damage: 3000, score: 4000, durationSeconds: 1800, extra: new()
            {
                ["headshots"] = 10, ["bodyshots"] = 30, ["legshots"] = 10,
                ["damageTaken"] = 2000, ["roundsWon"] = 13, ["roundsLost"] = 7
            }),
            M("valorant", "t", 10, 10, damage: 1500, score: 2500, durationSeconds: 1500, extra: new()
            {
                ["headshots"] = 5, ["bodyshots"] = 30, ["legshots"] = 5,
                ["damageTaken"] = 2500, ["roundsWon"] = 8, ["roundsLost"] = 12
            })
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        var g = Assert.Single(result.Games);

        var hsPct = g.Extras.Single(e => e.Key == "hsPct");
        Assert.Equal(20.0, hsPct.A);
        Assert.Equal(12.5, hsPct.B);
        Assert.Equal("a", hsPct.Better);
        Assert.Equal(10.0, g.Extras.Single(e => e.Key == "headshots").A);
        var adr = g.Extras.Single(e => e.Key == "adr");
        Assert.Equal(150.0, adr.A); // 3000 damage / 20 rounds
        Assert.Equal(75.0, adr.B);  // 1500 damage / 20 rounds
        Assert.Equal("a", adr.Better);
        Assert.Equal(200.0, g.Extras.Single(e => e.Key == "acs").A); // 4000 score / 20 rounds
        Assert.Equal(1.0, g.Extras.Single(e => e.Key == "kpr").A);
        var taken = g.Extras.Single(e => e.Key == "damageTaken");
        Assert.Equal(-500.0, taken.Delta);
        Assert.Equal("a", taken.Better); // fewer damage taken is better
    }

    [Fact]
    public void Extras_Compute_GameSpecific_Stats_For_All_Games()
    {
        var data = new[]
        {
            M("lol", "s", 9, 4, durationSeconds: 1800, extra: new() { ["cs"] = 180, ["wards"] = 12, ["level"] = 14 }),
            M("lol", "t", 3, 6, durationSeconds: 1200, extra: new() { ["cs"] = 140, ["wards"] = 8 }),
            M("dota2", "s", 12, 5, durationSeconds: 2194, extra: new()
            {
                ["gpm"] = 560, ["xpm"] = 690, ["lastHits"] = 260, ["denies"] = 14, ["heroLevel"] = 25, ["netWorth"] = 12800
            }),
            M("rocketleague", "s", 2, null, extra: new() { ["saves"] = 3, ["shots"] = 5, ["demos"] = 1, ["mvps"] = 1 }),
            M("rocketleague", "t", 1, null, extra: new() { ["saves"] = 1, ["shots"] = 4, ["demos"] = 0 }),
            M("pubg", "s", 6, 1, placement: 3, extra: new()
            {
                ["headshotKills"] = 2, ["killPlace"] = 3, ["dbnos"] = 3, ["distance"] = 7500.7, ["timeSurvived"] = 1760
            }),
            M("pubg", "t", 2, 1, placement: 10, extra: new()
            {
                ["headshotKills"] = 0, ["killPlace"] = 8, ["dbnos"] = 1, ["distance"] = 2000, ["timeSurvived"] = 600
            }),
            M("fortnite", "s", 4, 1, extra: new() { ["accuracy"] = 31.5, ["players"] = 100 }),
            M("fortnite", "t", 2, 1, extra: new() { ["accuracy"] = 20, ["players"] = 98 })
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);

        var lol = result.Games.Single(g => g.Game == "lol");
        Assert.Equal(6.0, lol.Extras.Single(e => e.Key == "csMin").A); // 180 CS / 30 min
        Assert.Equal(7.0, lol.Extras.Single(e => e.Key == "csMin").B); // 140 CS / 20 min
        Assert.Equal("b", lol.Extras.Single(e => e.Key == "csMin").Better);
        Assert.Equal(12.0, lol.Extras.Single(e => e.Key == "wards").A);

        var dota = result.Games.Single(g => g.Game == "dota2");
        Assert.Equal(560.0, dota.Extras.Single(e => e.Key == "gpm").A);
        Assert.Equal(690.0, dota.Extras.Single(e => e.Key == "xpm").A);
        Assert.Equal(260.0, dota.Extras.Single(e => e.Key == "lastHits").A);
        Assert.Equal(14.0, dota.Extras.Single(e => e.Key == "denies").A);
        Assert.Equal(25.0, dota.Extras.Single(e => e.Key == "heroLevel").A);
        Assert.Equal(12800.0, dota.Extras.Single(e => e.Key == "netWorth").A);

        var rl = result.Games.Single(g => g.Game == "rocketleague");
        Assert.Equal(40.0, rl.Extras.Single(e => e.Key == "shotPct").A); // 2 goals / 5 shots
        Assert.Equal(25.0, rl.Extras.Single(e => e.Key == "shotPct").B); // 1 goal / 4 shots
        Assert.Equal("a", rl.Extras.Single(e => e.Key == "shotPct").Better);
        Assert.Equal(3.0, rl.Extras.Single(e => e.Key == "saves").A);

        var pubg = result.Games.Single(g => g.Game == "pubg");
        Assert.Equal(33.33, pubg.Extras.Single(e => e.Key == "hsKillPct").A); // 2 headshot kills / 6 kills
        var killPlace = pubg.Extras.Single(e => e.Key == "killPlace");
        Assert.Equal("a", killPlace.Better); // lower kill place is better
        Assert.Equal(7500.7, pubg.Extras.Single(e => e.Key == "distance").A);
        Assert.Equal(1760.0, pubg.Extras.Single(e => e.Key == "timeSurvived").A);

        var fn = result.Games.Single(g => g.Game == "fortnite");
        Assert.Equal(31.5, fn.Extras.Single(e => e.Key == "accuracy").A);
        Assert.Equal(100.0, fn.Extras.Single(e => e.Key == "players").A);
    }

    [Fact]
    public void Extras_Keep_Game_Meaningful_Stats_For_Cs2()
    {
        var data = new[]
        {
            M("cs2", "s", 21, 12, damage: 1800, score: 1850, extra: new() { ["mvps"] = 4, ["rounds"] = 22 }),
            M("cs2", "t", 15, 14, damage: 1700, score: 1600, extra: new() { ["mvps"] = 2, ["rounds"] = 24 })
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        var g = Assert.Single(result.Games);
        Assert.Equal(4.0, g.Extras.Single(e => e.Key == "mvps").A);
        var kpr = g.Extras.Single(e => e.Key == "kpr");
        Assert.Equal(0.95, kpr.A!.Value, 2); // 21 kills / 22 rounds
        Assert.Equal("a", kpr.Better);
        Assert.DoesNotContain(g.Extras, e => e.Key == "acs" || e.Key == "adr");
    }

    [Fact]
    public void Match_Lists_Overall_And_New_Deltas_Are_Built()
    {
        var data = new[]
        {
            M("valorant", "s", 20, 10, damage: 2000, win: true, daysAgo: 3, id: "m1", map: "Ascent", agent: "Jett", assists: 5, score: 5000),
            M("valorant", "s", 12, 11, damage: 1500, win: false, daysAgo: 2, id: "m2", map: "Bind", agent: "Raze", assists: 3, score: 3500),
            M("cs2", "s", 18, 9, damage: null, win: true, daysAgo: 1, id: "m3", map: "Mirage", assists: 4),
            M("valorant", "t", 10, 12, damage: 1300, win: false, daysAgo: 1, id: "m4", map: "Haven", agent: "Omen", assists: 1, score: 2800)
        };
        var result = ComparisonCalculator.Run(data, Session("s"), Session("t"), Now);
        Assert.Equal(3, result.OverallA.Matches);
        Assert.Equal(1, result.OverallB.Matches);
        Assert.Equal(2, result.OverallA.Wins);
        Assert.Equal(1, result.OverallA.Losses);
        Assert.Equal(50.0, result.OverallA.TotalKills);
        Assert.Equal(30.0, result.OverallA.TotalDeaths);
        Assert.Equal(12.0, result.OverallA.TotalAssists);
        Assert.Equal(1.67, result.OverallA.Kd);
        Assert.Equal(2.07, result.OverallA.Kda);

        var valorant = result.Games.Single(g => g.Game == "valorant");
        Assert.Equal(new[] { "m1", "m2" }, valorant.MatchesA.Select(m => m.Id).ToArray());
        Assert.Equal(20, valorant.MatchesA[0].Kills);
        Assert.Equal(5, valorant.MatchesA[0].Assists);
        Assert.Equal(5000, valorant.MatchesA[0].Score);
        Assert.Equal("Ascent", valorant.MatchesA[0].Map);
        var m4 = Assert.Single(valorant.MatchesB);
        Assert.Equal("m4", m4.Id);
        Assert.Equal(10, m4.Kills);
        Assert.Equal(12, m4.Deaths);

        Assert.Contains(valorant.Deltas, d => d.Key == "kda" && d.A == 1.9 && d.B == 0.92);
        Assert.Contains(valorant.Deltas, d => d.Key == "assists" && d.A == 4 && d.B == 1);
        Assert.Contains(valorant.Deltas, d => d.Key == "score" && d.A == 4250 && d.B == 2800);
    }
}
