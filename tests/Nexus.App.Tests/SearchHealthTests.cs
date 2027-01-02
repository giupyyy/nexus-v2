using Microsoft.Data.Sqlite;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class SearchHealthTests : IDisposable
{
    private readonly string _dir;

    public SearchHealthTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-search-health-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name, string game, string mode, string notes) => new()
    {
        Id = id,
        Name = name,
        Mode = mode,
        StartedAtUtc = "2027-01-01T09:00:00.0000000Z",
        EndedAtUtc = "2027-01-01T12:00:00.0000000Z",
        Status = "completed",
        ArchivePath = string.Empty,
        Notes = notes,
        Game = game,
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label, string dropSpot, int placement, int elims, string tags, string notes) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = placement == 1 ? 1 : 2,
        Label = label,
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\demos\replay.replay",
        ArchivedFilePath = string.Empty,
        FileHash = "hash-" + id,
        FileSizeBytes = 10,
        RecordedAtUtc = placement == 1 ? "2027-01-01T10:00:00.0000000Z" : "2027-01-01T11:00:00.0000000Z",
        DurationSeconds = 600,
        Mode = "Competitive",
        Placement = placement,
        Eliminations = elims,
        Deaths = placement == 1 ? 2 : 10,
        Assists = 1,
        DropSpot = dropSpot,
        Tags = tags,
        Notes = notes,
        CreatedAtUtc = "2027-01-01T12:00:00.0000000Z"
    };

    private (DatabaseService Db, GlobalSearchService Search) SeedSearchData(string? subDir = null)
    {
        var dir = subDir == null ? _dir : Path.Combine(_dir, subDir);
        Directory.CreateDirectory(dir);
        var db = new DatabaseService(dir);
        new SettingsService(db);
        db.InsertSession(NewSession("s1", "Ranked Valorant Night", "valorant", "Competitive", "clutch session notes"));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", "Ascent", 1, 25, "clutch,ranked", "ace clutch finish"));
        db.InsertMatch(NewMatch("m2", "s1", "Game 2", "Bind", 5, 12, "ranked", "close loss"));
        db.UpsertTournament(new TournamentRecord
        {
            Id = "t1",
            Name = "Smoke Cup",
            Format = "Solo",
            Region = "EU",
            EventDate = "2027-01-01",
            Status = "active",
            Notes = "clutch tournament",
            Scoring = new TournamentScoringConfig(),
            CreatedAtUtc = "2027-01-01T08:00:00.0000000Z"
        });
        var repo = new TrackingRepository(db);
        repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tm1", Game = "valorant", ExternalId = "ext-1", SessionId = "s1", Mode = "Competitive",
            Map = "Ascent", Agent = "Jett", Kills = 20, Deaths = 10, Assists = 4, Placement = 1, Win = true,
            StartedAtUtc = "2027-01-01T10:30:00.0000000Z", Label = "Ascent game", Notes = "clutch entry", IsFavorite = true
        });
        repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tm2", Game = "valorant", ExternalId = "ext-2", SessionId = "s1", Mode = "Competitive",
            Map = "Bind", Agent = "Raze", Kills = 12, Deaths = 14, Assists = 2, Placement = 4, Win = false,
            StartedAtUtc = "2027-01-01T11:30:00.0000000Z", Label = "Bind game", Notes = "tough round", IsFavorite = false
        });
        db.UpsertClip(new ClipRecord
        {
            Id = "c1", FileName = "ace-clutch.mp4", FilePath = Path.Combine(dir, "ace-clutch.mp4"),
            FolderGroup = "Clips", SourceRoot = dir, FileSizeBytes = 100,
            CreatedAtUtc = "2027-01-01T10:40:00.0000000Z", ModifiedAtUtc = "2027-01-01T10:40:00.0000000Z",
            MatchId = "m1", IsFavorite = true, Tags = "clutch,ranked", Notes = "clutch clip notes"
        });
        using (var conn = new SqliteConnection($"Data Source={db.DatabasePath}"))
        {
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE IF NOT EXISTS session_notes (id TEXT PRIMARY KEY, session_id TEXT NOT NULL, text TEXT NOT NULL, created_at_utc TEXT NOT NULL)";
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT INTO session_notes (id, session_id, text, created_at_utc) VALUES ('n1', 's1', 'nice clutch round', '2027-01-01T10:15:00.0000000Z')";
                cmd.ExecuteNonQuery();
            }
        }
        return (db, new GlobalSearchService(db));
    }

    [Fact]
    public void Search_Finds_Records_Across_All_Groups_And_Applies_Filters()
    {
        var (_, search) = SeedSearchData();

        var all = search.Query(new SearchRequest { Query = "clutch" });
        Assert.True(all.Counts.Sessions >= 1);
        Assert.True(all.Counts.Matches >= 1);
        Assert.True(all.Counts.Tracked >= 1);
        Assert.True(all.Counts.Clips >= 1);
        Assert.True(all.Counts.Tournaments >= 1);
        Assert.True(all.Counts.Notes >= 1);
        Assert.Equal(
            all.Counts.Sessions + all.Counts.Matches + all.Counts.Tracked + all.Counts.Clips + all.Counts.Tournaments + all.Counts.Notes,
            all.Counts.Total);
        Assert.Contains(all.Notes, n => n.Title.Contains("clutch", StringComparison.OrdinalIgnoreCase) && n.SessionId == "s1");
        Assert.Contains(all.Matches, m => m.Id == "m1");
        Assert.Contains(all.Tracked, t => t.Id == "tm1");
        Assert.Contains(all.Clips, c => c.Id == "c1" && c.FileName == "ace-clutch.mp4");

        var ascent = search.Query(new SearchRequest { Query = "Ascent" });
        Assert.Contains(ascent.Matches, m => m.Id == "m1");
        Assert.Contains(ascent.Tracked, t => t.Id == "tm1");
        Assert.False(ascent.Tracked.Any(t => t.Id == "tm2"));

        var valorant = search.Query(new SearchRequest { Game = "valorant" });
        Assert.True(valorant.Counts.Sessions >= 1);
        Assert.True(valorant.Counts.Matches >= 2);
        Assert.True(valorant.Counts.Tracked >= 2);
        Assert.All(valorant.Tracked, t => Assert.Equal("valorant", t.Game));

        var losses = search.Query(new SearchRequest { Result = "loss" });
        Assert.Single(losses.Matches, m => m.Id == "m2");
        Assert.Single(losses.Tracked, t => t.Id == "tm2");
        Assert.Equal(0, losses.Counts.Sessions);
        Assert.Equal(0, losses.Counts.Notes);
        Assert.All(losses.Matches, m => Assert.Equal("Loss", m.Result));

        var wins = search.Query(new SearchRequest { Result = "win" });
        Assert.Single(wins.Matches, m => m.Id == "m1");
        Assert.Single(wins.Tracked, t => t.Id == "tm1");
        Assert.Contains(wins.Clips, c => c.Id == "c1");

        var favorites = search.Query(new SearchRequest { Favorite = true });
        Assert.Equal(0, favorites.Counts.Sessions);
        Assert.Equal(0, favorites.Counts.Matches);
        Assert.Single(favorites.Tracked, t => t.Id == "tm1" && t.Favorite);
        Assert.Single(favorites.Clips, c => c.Id == "c1" && c.Favorite);

        var tagged = search.Query(new SearchRequest { Tag = "ranked" });
        Assert.Equal(2, tagged.Counts.Matches);
        Assert.Single(tagged.Clips, c => c.Id == "c1");
        Assert.Equal(0, tagged.Counts.Tracked);
        Assert.Equal(0, tagged.Counts.Sessions);

        var inRange = search.Query(new SearchRequest { FromUtc = "2027-01-01T00:00:00Z", ToUtc = "2027-01-01T23:59:59Z" });
        Assert.True(inRange.Counts.Total >= 6);
        var future = search.Query(new SearchRequest { FromUtc = "2030-01-01T00:00:00Z" });
        Assert.Equal(0, future.Counts.Total);
        Assert.Empty(future.Matches);

        var limited = search.Query(new SearchRequest { Limit = 1 });
        Assert.Equal(2, limited.Counts.Matches);
        Assert.Single(limited.Matches);
        Assert.Equal(2, limited.Counts.Tracked);
        Assert.Single(limited.Tracked);
    }

    [Fact]
    public void SavedViews_Save_List_Delete_And_Validate_Names()
    {
        var (_, search) = SeedSearchData("views");
        var a = search.SaveView("Clutch clips", "{\"query\":\"clutch\",\"game\":\"valorant\"}");
        var b = search.SaveView("Recent losses", "{\"result\":\"loss\"}");
        Assert.Equal("Clutch clips", a.Name);
        Assert.Contains("clutch", a.QueryJson);
        var list = search.ListSavedViews();
        Assert.Equal(2, list.Count);
        Assert.Equal("Recent losses", list[0].Name);
        Assert.Equal("Clutch clips", list[1].Name);

        Assert.Throws<InvalidOperationException>(() => search.SaveView("   ", "{}"));
        Assert.Throws<InvalidOperationException>(() => search.SaveView(new string('x', 61), "{}"));

        Assert.True(search.DeleteView(a.Id));
        Assert.False(search.DeleteView("missing"));
        var after = search.ListSavedViews();
        Assert.Single(after, v => v.Id == b.Id);
    }

    [Fact]
    public void Search_Works_Without_A_Session_Notes_Table()
    {
        var db = new DatabaseService(Path.Combine(_dir, "no-notes"));
        var cls = new SettingsService(db);
        Assert.NotNull(cls);
        db.InsertSession(NewSession("s1", "Plain Session", "fortnite", "Solo", "hello"));
        var search = new GlobalSearchService(db);
        var result = search.Query(new SearchRequest { Query = "plain" });
        Assert.Single(result.Sessions, s => s.Id == "s1");
        Assert.Empty(result.Notes);

        result = search.Query(new SearchRequest());
        Assert.True(result.Counts.Sessions >= 1);
    }

    [Fact]
    public void TrackingHealth_Reports_Overall_Games_Setup_Problems_And_Pending_Matches()
    {
        var db = new DatabaseService(Path.Combine(_dir, "health"));
        var settings = new SettingsService(db);
        var tournaments = new TournamentService(db);
        var watcher = new ReplayWatcherService(db, settings, tournaments);
        var tracking = new AutoTrackingService(db, settings, watcher);
        try
        {
            var service = new TrackingHealthService(db, tracking);
            var clean = service.Build();
            Assert.Equal(7, clean.Games.Count);
            Assert.Equal("ok", clean.Overall);
            Assert.All(clean.Games, g => Assert.Empty(g.Issues));
            Assert.All(clean.Games, g => Assert.Equal("ok", g.Severity));
            Assert.Equal(0, clean.Totals.Enabled);
            Assert.Equal(0, clean.Totals.Problems);
            Assert.Equal(0, clean.PendingCount);
            Assert.Contains(clean.Games, g => g.Game == "valorant" && !g.Enabled && g.Recommendation.StartsWith("Off"));

            tracking.Store.SaveConfig(new TrackingConfigRecord { Game = "valorant", Enabled = true, ConfigJson = "{}" });
            tracking.Store.UpsertPending(new PendingTrackedMatch
            {
                Game = "valorant",
                ExternalId = "pending-1",
                Reason = "Match not completed yet",
                Attempts = 1,
                NextTryUtc = DateTime.UtcNow.ToString("O"),
                CreatedAtUtc = DateTime.UtcNow.ToString("O")
            });

            var report = service.Build();
            var val = report.Games.Single(g => g.Game == "valorant");
            Assert.True(val.Enabled);
            Assert.False(val.Configured);
            Assert.Equal("error", val.Severity);
            Assert.Contains(val.Issues, i => i.Contains("Setup is not complete", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(val.Issues, i => i.Contains("waiting for the game API", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(1, val.PendingCount);
            Assert.Contains("Match not completed yet", val.PendingReason);
            Assert.Equal("error", report.Overall);
            Assert.Equal(1, report.Totals.Enabled);
            Assert.Equal(1, report.Totals.Pending);
            Assert.Equal(1, report.Totals.Problems);
            Assert.Equal(1, report.PendingCount);
            Assert.Contains("Setup", val.Recommendation);
        }
        finally
        {
            tracking.Dispose();
            watcher.Dispose();
        }
    }
}
