using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ComparisonTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private static ComparisonInputMatch M(string game, string? session, double? kills, double? deaths, double? damage = null, double? placement = null, bool? win = null, int daysAgo = 1) => new()
    {
        Game = game,
        SessionId = session,
        StartedAtUtc = Now.AddDays(-daysAgo),
        Kills = kills,
        Deaths = deaths,
        Damage = damage,
        Placement = placement,
        Win = win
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
}
