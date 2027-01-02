using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class CareerTests : IDisposable
{
    private readonly string _dir;

    public CareerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-career-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord Session(string id, string? tournamentId, string game) => new()
    {
        Id = id,
        Name = id,
        Mode = "Competitive",
        TournamentId = tournamentId,
        StartedAtUtc = DateTime.UtcNow.ToString("O"),
        Status = "completed",
        ArchivePath = "",
        Notes = "",
        Game = game,
        Source = "manual"
    };

    [Fact]
    public void Tournament_Points_Count_Tracked_Matches_And_Wins_Across_Games()
    {
        var db = new DatabaseService(_dir);
        var tournaments = new TournamentService(db);
        var store = new TrackingRepository(db);
        var t = tournaments.Save(new TournamentRecord
        {
            Name = "Mixed Cup",
            Format = "Online",
            Status = "active",
            Scoring = new TournamentScoringConfig
            {
                PointsPerElimination = 1,
                MaxGames = 10,
                PlacementThresholds = new List<PlacementPointRule> { new() { Placement = 1, Points = 5 } }
            }
        });
        db.InsertSession(Session("s-val", t.Id, "valorant"));
        db.InsertSession(Session("s-cs", t.Id, "cs2"));

        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-1", Game = "valorant", ExternalId = "v1", SessionId = "s-val", Kills = 20, Deaths = 8, Win = true, StartedAtUtc = "2027-01-01T10:00:00Z" });
        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-2", Game = "valorant", ExternalId = "v2", SessionId = "s-val", Kills = 10, Deaths = 9, Win = false, StartedAtUtc = "2027-01-01T11:00:00Z" });

        // An archived replay and its tracked copy in the same session must count only once.
        db.InsertMatch(new MatchRecord
        {
            Id = "m-arch",
            SessionId = "s-cs",
            GameNumber = 1,
            Label = "Game 1",
            OriginalFileName = "replay.replay",
            FileHash = "dup-1",
            RecordedAtUtc = "2027-01-01T12:00:00Z",
            Placement = 1,
            Eliminations = 8,
            Deaths = 1
        });
        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-dup", Game = "cs2", ExternalId = "dup-1", SessionId = "s-cs", Kills = 8, Deaths = 1, Win = true, Placement = 1, StartedAtUtc = "2027-01-01T12:00:00Z" });

        var stats = tournaments.GetWithStats(t.Id)!;
        Assert.Equal(2, stats.SessionCount);
        Assert.Equal(3, stats.MatchCount);
        Assert.Equal(38, stats.TotalElims);
        Assert.Equal(2, stats.Wins);
        // 20+5 (win), 10 (loss), 8+5 (archived win) = 48. The duplicate tracked row adds nothing.
        Assert.Equal(48.0, stats.TotalPoints);
        Assert.Equal(16.0, stats.AvgPoints);
        // Two tracked wins count as placement #1, plus the archived win: (1 + 1 + 1) / 3.
        Assert.Equal(1.0, stats.AvgPlacement);
    }

    [Fact]
    public void TrackedMatch_Favorite_And_Session_Move_Persist()
    {
        var db = new DatabaseService(_dir);
        var store = new TrackingRepository(db);
        db.InsertSession(Session("s1", null, "valorant"));
        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-1", Game = "valorant", ExternalId = "e1", SessionId = "s1", Kills = 12, Deaths = 4, Win = true, StartedAtUtc = DateTime.UtcNow.ToString("O") });

        var inserted = store.GetTrackedMatchById("tm-1")!;
        Assert.False(inserted.IsFavorite);

        inserted.IsFavorite = true;
        store.UpdateTrackedMatch(inserted);
        var favorite = store.GetTrackedMatchById("tm-1")!;
        Assert.True(favorite.IsFavorite);
        Assert.Equal("s1", favorite.SessionId);

        favorite.SessionId = null;
        favorite.IsFavorite = false;
        store.UpdateTrackedMatch(favorite);
        var moved = store.GetTrackedMatchById("tm-1")!;
        Assert.Null(moved.SessionId);
        Assert.False(moved.IsFavorite);
    }

    [Fact]
    public void Career_Computes_Records_Streaks_Goals_And_Achievements()
    {
        var db = new DatabaseService(_dir);
        var store = new TrackingRepository(db);
        var service = new CareerService(db, store);

        var today = DateTime.UtcNow.Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        string Iso(DateTime dt) => dt.ToUniversalTime().ToString("O");

        // Archived replay from another game (no tracked row): counts for wins, games and K/D.
        db.InsertSession(Session("s-arch", null, "cs2"));
        db.InsertMatch(new MatchRecord
        {
            Id = "m-arch",
            SessionId = "s-arch",
            GameNumber = 1,
            Label = "Game 1",
            OriginalFileName = "replay.replay",
            FileHash = "arch-unique-1",
            RecordedAtUtc = Iso(weekStart.AddDays(-3)),
            Placement = 1,
            Eliminations = 6,
            Deaths = 4,
            Assists = 1
        });

        // Historical win, then current-week events in a fixed order:
        // W (historic) -> W (archived) -> W (lol) -> L (val) -> W (val) -> W (val).
        store.InsertTrackedMatch(new TrackedMatch { Id = "t-hist", Game = "valorant", ExternalId = "h1", Kills = 8, Deaths = 4, Win = true, StartedAtUtc = Iso(weekStart.AddDays(-5)) });
        store.InsertTrackedMatch(new TrackedMatch { Id = "t-lol", Game = "lol", ExternalId = "l1", Kills = 5, Deaths = 5, Win = true, StartedAtUtc = Iso(weekStart.AddHours(1)) });
        store.InsertTrackedMatch(new TrackedMatch { Id = "t-loss", Game = "valorant", ExternalId = "v1", Kills = 10, Deaths = 10, Win = false, StartedAtUtc = Iso(weekStart.AddHours(2)) });
        store.InsertTrackedMatch(new TrackedMatch { Id = "t-win1", Game = "valorant", ExternalId = "v2", Kills = 15, Deaths = 5, Win = true, StartedAtUtc = Iso(weekStart.AddHours(3)) });
        store.InsertTrackedMatch(new TrackedMatch { Id = "t-best", Game = "valorant", ExternalId = "v3", Kills = 20, Deaths = 10, Win = true, StartedAtUtc = Iso(weekStart.AddHours(4)) });

        var career = service.GetCareer(new AppSettings { WeeklyMatchGoal = 10, WeeklyWinGoal = 5 });

        Assert.Equal(6, career.TotalMatches);
        Assert.Equal(5, career.Wins);
        Assert.Equal(1, career.Losses);
        Assert.Equal(6, career.Decided);
        Assert.Equal(83.3, career.WinRate);
        Assert.Equal(64, career.TotalElims); // 6 + 8 + 5 + 10 + 15 + 20
        Assert.Equal(3, career.BestWinStreak);
        Assert.Equal(2, career.CurrentStreak);
        Assert.Equal(4, career.WeekMatches);
        Assert.Equal(3, career.WeekWins);
        Assert.Equal(10, career.WeeklyMatchGoal);
        Assert.Equal(5, career.WeeklyWinGoal);
        Assert.Equal(3, career.ActiveDays);
        Assert.Equal(4, career.BestDayMatches);
        Assert.Equal(weekStart.ToString("yyyy-MM-dd"), career.BestDayDate);

        Assert.Equal("valorant", career.TopGame);
        Assert.Equal(3, career.Games.Count);
        Assert.Contains(career.Games, g => g.Game == "cs2" && g.Matches == 1 && g.WinRate == 100);
        Assert.Equal("20", career.MostElims!.Value);
        Assert.Equal("valorant", career.MostElims.Game);
        Assert.Equal("3.00", career.BestKd!.Value);

        Assert.Equal(CareerService.ActivityDayCount, career.Activity.Count);
        Assert.Equal(today.ToString("yyyy-MM-dd"), career.Activity[^1].Date);
        Assert.Equal(4, career.Activity.Single(d => d.Date == weekStart.ToString("yyyy-MM-dd")).Matches);
        Assert.Equal(1, career.Activity.Single(d => d.Date == weekStart.AddDays(-3).ToString("yyyy-MM-dd")).Matches);
        Assert.All(career.Activity, d => Assert.InRange(d.Matches, 0, 4));

        Assert.True(career.Achievements.Single(a => a.Id == "first_match").Unlocked);
        Assert.True(career.Achievements.Single(a => a.Id == "streak_3").Unlocked);
        Assert.True(career.Achievements.Single(a => a.Id == "three_games").Unlocked);
        var streak5 = career.Achievements.Single(a => a.Id == "streak_5");
        Assert.False(streak5.Unlocked);
        Assert.Equal(3, streak5.Progress);
        Assert.Equal(5, streak5.Target);
        Assert.Equal(career.Achievements.Count, career.Achievements.Count(a => a.Unlocked) + career.Achievements.Count(a => !a.Unlocked));
        Assert.Equal(career.Achievements.Count, career.Achievements.Select(a => a.Id).Distinct().Count());
    }
}
