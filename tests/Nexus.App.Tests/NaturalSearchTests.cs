using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class NaturalSearchTests : IDisposable
{
    private readonly string _dir;
    private static readonly DateTime Now = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    public NaturalSearchTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-natural-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord Session(string id, string name, string game, string started) => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked",
        StartedAtUtc = started,
        EndedAtUtc = started,
        Status = "completed",
        ArchivePath = string.Empty,
        Notes = string.Empty,
        Game = game,
        Source = "manual"
    };

    private static MatchRecord Match(string id, string sessionId, string label, string recorded, int placement, string dropSpot = "Ascent") => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = label,
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\demos\replay.replay",
        ArchivedFilePath = string.Empty,
        FileHash = "hash-" + id,
        FileSizeBytes = 100,
        RecordedAtUtc = recorded,
        DurationSeconds = 600,
        Mode = "Ranked",
        Placement = placement,
        Eliminations = placement == 1 ? 12 : 4,
        Deaths = 2,
        DropSpot = dropSpot,
        CreatedAtUtc = recorded
    };

    private static ClipRecord Clip(string id, string fileName, string folder, string when, string? matchId = null, bool favorite = false) => new()
    {
        Id = id,
        FileName = fileName,
        FilePath = Path.Combine(Path.GetTempPath(), "nexus-natural-clip-" + id + ".mp4"),
        FolderGroup = folder,
        SourceRoot = Path.GetTempPath(),
        FileSizeBytes = 100,
        CreatedAtUtc = when,
        ModifiedAtUtc = when,
        RecordedAtUtc = when,
        DurationSeconds = 20,
        MatchId = matchId,
        IsFavorite = favorite,
        Tags = string.Empty,
        Notes = string.Empty
    };

    private (DatabaseService Db, GlobalSearchService Search) Seed()
    {
        var db = new DatabaseService(_dir);
        _ = new SettingsService(db);

        db.InsertSession(Session("sF", "Fortnite Night", "fortnite", "2026-12-30T09:00:00.0000000Z"));
        db.InsertSession(Session("sOld", "Fortnite Old", "fortnite", "2026-12-10T09:00:00.0000000Z"));
        db.InsertSession(Session("sV", "Valorant Night", "valorant", "2026-12-31T09:00:00.0000000Z"));

        db.InsertMatch(Match("mWin", "sF", "Game 1", "2026-12-30T10:00:00.0000000Z", 1));
        db.InsertMatch(Match("mWinNoClip", "sF", "Game 2", "2026-12-30T10:30:00.0000000Z", 1));
        db.InsertMatch(Match("mLoss", "sF", "Game 3", "2026-12-30T11:00:00.0000000Z", 5));
        db.InsertMatch(Match("mOldWin", "sOld", "Game 1", "2026-12-10T10:00:00.0000000Z", 1));
        db.InsertMatch(Match("mVWin", "sV", "Valorant Win", "2026-12-22T10:00:00.0000000Z", 1, "Bind"));
        db.InsertMatch(Match("mVLossRecent", "sV", "Valorant Recent Loss", "2026-12-30T10:00:00.0000000Z", 4, "Haven"));
        db.InsertMatch(Match("mVLossLastWeek", "sV", "Valorant Last Week Loss", "2026-12-22T12:00:00.0000000Z", 3, "Lotus"));

        db.UpsertClip(Clip("cWin", "fortnite-win.mp4", "Fortnite", "2026-12-30T10:01:00.0000000Z", "mWin"));
        db.UpsertClip(Clip("cLoss", "fortnite-loss.mp4", "Fortnite", "2026-12-30T11:01:00.0000000Z", "mLoss"));
        db.UpsertClip(Clip("cOld", "fortnite-old.mp4", "Fortnite", "2026-12-10T10:01:00.0000000Z", "mOldWin"));
        db.UpsertClip(Clip("cValorant", "valorant-clip.mp4", "Valorant", "2026-12-22T10:05:00.0000000Z", "mVWin", favorite: true));

        var repo = new TrackingRepository(db);
        repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tmWin", Game = "fortnite", ExternalId = "ext-fn-win", SessionId = "sF",
            Mode = "Ranked", Map = "Tilted", Kills = 10, Deaths = 1, Placement = 1, Win = true,
            StartedAtUtc = "2026-12-30T10:40:00.0000000Z", Label = "Tracked Fortnite Win",
            CreatedAtUtc = "2026-12-30T10:50:00.0000000Z"
        });
        db.UpsertClip(new ClipRecord
        {
            Id = "cTracked", FileName = "fortnite-tracked.mp4", FilePath = Path.Combine(Path.GetTempPath(), "nexus-natural-clip-cTracked.mp4"),
            FolderGroup = "Fortnite", SourceRoot = Path.GetTempPath(), FileSizeBytes = 100,
            CreatedAtUtc = "2026-12-30T10:45:00.0000000Z", ModifiedAtUtc = "2026-12-30T10:45:00.0000000Z",
            TrackedMatchId = "tmWin"
        });
        return (db, new GlobalSearchService(db));
    }

    [Fact]
    public void Natural_Query_Parses_Game_Wins_With_Clips_And_Time_Window()
    {
        var (_, search) = Seed();
        var res = search.Query(new SearchRequest { Query = "Fortnite wins with clips this week" }, Now);

        Assert.Equal("fortnite", res.Filters.Game);
        Assert.Equal("win", res.Filters.Result);
        Assert.True(res.Filters.HasClips);
        Assert.False(res.Filters.ClipsOnly);
        Assert.Equal(string.Empty, res.Filters.Query);
        Assert.Equal(Now.AddDays(-7).ToString("O"), res.Filters.FromUtc);
        Assert.Equal(Now.ToString("O"), res.Filters.ToUtc);
        Assert.Contains("Fortnite", res.Interpreted);
        Assert.Contains("Wins", res.Interpreted);
        Assert.Contains("With clips", res.Interpreted);
        Assert.Contains("This week", res.Interpreted);

        // Only the recent Fortnite win with a linked clip is returned; matches without clips and old matches are left out.
        Assert.Single(res.Matches, m => m.Id == "mWin");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mWinNoClip");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mLoss");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mOldWin");
        Assert.Contains(res.Clips, c => c.Id == "cWin");
        Assert.Contains(res.Clips, c => c.Id == "cTracked");
        Assert.DoesNotContain(res.Clips, c => c.Id == "cLoss");
        Assert.DoesNotContain(res.Clips, c => c.Id == "cOld");
        Assert.Single(res.Tracked, t => t.Id == "tmWin");
        Assert.Equal(0, res.Counts.Sessions);
        Assert.Equal(0, res.Counts.Tournaments);
        Assert.Equal(0, res.Counts.Notes);
    }

    [Fact]
    public void With_Clips_Keeps_Sessions_And_Matches_That_Have_A_Clip()
    {
        var (_, search) = Seed();
        var res = search.Query(new SearchRequest { Query = "Fortnite with clips this week" }, Now);

        Assert.True(res.Filters.HasClips);
        Assert.False(res.Filters.ClipsOnly);
        Assert.Equal(string.Empty, res.Filters.Result);
        Assert.Single(res.Sessions, s => s.Id == "sF");
        Assert.Single(res.Matches, m => m.Id == "mWin");
        Assert.Single(res.Matches, m => m.Id == "mLoss");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mWinNoClip");
        Assert.Contains(res.Clips, c => c.Id == "cWin");
    }

    [Fact]
    public void Natural_Losses_Last_Week_Uses_Last_Seven_Day_Window()
    {
        var (_, search) = Seed();
        var res = search.Query(new SearchRequest { Query = "valorant losses last week" }, Now);

        Assert.Equal("valorant", res.Filters.Game);
        Assert.Equal("loss", res.Filters.Result);
        Assert.False(res.Filters.HasClips);
        Assert.Equal(Now.AddDays(-14).ToString("O"), res.Filters.FromUtc);
        Assert.Equal(Now.AddDays(-7).ToString("O"), res.Filters.ToUtc);
        Assert.Contains("Losses", res.Interpreted);
        Assert.Contains("Last week", res.Interpreted);
        Assert.Single(res.Matches, m => m.Id == "mVLossLastWeek");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mVLossRecent");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mVWin");
    }

    [Fact]
    public void Explicit_Filters_Override_Words_In_The_Query()
    {
        var (_, search) = Seed();
        var res = search.Query(new SearchRequest
        {
            Query = "Fortnite wins with clips this week",
            Game = "valorant",
            Result = "loss",
            FromUtc = "2026-12-01T00:00:00.0000000Z",
            ToUtc = "2026-12-31T23:59:59.0000000Z"
        }, Now);

        Assert.Equal("valorant", res.Filters.Game);
        Assert.Equal("loss", res.Filters.Result);
        Assert.Equal("2026-12-01T00:00:00.0000000Z", res.Filters.FromUtc);
        Assert.Equal("2026-12-31T23:59:59.0000000Z", res.Filters.ToUtc);
        // Clip intent still comes from the words because no clip checkbox exists.
        Assert.True(res.Filters.HasClips);
        Assert.Equal(string.Empty, res.Filters.Query);
        Assert.DoesNotContain(res.Matches, m => m.Id == "mWin");
        Assert.DoesNotContain(res.Matches, m => m.Id == "mVLossRecent"); // no clip linked
    }

    [Fact]
    public void Game_Clips_Search_Shows_Only_That_Games_Clips()
    {
        var (_, search) = Seed();
        var res = search.Query(new SearchRequest { Query = "Fortnite clips" }, Now);

        Assert.Equal("fortnite", res.Filters.Game);
        Assert.True(res.Filters.ClipsOnly);
        Assert.True(res.Filters.HasClips);
        Assert.Equal(0, res.Counts.Sessions);
        Assert.Equal(0, res.Counts.Matches);
        Assert.Equal(0, res.Counts.Tracked);
        Assert.Equal(0, res.Counts.Tournaments);
        Assert.Equal(0, res.Counts.Notes);
        Assert.Contains(res.Clips, c => c.Id == "cWin");
        Assert.Contains(res.Clips, c => c.Id == "cLoss");
        Assert.DoesNotContain(res.Clips, c => c.Id == "cValorant");
        Assert.All(res.Clips, c => Assert.Equal("fortnite", c.Game));
    }

    [Fact]
    public void Favorite_And_Linked_Clips_Intent_Filters_The_Clip_List()
    {
        var (db, search) = Seed();
        db.UpsertClip(Clip("cFavLinked", "fav-linked.mp4", "Fortnite", "2026-12-31T10:00:00.0000000Z", "mWin", favorite: true));
        db.UpsertClip(Clip("cFavUnlinked", "fav-unlinked.mp4", "Fortnite", "2026-12-31T11:00:00.0000000Z", null, favorite: true));
        var res = search.Query(new SearchRequest { Query = "clips linked favorite" }, Now);

        Assert.True(res.Filters.Favorite);
        Assert.True(res.Filters.LinkedOnly);
        Assert.True(res.Filters.ClipsOnly);
        Assert.Contains("Favorites", res.Interpreted);
        Assert.Contains("Linked clips", res.Interpreted);
        Assert.Contains(res.Clips, c => c.Id == "cFavLinked");
        Assert.Contains(res.Clips, c => c.Id == "cValorant"); // favorite and linked
        Assert.DoesNotContain(res.Clips, c => c.Id == "cFavUnlinked"); // favorite but not linked
        Assert.DoesNotContain(res.Clips, c => c.Id == "cWin"); // linked but not favorite
        Assert.Equal(0, res.Counts.Tracked);
    }

    [Fact]
    public void Plain_Queries_Still_Use_Literal_Text_And_No_New_Filters()
    {
        var (_, search) = Seed();
        var none = search.Query(new SearchRequest { Query = "zzzz-no-match" }, Now);
        Assert.Equal("zzzz-no-match", none.Filters.Query);
        Assert.Equal(string.Empty, none.Filters.Game);
        Assert.Equal(string.Empty, none.Filters.Result);
        Assert.False(none.Filters.HasClips);
        Assert.Equal(0, none.Counts.Total);

        var literal = search.Query(new SearchRequest { Query = "Game 1" }, Now);
        Assert.Equal("Game 1", literal.Filters.Query);
        Assert.Contains(literal.Matches, m => m.Id == "mWin");
    }
}
