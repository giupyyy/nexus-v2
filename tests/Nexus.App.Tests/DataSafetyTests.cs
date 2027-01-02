using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class DataSafetyTests : IDisposable
{
    private readonly string _dir;

    public DataSafetyTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-data-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name = "Test Session") => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked Solo",
        StartedAtUtc = DateTime.UtcNow.ToString("O"),
        Status = "completed",
        ArchivePath = Path.Combine(Path.GetTempPath(), "nexus-archive-" + id),
        Notes = "",
        Game = "fortnite",
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label = "Game 1", string? fileHash = null) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = label,
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\demos\replay.replay",
        ArchivedFilePath = @"C:\archive\replay.replay",
        FileHash = fileHash ?? "hash-" + id,
        FileSizeBytes = 1024,
        RecordedAtUtc = DateTime.UtcNow.ToString("O"),
        CreatedAtUtc = DateTime.UtcNow.ToString("O"),
        Mode = "Ranked Solo",
        Placement = 1,
        Eliminations = 5,
        IsEncrypted = false
    };

    [Fact]
    public void Auto_Backups_Are_Daily_And_Delete_Oldest_Over_Ten()
    {
        var db = new DatabaseService(_dir);
        var safety = new DataSafetyService(db);
        var backupDir = Path.Combine(_dir, "backups");
        Directory.CreateDirectory(backupDir);

        // Older automatic backups with fixed, increasing timestamps (not today's date).
        for (int day = 1; day <= 12; day++)
        {
            var name = $"nexus-auto-202601{day:00}-120000.db";
            var path = Path.Combine(backupDir, name);
            File.Copy(db.DatabasePath, path, overwrite: true);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, day, 12, 0, 0, DateTimeKind.Utc));
        }

        safety.EnsureAutoBackup();
        var backups = safety.ListBackups();
        Assert.Equal(DataSafetyService.MaxBackups, backups.Count);
        Assert.Equal(DataSafetyService.MaxBackups, backups.Count(b => b.Kind == "auto"));
        Assert.DoesNotContain(backups, b => b.Name.Contains("20260101"));
        Assert.DoesNotContain(backups, b => b.Name.Contains("20260102"));
        Assert.DoesNotContain(backups, b => b.Name.Contains("20260103"));
        Assert.Contains(backups, b => b.Name.StartsWith($"nexus-auto-{DateTime.Now:yyyyMMdd}-"));

        // Starting again on the same day does not create another automatic backup.
        safety.EnsureAutoBackup();
        Assert.Equal(DataSafetyService.MaxBackups, safety.ListBackups().Count);
    }

    [Fact]
    public void Manual_Backup_Deletes_Oldest_When_Over_Ten_Total()
    {
        var db = new DatabaseService(_dir);
        var safety = new DataSafetyService(db);
        var backupDir = Path.Combine(_dir, "backups");
        Directory.CreateDirectory(backupDir);

        for (int i = 1; i <= 10; i++)
        {
            var path = Path.Combine(backupDir, $"nexus-manual-202601{i:00}-120000.db");
            File.Copy(db.DatabasePath, path, overwrite: true);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, i, 12, 0, 0, DateTimeKind.Utc));
        }

        var created = safety.CreateBackup("manual");
        var backups = safety.ListBackups();
        Assert.Equal(DataSafetyService.MaxBackups, backups.Count);
        Assert.Contains(backups, b => b.Name == created.Name);
        Assert.DoesNotContain(backups, b => b.Name == "nexus-manual-20260101-120000.db");
    }

    [Fact]
    public void Delete_Session_Removes_Its_Matches_And_Undo_Restores_Them()
    {
        var db = new DatabaseService(_dir);
        db.InsertSession(NewSession("s1", "Grind Night"));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1"));
        db.InsertMatch(NewMatch("m2", "s1", "Game 2"));
        var store = new TrackingRepository(db);
        Assert.True(store.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tm1",
            Game = "fortnite",
            ExternalId = "hash-1",
            SessionId = "s1",
            Kills = 3,
            StartedAtUtc = DateTime.UtcNow.ToString("O"),
            CreatedAtUtc = DateTime.UtcNow.ToString("O")
        }));

        var undoId = db.DeleteSession("s1");
        Assert.NotNull(undoId);
        Assert.Null(db.GetSessionById("s1"));
        // Deleting a session removes its archived replays and tracked matches too.
        Assert.Empty(db.GetMatches());
        Assert.Null(store.GetTrackedMatchById("tm1"));

        var deleted = db.ListDeleted();
        Assert.Single(deleted);
        Assert.Equal("session", deleted[0].Kind);
        Assert.Equal("Grind Night", deleted[0].Label);

        var restored = db.RestoreDeleted(undoId!);
        Assert.True(restored.Ok, restored.Message);
        Assert.NotNull(db.GetSessionById("s1"));
        var reattached = db.GetMatches("s1");
        Assert.Equal(2, reattached.Count);
        Assert.NotNull(store.GetTrackedMatchById("tm1"));
        Assert.Equal("s1", store.GetTrackedMatchById("tm1")!.SessionId);
        Assert.Empty(db.ListDeleted());
    }

    [Fact]
    public void Delete_Match_And_Tracked_Match_Remove_Each_Other_And_Undo_Restores_Both()
    {
        var db = new DatabaseService(_dir);
        db.InsertSession(NewSession("s1"));
        var match = NewMatch("m1", "s1", "Game 1", "hash-9");
        db.InsertMatch(match);
        var store = new TrackingRepository(db);
        Assert.True(store.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tm9",
            Game = "fortnite",
            ExternalId = "hash-9",
            SessionId = "s1",
            Kills = 4,
            StartedAtUtc = DateTime.UtcNow.ToString("O"),
            CreatedAtUtc = DateTime.UtcNow.ToString("O")
        }));

        var matchUndo = db.DeleteMatch("m1");
        Assert.NotNull(matchUndo);
        Assert.Null(db.GetMatchById("m1"));
        Assert.Null(store.GetTrackedMatchById("tm9"));
        Assert.True(db.RestoreDeleted(matchUndo!).Ok);
        Assert.NotNull(db.GetMatchById("m1"));
        Assert.NotNull(store.GetTrackedMatchById("tm9"));

        var trackedUndo = db.DeleteTrackedMatchWithUndo("tm9");
        Assert.NotNull(trackedUndo);
        Assert.Null(store.GetTrackedMatchById("tm9"));
        Assert.Null(db.GetMatchById("m1"));
        Assert.True(db.RestoreDeleted(trackedUndo!).Ok);
        Assert.NotNull(store.GetTrackedMatchById("tm9"));
        Assert.NotNull(db.GetMatchById("m1"));
    }

    [Fact]
    public void Delete_Match_Tournament_And_Tracked_Match_Can_Be_Undone()
    {
        var db = new DatabaseService(_dir);
        var tournaments = new TournamentService(db);
        var t = tournaments.Save(new TournamentRecord
        {
            Name = "Test Cup",
            Format = "Solo",
            Region = "EU",
            EventDate = "2026-01-01",
            Status = "active",
            Scoring = new TournamentScoringConfig { PointsPerElimination = 1 }
        });
        db.InsertSession(NewSession("s1"));
        db.UpdateSession(new SessionRecord
        {
            Id = "s1", Name = "Test Session", Mode = "Ranked Solo", TournamentId = t.Id,
            StartedAtUtc = DateTime.UtcNow.ToString("O"), Status = "completed",
            ArchivePath = Path.Combine(Path.GetTempPath(), "nexus-archive-s1"), Notes = "", Game = "fortnite", Source = "manual"
        });
        var match = NewMatch("m1", "s1");
        match.TournamentId = t.Id;
        db.InsertMatch(match);

        // Delete + undo a match.
        var matchUndo = db.DeleteMatch("m1");
        Assert.NotNull(matchUndo);
        Assert.Null(db.GetMatchById("m1"));
        Assert.True(db.RestoreDeleted(matchUndo!).Ok);
        Assert.NotNull(db.GetMatchById("m1"));

        // Delete + undo a tournament: match and session links come back.
        var tourUndo = tournaments.Delete(t.Id);
        Assert.NotNull(tourUndo);
        Assert.Null(db.GetTournamentById(t.Id));
        Assert.Null(db.GetMatchById("m1")!.TournamentId);
        Assert.Null(db.GetSessionById("s1")!.TournamentId);
        var tourRestored = db.RestoreDeleted(tourUndo!);
        Assert.True(tourRestored.Ok, tourRestored.Message);
        Assert.NotNull(db.GetTournamentById(t.Id));
        Assert.Equal(t.Id, db.GetMatchById("m1")!.TournamentId);
        Assert.Equal(t.Id, db.GetSessionById("s1")!.TournamentId);

        // Delete + undo a tracked match.
        var store = new TrackingRepository(db);
        var tracked = new TrackedMatch
        {
            Id = "tm1",
            Game = "lol",
            ExternalId = "lol-123",
            Mode = "CLASSIC",
            Map = "Summoner's Rift",
            Agent = "Ahri",
            Kills = 9,
            Deaths = 2,
            Assists = 5,
            Extra = new Dictionary<string, double> { ["cs"] = 182, ["wards"] = 12.5 },
            Win = true,
            DurationSeconds = 1800,
            StartedAtUtc = DateTime.UtcNow.ToString("O"),
            Source = "auto",
            CreatedAtUtc = DateTime.UtcNow.ToString("O")
        };
        Assert.True(store.InsertTrackedMatch(tracked));
        var trackedUndo = db.DeleteTrackedMatchWithUndo("tm1");
        Assert.NotNull(trackedUndo);
        Assert.Null(store.GetTrackedMatchById("tm1"));
        var trackedRestored = db.RestoreDeleted(trackedUndo!);
        Assert.True(trackedRestored.Ok, trackedRestored.Message);
        var back = store.GetTrackedMatchById("tm1");
        Assert.NotNull(back);
        Assert.Equal(9, back!.Kills);
        Assert.Equal(182, back.Extra["cs"]);
        Assert.Equal(12.5, back.Extra["wards"]);
        Assert.True(back.Win);
    }

    [Fact]
    public void Validate_Backup_Restore_And_Safety_Backup_Work()
    {
        var db = new DatabaseService(_dir);
        db.InsertSession(NewSession("s1", "Before Restore"));
        var safety = new DataSafetyService(db);
        var backup = safety.CreateBackup("manual");

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db.DatabasePath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id = 's1'";
            cmd.ExecuteNonQuery();
        }
        Assert.Null(db.GetSessionById("s1"));

        Assert.True(DatabaseService.ValidateDatabaseFile(backup.Path).ok);
        var badFile = Path.Combine(_dir, "not-a-db.db");
        File.WriteAllText(badFile, "this is not sqlite");
        Assert.False(DatabaseService.ValidateDatabaseFile(badFile).ok);

        safety.RestoreFromFile(backup.Path);
        Assert.NotNull(db.GetSessionById("s1"));
        Assert.Equal("Before Restore", db.GetSessionById("s1")!.Name);
        // A safety backup of the pre-restore state was created.
        Assert.Contains(safety.ListBackups(), b => b.Kind == "safety");
    }

    [Fact]
    public void Archive_Match_Deaths_Roundtrip_And_Backfill_From_Placement()
    {
        var db = new DatabaseService(_dir);
        db.InsertSession(NewSession("s1"));
        var loss = NewMatch("m-loss", "s1", "Game 1");
        loss.Placement = 8;
        loss.Deaths = null;
        db.InsertMatch(loss);
        Assert.Null(db.GetMatchById("m-loss")!.Deaths);

        var backfilled = new DatabaseService(_dir);
        Assert.Equal(1, backfilled.GetMatchById("m-loss")!.Deaths);

        var edited = backfilled.GetMatchById("m-loss")!;
        edited.Deaths = 3;
        backfilled.UpdateMatchStats(edited);
        Assert.Equal(3, backfilled.GetMatchById("m-loss")!.Deaths);

        var win = NewMatch("m-win", "s1", "Game 2");
        win.Placement = 1;
        win.Deaths = null;
        backfilled.InsertMatch(win);
        var secondOpen = new DatabaseService(_dir);
        Assert.Equal(0, secondOpen.GetMatchById("m-win")!.Deaths);
    }

    [Fact]
    public void Tournament_Aggregates_All_Games_From_Linked_Sessions()
    {
        var db = new DatabaseService(_dir);
        var tournaments = new TournamentService(db);
        var store = new TrackingRepository(db);
        var t = tournaments.Save(new TournamentRecord
        {
            Name = "Multi Game Cup",
            Format = "LAN",
            Region = "",
            EventDate = "2026-01-02",
            Status = "active",
            Scoring = new TournamentScoringConfig { PointsPerElimination = 1, MaxGames = 10 }
        });
        db.InsertSession(new SessionRecord
        {
            Id = "s-val", Name = "Valo night", Mode = "Competitive", TournamentId = t.Id,
            StartedAtUtc = DateTime.UtcNow.ToString("O"), Status = "completed",
            ArchivePath = "", Notes = "", Game = "valorant", Source = "manual"
        });
        db.InsertSession(new SessionRecord
        {
            Id = "s-cs", Name = "CS night", Mode = "Premier", TournamentId = t.Id,
            StartedAtUtc = DateTime.UtcNow.ToString("O"), Status = "completed",
            ArchivePath = "", Notes = "", Game = "cs2", Source = "manual"
        });
        db.InsertSession(NewSession("s-other"));
        var nowIso = DateTime.UtcNow.ToString("O");
        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-v1", Game = "valorant", ExternalId = "v1", SessionId = "s-val", Kills = 20, Deaths = 10, Win = true, StartedAtUtc = nowIso });
        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-v2", Game = "valorant", ExternalId = "v2", SessionId = "s-val", Kills = 10, Deaths = 9, Win = false, StartedAtUtc = nowIso });
        store.InsertTrackedMatch(new TrackedMatch { Id = "tm-c1", Game = "cs2", ExternalId = "c1", SessionId = "s-cs", Kills = 25, Deaths = 14, Win = true, StartedAtUtc = nowIso });

        var stats = tournaments.GetWithStats(t.Id)!;
        Assert.Equal(2, stats.SessionCount);
        Assert.Equal(3, stats.MatchCount);
        Assert.Equal(55, stats.TotalElims);
        Assert.Equal(2, stats.Wins);

        // Archived replays count for a linked session even when they were archived before the link.
        var archived = NewMatch("m-arch", "s-val", "Game 1");
        archived.TournamentId = null;
        archived.Eliminations = 8;
        archived.Placement = 1;
        db.InsertMatch(archived);

        var linked = tournaments.GetWithStats(t.Id)!;
        Assert.Equal(2, linked.SessionCount);
        Assert.Equal(4, linked.MatchCount);
        Assert.Equal(63, linked.TotalElims);
        Assert.Equal(3, linked.Wins);
        // Tracked matches from linked sessions score too (55 kills + 8 archived kills at 1 pt each).
        Assert.Equal(63.0, linked.TotalPoints);
    }

    [Fact]
    public void Diagnostics_And_Repair_Report_Healthy_Database()
    {
        var db = new DatabaseService(_dir);
        db.InsertSession(NewSession("s1"));
        db.InsertMatch(NewMatch("m1", "s1"));
        db.DeleteSession("s1", recordUndo: false);

        var diag = db.GetDiagnostics();
        Assert.True(diag.IntegrityOk);
        // Deleting a session also removes its replays and tracked matches.
        Assert.Equal(0, diag.Matches);
        Assert.Equal(0, diag.Sessions);

        var repair = db.Repair();
        Assert.True(repair.Ok, repair.Summary);
        Assert.True(repair.IntegrityOkAfter);
        Assert.Contains(repair.Actions, a => a.Contains("Rebuilt database indexes"));
        Assert.Contains(repair.Actions, a => a.Contains("VACUUM"));
        Assert.Equal("ok", db.GetDiagnostics().IntegrityText.ToLowerInvariant());
    }
}
