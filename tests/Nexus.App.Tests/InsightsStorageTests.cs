using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class InsightsStorageTests : IDisposable
{
    private readonly string _dir;

    public InsightsStorageTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-insights-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name, string archivePath, string game, string startedAtUtc) => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked",
        StartedAtUtc = startedAtUtc,
        EndedAtUtc = startedAtUtc,
        Status = "completed",
        ArchivePath = archivePath,
        Notes = "",
        Game = game,
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string archivedPath, string hash,
        int? placement, int eliminations, int deaths, int assists, int durationSeconds, string recordedAtUtc) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = "Game " + id,
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\demos\replay.replay",
        ArchivedFilePath = archivedPath,
        FileHash = hash,
        FileSizeBytes = 0,
        RecordedAtUtc = recordedAtUtc,
        DurationSeconds = durationSeconds,
        IsEncrypted = false,
        Mode = "Ranked",
        Placement = placement,
        Eliminations = eliminations,
        Deaths = deaths,
        Assists = assists,
        DamageDealt = 1200,
        DamageTaken = 800,
        DropSpot = "",
        Tags = "",
        Notes = "",
        CreatedAtUtc = recordedAtUtc
    };

    // ---------- Insights ----------

    [Fact]
    public void Insights_Week_Compares_Periods_Finds_Best_Session_And_Improved_Game()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var now = new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);

        db.InsertSession(NewSession("s-cur", "Current Session", "", "valorant", now.AddDays(-3).ToString("O")));
        db.InsertSession(NewSession("s-prev", "Previous Session", "", "valorant", now.AddDays(-9).ToString("O")));

        var archive = settings.Current.ArchiveFolder;
        db.InsertMatch(NewMatch("m1", "s-cur", Path.Combine(archive, "g1.replay"), "h-m1", 1, 20, 10, 5, 1800, now.AddDays(-2).ToString("O")));
        db.InsertMatch(NewMatch("m2", "s-cur", Path.Combine(archive, "g2.replay"), "h-m2", 2, 10, 15, 2, 1200, now.AddDays(-1).ToString("O")));
        db.InsertMatch(NewMatch("m3", "s-cur", Path.Combine(archive, "g3.replay"), "h-m3", 2, 8, 12, 1, 900, now.AddDays(-1).ToString("O")));
        db.InsertMatch(NewMatch("p1", "s-prev", Path.Combine(archive, "p1.replay"), "h-p1", 2, 5, 10, 1, 1000, now.AddDays(-9).ToString("O")));
        db.InsertMatch(NewMatch("p2", "s-prev", Path.Combine(archive, "p2.replay"), "h-p2", 2, 4, 10, 0, 1000, now.AddDays(-8).ToString("O")));

        var tracking = new TrackingRepository(db);
        // Current tracked Fortnite win (no archive row) counts once.
        Assert.True(tracking.InsertTrackedMatch(new TrackedMatch
        {
            Id = "t1", Game = "fortnite", ExternalId = "ext-t1", SessionId = "s-cur",
            Kills = 12, Deaths = 2, Assists = 0, Placement = 1, Win = true,
            DurationSeconds = 600, StartedAtUtc = now.AddDays(-1).ToString("O"), Source = "auto", Label = "Fortnite win"
        }));
        // Same external id as archived match hash h-m1: must be skipped (no double count).
        Assert.True(tracking.InsertTrackedMatch(new TrackedMatch
        {
            Id = "t2", Game = "fortnite", ExternalId = "h-m1", SessionId = "s-cur",
            Kills = 99, Deaths = 0, Placement = 1, Win = true,
            DurationSeconds = 999, StartedAtUtc = now.AddDays(-1).ToString("O"), Source = "auto", Label = "Duplicate of archived match"
        }));

        var clipPath = Path.Combine(_dir, "clutch.mp4");
        File.WriteAllBytes(clipPath, new byte[] { 1, 2, 3 });
        db.UpsertClip(new ClipRecord
        {
            Id = "c1", FileName = "clutch.mp4", FilePath = clipPath, FolderGroup = "clips", SourceRoot = _dir,
            FileSizeBytes = 3, CreatedAtUtc = now.AddDays(-2).ToString("O"), ModifiedAtUtc = now.AddDays(-1).ToString("O"),
            MatchId = "m1", IsFavorite = true, Tags = "", Notes = ""
        });
        db.UpsertClip(new ClipRecord
        {
            Id = "c-old", FileName = "old.mp4", FilePath = Path.Combine(_dir, "old.mp4"), FolderGroup = "clips", SourceRoot = _dir,
            FileSizeBytes = 1, CreatedAtUtc = now.AddDays(-20).ToString("O"), ModifiedAtUtc = now.AddDays(-20).ToString("O"),
            IsFavorite = true, Tags = "", Notes = ""
        });

        var report = new InsightsService(db, settings).Build("week", now);

        Assert.True(report.Ok);
        Assert.Equal("week", report.Period);
        Assert.Equal("This week", report.Label);
        Assert.True(report.HasData);
        Assert.Equal(4, report.Current.Games);
        Assert.Equal(2, report.Current.Wins);
        Assert.Equal(2, report.Current.Losses);
        Assert.Equal(4, report.Current.Decided);
        Assert.Equal(50.0, report.Current.WinRate);
        Assert.Equal(50, report.Current.Kills);
        Assert.Equal(39, report.Current.Deaths);
        Assert.Equal(8, report.Current.Assists);
        Assert.Equal(1.28, report.Current.Kd!.Value, 2);
        Assert.Equal(4500, report.Current.PlaySeconds);

        Assert.Equal(2, report.Previous.Games);
        Assert.Equal(0, report.Previous.Wins);
        Assert.Equal(2, report.Previous.Losses);
        Assert.Equal(0.0, report.Previous.WinRate);
        Assert.Equal(9, report.Previous.Kills);
        Assert.Equal(20, report.Previous.Deaths);
        Assert.Equal(0.45, report.Previous.Kd!.Value, 2);

        Assert.Equal(2, report.Delta.Games);
        Assert.Equal(2, report.Delta.Wins);
        Assert.Equal(50.0, report.Delta.WinRate);
        Assert.Equal(41, report.Delta.Kills);
        Assert.Equal(0.83, report.Delta.Kd!.Value, 2);
        Assert.Equal(2500, report.Delta.PlaySeconds);

        Assert.NotNull(report.BestSession);
        Assert.Equal("s-cur", report.BestSession!.SessionId);
        Assert.Equal("Current Session", report.BestSession.Name);
        Assert.Equal(4, report.BestSession.Games);
        Assert.Equal(2, report.BestSession.Wins);
        Assert.Equal(50, report.BestSession.Eliminations);

        Assert.NotNull(report.MostImprovedGame);
        Assert.Equal("valorant", report.MostImprovedGame!.Game);
        Assert.Equal(0.0, report.MostImprovedGame.PreviousWinRate);
        Assert.Equal(33.3, report.MostImprovedGame.CurrentWinRate);
        Assert.Equal(33.3, report.MostImprovedGame.Delta);

        Assert.Single(report.TopClips);
        Assert.Equal("clutch.mp4", report.TopClips[0].FileName);
        Assert.True(report.TopClips[0].IsFavorite);
        Assert.Equal("Game m1", report.TopClips[0].MatchLabel);

        var month = new InsightsService(db, settings).Build("month", now);
        Assert.Equal("month", month.Period);
        Assert.Equal("This month", month.Label);
        // Last 30 days includes the 5 archived matches and the unique tracked win (duplicate hash skipped).
        Assert.Equal(6, month.Current.Games);
        Assert.Equal(2, month.Current.Wins);

        var csv = InsightsService.BuildCsv(report);
        Assert.Contains("Section,Metric,Current,Previous,Delta", csv);
        Assert.Contains("Overall,WinRatePercent,50,0,50", csv);
        Assert.Contains("Overall,KD,1.28,0.45,0.83", csv);
        Assert.Contains("BestSession,Name,Current Session", csv);
        Assert.Contains("MostImprovedGame,Game,valorant", csv);
        Assert.Contains("clutch.mp4", csv);
    }

    [Fact]
    public void Insights_Empty_Database_Returns_No_Data_Report()
    {
        var db = new DatabaseService(Path.Combine(_dir, "empty"));
        var settings = new SettingsService(db);
        var report = new InsightsService(db, settings).Build("week", new DateTime(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc));

        Assert.True(report.Ok);
        Assert.False(report.HasData);
        Assert.Equal(0, report.Current.Games);
        Assert.Equal(0, report.Previous.Games);
        Assert.Null(report.Current.WinRate);
        Assert.Null(report.Current.Kd);
        Assert.Null(report.BestSession);
        Assert.Null(report.MostImprovedGame);
        Assert.Empty(report.TopClips);
        Assert.Contains("Section,Metric,Current,Previous,Delta", InsightsService.BuildCsv(report));
    }

    // ---------- Storage ----------

    [Fact]
    public void Storage_Overview_Preview_Move_And_Undo_Restore_Folders_Files_And_Database_Paths()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var dataSafety = new DataSafetyService(db);
        var service = new StorageService(db, settings, dataSafety);

        var archive = settings.Current.ArchiveFolder;
        var folder1 = Path.Combine(archive, "Fortnite", "2027-01-01_10-00-00_Session One");
        var folder2 = Path.Combine(archive, "Fortnite", "2027-01-02_10-00-00_Session Two");
        Directory.CreateDirectory(Path.Combine(folder1, "Sub"));
        Directory.CreateDirectory(folder2);
        var file1 = Path.Combine(folder1, "Session One - Game 01.replay");
        var orphanNested = Path.Combine(folder1, "Sub", "extra.replay");
        var file2 = Path.Combine(folder2, "Session Two - Game 01.replay");
        File.WriteAllBytes(file1, new byte[100]);
        File.WriteAllBytes(orphanNested, new byte[50]);
        File.WriteAllBytes(file2, new byte[40]);

        var started1 = "2027-01-01T10:00:00.0000000Z";
        var started2 = "2027-01-02T10:00:00.0000000Z";
        db.InsertSession(NewSession("s1", "Session One", folder1, "fortnite", started1));
        db.InsertSession(NewSession("s2", "Session Two", folder2, "fortnite", started2));
        db.InsertMatch(NewMatch("m1", "s1", file1, "hash-m1", 1, 5, 2, 1, 600, started1));
        db.InsertMatch(NewMatch("m2", "s2", file2, "hash-m2", 2, 3, 4, 0, 500, started2));

        var before = service.Overview();
        Assert.Equal(190, before.ArchiveBytes);
        Assert.Equal(3, before.ArchiveFiles);
        Assert.Equal(2, before.SessionCount);
        Assert.Equal(190, before.ReplayBytes);
        Assert.Equal(3, before.ReplayFileCount);
        Assert.True(before.TotalBytes >= 190);
        var usage1 = before.Sessions.Single(s => s.Id == "s1");
        Assert.Equal(150, usage1.ReplayBytes);
        Assert.Equal(2, usage1.FileCount);
        Assert.True(usage1.HasFolder);
        Assert.Equal(0, usage1.MissingFiles);

        var preview = service.PreviewMove(new[] { "s1", "s2" }, "");
        Assert.True(preview.Ok);
        Assert.Equal(2, preview.Sessions.Count);
        Assert.Equal(3, preview.TotalFiles);
        Assert.Equal(190, preview.TotalBytes);
        Assert.Contains("3 file", preview.Message);

        var target = Path.Combine(_dir, "MovedOut");
        var result = service.MoveSessions(new[] { "s1", "s2" }, target);
        Assert.True(result.Ok);
        Assert.Equal(2, result.MovedSessions);
        Assert.Equal(3, result.MovedFiles);
        Assert.Equal(190, result.MovedBytes);
        Assert.False(string.IsNullOrWhiteSpace(result.UndoId));
        Assert.False(Directory.Exists(folder1));
        Assert.False(Directory.Exists(folder2));

        var newFolder1 = Path.Combine(target, Path.GetFileName(folder1));
        var newFile1 = Path.Combine(newFolder1, Path.GetFileName(file1));
        Assert.True(File.Exists(newFile1));
        Assert.True(File.Exists(Path.Combine(newFolder1, "Sub", "extra.replay")));
        Assert.True(File.Exists(Path.Combine(target, Path.GetFileName(folder2), Path.GetFileName(file2))));
        Assert.Equal(newFile1, db.GetMatchById("m1")!.ArchivedFilePath);
        Assert.Equal(newFolder1, db.GetSessionById("s1")!.ArchivePath);
        Assert.Equal(Path.Combine(target, Path.GetFileName(folder2)), db.GetSessionById("s2")!.ArchivePath);

        var after = service.Overview();
        var usageAfter = after.Sessions.Single(s => s.Id == "s1");
        Assert.True(usageAfter.HasFolder);
        Assert.Equal(150, usageAfter.ReplayBytes);
        Assert.Equal(0, after.ArchiveBytes);

        var undo = service.UndoMove(result.UndoId);
        Assert.True(undo.Ok);
        Assert.True(File.Exists(file1));
        Assert.True(File.Exists(orphanNested));
        Assert.True(File.Exists(file2));
        Assert.False(File.Exists(newFile1));
        Assert.Equal(file1, db.GetMatchById("m1")!.ArchivedFilePath);
        Assert.Equal(folder1, db.GetSessionById("s1")!.ArchivePath);
        Assert.Equal(folder2, db.GetSessionById("s2")!.ArchivePath);

        Assert.Throws<InvalidOperationException>(() => service.UndoMove(result.UndoId));
        Assert.Throws<InvalidOperationException>(() => service.MoveSessions(Array.Empty<string>(), target));
        Assert.Throws<InvalidOperationException>(() => service.MoveSessions(new[] { "s1" }, ""));
    }

    [Fact]
    public void Storage_Move_Without_Session_Folder_Moves_Loose_Replay_Files_And_Undo_Restores_Them()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var dataSafety = new DataSafetyService(db);
        var service = new StorageService(db, settings, dataSafety);

        var missingFolder = Path.Combine(settings.Current.ArchiveFolder, "Fortnite", "2027-01-03_10-00-00_Loose Session");
        var looseDir = Path.Combine(_dir, "Loose");
        Directory.CreateDirectory(looseDir);
        var looseFile = Path.Combine(looseDir, "Loose - Game 01.replay");
        File.WriteAllBytes(looseFile, new byte[30]);
        db.InsertSession(NewSession("s3", "Loose Session", missingFolder, "fortnite", "2027-01-03T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m3", "s3", looseFile, "hash-m3", 1, 7, 1, 2, 700, "2027-01-03T10:00:00.0000000Z"));

        var preview = service.PreviewMove(new[] { "s3" }, "");
        Assert.Single(preview.Sessions);
        Assert.False(preview.Sessions[0].FolderWillMove);
        Assert.Equal(1, preview.TotalFiles);
        Assert.Equal(30, preview.TotalBytes);

        var target = Path.Combine(_dir, "MovedLoose");
        var result = service.MoveSessions(new[] { "s3" }, target);
        Assert.True(result.Ok);
        var newFolder = Path.Combine(target, Path.GetFileName(missingFolder));
        var newFile = Path.Combine(newFolder, "Loose - Game 01.replay");
        Assert.True(File.Exists(newFile));
        Assert.False(File.Exists(looseFile));
        Assert.Equal(newFile, db.GetMatchById("m3")!.ArchivedFilePath);
        Assert.Equal(newFolder, db.GetSessionById("s3")!.ArchivePath);

        var undo = service.UndoMove(result.UndoId);
        Assert.True(undo.Ok);
        Assert.True(File.Exists(looseFile));
        Assert.False(File.Exists(newFile));
        Assert.Equal(looseFile, db.GetMatchById("m3")!.ArchivedFilePath);
        Assert.Equal(missingFolder, db.GetSessionById("s3")!.ArchivePath);
    }

    [Fact]
    public void Storage_Move_Rejects_Target_That_Is_The_Same_Folder()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var service = new StorageService(db, settings, new DataSafetyService(db));

        var archive = settings.Current.ArchiveFolder;
        var folder = Path.Combine(archive, "Session Same");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "Game 01.replay");
        File.WriteAllBytes(file, new byte[10]);
        db.InsertSession(NewSession("s1", "Same", folder, "fortnite", "2027-01-04T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "s1", file, "hash-same", 1, 1, 0, 0, 100, "2027-01-04T10:00:00.0000000Z"));

        var parent = Path.GetDirectoryName(folder)!;
        Assert.Throws<InvalidOperationException>(() => service.MoveSessions(new[] { "s1" }, parent));
        Assert.True(File.Exists(file));
        Assert.Equal(folder, db.GetSessionById("s1")!.ArchivePath);
    }
}
