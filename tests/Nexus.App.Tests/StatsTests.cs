using Nexus.App.Models;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class StatsTests
{
    private static TrackedMatch M(string game, string at, int? k = null, int? d = null, int? a = null, int? dmg = null, int? place = null, bool? win = null, int? dur = null) =>
        new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Game = game,
            ExternalId = Guid.NewGuid().ToString("N"),
            StartedAtUtc = at,
            Kills = k,
            Deaths = d,
            Assists = a,
            Damage = dmg,
            Placement = place,
            Win = win,
            DurationSeconds = dur
        };

    [Fact]
    public void Empty_List_Returns_Zero_And_Null_Stats()
    {
        var s = GameStatsCalculator.Compute("cs2", Array.Empty<TrackedMatch>());
        Assert.Equal(0, s.Matches);
        Assert.Null(s.WinRate);
        Assert.Null(s.Kd);
        Assert.Null(s.AvgKills);
        Assert.Null(s.AvgDamage);
        Assert.Null(s.BestMatch);
        Assert.Empty(s.Trend);
        Assert.True(s.ProvidesDeaths);
        Assert.False(s.ProvidesDamage);
        Assert.False(s.ProvidesPlacement);
        Assert.True(s.ProvidesWin);
    }

    [Fact]
    public void Cs2_No_Damage_No_Placement_But_Win_And_Kd()
    {
        var list = new List<TrackedMatch>
        {
            M("cs2", "2026-12-29T10:00:00Z", k: 21, d: 12, a: 4, win: true, dur: 2100),
            M("cs2", "2026-12-30T10:00:00Z", k: 15, d: 14, a: 6, win: false, dur: 1900)
        };
        var s = GameStatsCalculator.Compute("cs2", list);
        Assert.Equal(2, s.Matches);
        Assert.Equal(1, s.Wins);
        Assert.Equal(1, s.Losses);
        Assert.Equal(50.0, s.WinRate);
        Assert.Null(s.AvgDamage);
        Assert.Null(s.AvgPlacement);
        Assert.Null(s.BestPlacement);
        Assert.Equal(36, s.TotalKills);
        Assert.Equal(36.0 / 26.0, s.Kd!.Value, 2);
        Assert.Equal(18.0, s.AvgKills);
        Assert.Equal(2000.0, s.AvgDurationSeconds);
        Assert.NotNull(s.BestMatch);
        Assert.Equal(21, s.BestMatch!.Kills);
        Assert.Equal(new double?[] { 21, 15 }, s.Trend.Select(t => t.Value).ToArray());
    }

    [Fact]
    public void Pubg_Deaths_Are_Derived_From_Placement_When_Missing()
    {
        var list = new List<TrackedMatch>
        {
            M("pubg", "2026-12-29T10:00:00Z", k: 6, d: null, a: 2, dmg: 746, place: 3, win: false, dur: 1812),
            M("pubg", "2026-12-30T10:00:00Z", k: 9, d: null, a: 1, dmg: 1200, place: 1, win: true, dur: 1700)
        };
        var s = GameStatsCalculator.Compute("pubg", list);
        Assert.Equal(2, s.Matches);
        Assert.Equal(15.0, s.Kd); // 15 kills / 1 death (the win has zero deaths)
        Assert.Equal(0.5, s.AvgDeaths);
        Assert.Equal(7.5, s.AvgKills);
        Assert.Equal(973.0, s.AvgDamage);
        Assert.Equal(2.0, s.AvgPlacement);
        Assert.Equal(1, s.BestPlacement);
        Assert.Equal(50.0, s.WinRate);
        Assert.True(s.ProvidesDeaths);
        Assert.True(s.ProvidesPlacement);
        Assert.Contains("PUBG", s.BestMatchLabel);
        Assert.Contains("#1", s.BestMatchLabel);
        Assert.Equal(1, s.BestMatch!.Placement);
    }

    [Fact]
    public void Fortnite_Deaths_Are_Derived_From_Placement_When_Missing()
    {
        var list = new List<TrackedMatch>
        {
            M("fortnite", "2026-12-30T10:00:00Z", k: 4, d: null, a: 1, dmg: 812, place: 5, win: false, dur: 900),
            M("fortnite", "2026-12-30T11:00:00Z", k: 8, d: null, a: 2, dmg: 1500, place: 1, win: true, dur: 1200)
        };
        var s = GameStatsCalculator.Compute("fortnite", list);
        Assert.Equal(12.0, s.Kd); // 12 kills / 1 death: the loss is one death, the win has zero
        Assert.Equal(0.5, s.AvgDeaths);
        Assert.Equal(1, s.BestPlacement);
        Assert.Equal(1, s.Wins);
        Assert.Equal(1, s.Losses);
        Assert.Equal(50.0, s.WinRate);
        Assert.Equal(6.0, s.AvgKills);
        Assert.Equal(1156.0, s.AvgDamage);
        Assert.Equal(1.5, s.AvgAssists);
        Assert.Equal(1050.0, s.AvgDurationSeconds);
        Assert.Equal(1, GameStatsCalculator.ResolveDeaths("fortnite", null, 5));
        Assert.Equal(0, GameStatsCalculator.ResolveDeaths("fortnite", null, 1));
        Assert.Equal(7, GameStatsCalculator.ResolveDeaths("fortnite", 7, 5));
        Assert.Equal(1, GameStatsCalculator.ResolveDeaths("pubg", null, 5));
        Assert.Equal(0, GameStatsCalculator.ResolveDeaths("pubg", null, 1));
        Assert.Null(GameStatsCalculator.ResolveDeaths("cs2", null, null));
    }

    [Fact]
    public void Kd_Uses_Only_Matches_With_Deaths_And_Is_Null_If_Total_Deaths_Is_Zero()
    {
        var perfect = new List<TrackedMatch> { M("valorant", "2026-12-30T10:00:00Z", k: 10, d: 0, win: true) };
        Assert.Null(GameStatsCalculator.Compute("valorant", perfect).Kd);

        var mixed = new List<TrackedMatch>
        {
            M("valorant", "2026-12-30T10:00:00Z", k: 10, d: 0, win: true),
            M("valorant", "2026-12-30T11:00:00Z", k: 5, d: 5, win: false)
        };
        Assert.Equal(3.0, GameStatsCalculator.Compute("valorant", mixed).Kd);
    }

    [Fact]
    public void WinRate_Uses_Only_Decided_Matches()
    {
        var list = new List<TrackedMatch>
        {
            M("lol", "2026-12-29T10:00:00Z", k: 9, d: 4, a: 7, win: true, dur: 1890),
            M("lol", "2026-12-30T10:00:00Z", k: 3, d: 8, a: 2, win: false, dur: 1500),
            M("lol", "2026-12-30T11:00:00Z", k: 5, d: 5, a: 5, win: null, dur: 1400)
        };
        var s = GameStatsCalculator.Compute("lol", list);
        Assert.Equal(3, s.Matches);
        Assert.Equal(1, s.Wins);
        Assert.Equal(1, s.Losses);
        Assert.Equal(2, s.Decided);
        Assert.Equal(50.0, s.WinRate);
        Assert.Null(s.AvgDamage);
    }

    [Fact]
    public void Dota_Uses_HeroDamage_When_Present()
    {
        var list = new List<TrackedMatch> { M("dota2", "2026-12-30T10:00:00Z", k: 12, d: 5, a: 18, dmg: 32450, win: true, dur: 2194) };
        var s = GameStatsCalculator.Compute("dota2", list);
        Assert.Equal(32450.0, s.AvgDamage);
        Assert.True(s.ProvidesDamage);
        Assert.False(s.ProvidesPlacement);
        Assert.Equal(1, s.Wins);
    }

    [Fact]
    public void Trend_Keeps_Only_Last_N_Points_And_Nulls_Missing_Values()
    {
        var list = new List<TrackedMatch>();
        for (int i = 0; i < 16; i++)
        {
            list.Add(M("valorant", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc).AddHours(i).ToString("O"),
                k: i % 2 == 0 ? i : null, d: 5, win: i % 2 == 0));
        }
        var s = GameStatsCalculator.Compute("valorant", list, trendPoints: 12);
        Assert.Equal(12, s.Trend.Count);
        Assert.Contains(s.Trend, t => t.Value == null);
        // Last match (i = 15) has no kills value: it must stay null (shown as N/A), never a guess.
        Assert.Null(s.Trend.Last().Value);
        Assert.Equal(14, s.Trend[10].Value);
    }

    [Fact]
    public void Combined_Summary_Uses_Union_Of_Capabilities()
    {
        var list = new List<TrackedMatch>
        {
            M("cs2", "2026-12-29T10:00:00Z", k: 10, d: 8, win: true),
            M("pubg", "2026-12-30T10:00:00Z", k: 3, d: null, dmg: 400, place: 7, win: false)
        };
        var all = GameStatsCalculator.Compute(string.Empty, list);
        Assert.Equal(2, all.Matches);
        Assert.True(all.ProvidesDeaths);
        Assert.True(all.ProvidesDamage);
        Assert.True(all.ProvidesPlacement);
        Assert.Equal(1, all.Wins);
        Assert.Equal(1, all.Losses);
    }

    [Fact]
    public void Describe_Shows_Available_Values_Only()
    {
        var m = new TrackedMatch { Game = "valorant", Agent = "Jett", Map = "Ascent", Kills = 24, Deaths = 12, Assists = 5, Win = true };
        var text = GameStatsCalculator.Describe(m);
        Assert.Contains("Valorant", text);
        Assert.Contains("Jett", text);
        Assert.Contains("Win", text);
        Assert.Contains("24 K", text);
        Assert.DoesNotContain("N/A", text);

        var unknown = new TrackedMatch { Game = "cs2", Map = "de_mirage" };
        Assert.DoesNotContain("N/A", GameStatsCalculator.Describe(unknown));
    }
}
