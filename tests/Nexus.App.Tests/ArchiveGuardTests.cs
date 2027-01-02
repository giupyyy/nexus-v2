using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ArchiveGuardTests : IDisposable
{
    private readonly string _dir;

    public ArchiveGuardTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-archive-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name, string archivePath) => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked Solo",
        StartedAtUtc = DateTime.UtcNow.ToString("O"),
        EndedAtUtc = DateTime.UtcNow.ToString("O"),
        Status = "completed",
        ArchivePath = archivePath,
        Notes = "",
        Game = "fortnite",
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label, string archivedPath, string hash, string createdAtUtc = "") => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = label,
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\demos\replay.replay",
        ArchivedFilePath = archivedPath,
        FileHash = hash,
        FileSizeBytes = 0,
        RecordedAtUtc = DateTime.UtcNow.ToString("O"),
        CreatedAtUtc = string.IsNullOrEmpty(createdAtUtc) ? DateTime.UtcNow.ToString("O") : createdAtUtc,
        Mode = "Ranked Solo"
    };

    [Fact]
    public void Alerts_Once_Per_New_Missing_File_And_Again_After_A_Fix_And_Reappear()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Guard");
        Directory.CreateDirectory(sessionDir);
        var file1 = Path.Combine(sessionDir, "Game 01.replay");
        var file2 = Path.Combine(sessionDir, "Game 02.replay");

        db.InsertSession(NewSession("s1", "Guard Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", file1, "hash-1"));
        var service = new ArchiveGuardService(db, settings);

        var first = service.Check();
        Assert.True(first.Enabled);
        Assert.True(first.ShouldAlert);
        Assert.Equal(1, first.TotalMissingFiles);
        Assert.Equal(0, first.TotalMissingFolders);
        Assert.Equal(1, first.TotalIssues);
        var issue = Assert.Single(first.NewIssues);
        Assert.Equal("missing_file", issue.Kind);
        Assert.Equal("m1", issue.MatchId);
        Assert.Equal("Guard Session", issue.SessionName);
        Assert.True(issue.CanRelink);
        Assert.Contains("1 archived replay file is missing", first.Summary);

        var second = service.Check();
        Assert.False(second.ShouldAlert);
        Assert.Empty(second.NewIssues);
        Assert.Equal(1, second.TotalMissingFiles);

        db.InsertMatch(NewMatch("m2", "s1", "Game 2", file2, "hash-2"));
        var third = service.Check();
        Assert.True(third.ShouldAlert);
        var newIssue = Assert.Single(third.NewIssues);
        Assert.Equal("m2", newIssue.MatchId);
        Assert.Equal(2, third.TotalMissingFiles);
        Assert.Contains("2 archived replay files are missing", third.Summary);

        // Fix the first file. The check is quiet and forgets the fixed issue.
        File.WriteAllBytes(file1, new byte[] { 1, 2, 3 });
        var fixedCheck = service.Check();
        Assert.False(fixedCheck.ShouldAlert);
        Assert.Equal(1, fixedCheck.TotalMissingFiles);

        // Remove it again. It is a new problem again and must alert.
        File.Delete(file1);
        var reappeared = service.Check();
        Assert.True(reappeared.ShouldAlert);
        var again = Assert.Single(reappeared.NewIssues);
        Assert.Equal("m1", again.MatchId);
        Assert.Equal(2, reappeared.TotalMissingFiles);
    }

    [Fact]
    public void Healthy_First_Check_Is_Quiet_And_Alerts_When_A_File_Disappears()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Healthy");
        Directory.CreateDirectory(sessionDir);
        var file = Path.Combine(sessionDir, "Game 01.replay");
        File.WriteAllBytes(file, new byte[] { 4, 5, 6 });

        db.InsertSession(NewSession("s1", "Healthy Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", file, "hash-ok"));
        var service = new ArchiveGuardService(db, settings);

        var healthy = service.Check();
        Assert.True(healthy.Enabled);
        Assert.False(healthy.ShouldAlert);
        Assert.Empty(healthy.NewIssues);
        Assert.Equal("Archive is healthy.", healthy.Summary);

        File.Delete(file);
        var missing = service.Check();
        Assert.True(missing.ShouldAlert);
        Assert.Equal("m1", Assert.Single(missing.NewIssues).MatchId);
    }

    [Fact]
    public void Missing_Session_Folder_Alerts_And_Reset_Clears_Remembered_Issues()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var goneDir = Path.Combine(archive, "Session Gone");
        db.InsertSession(NewSession("s1", "Gone Session", goneDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", Path.Combine(goneDir, "one.replay"), "hash-gone"));
        var service = new ArchiveGuardService(db, settings);

        var first = service.Check();
        Assert.True(first.ShouldAlert);
        Assert.Equal(1, first.TotalMissingFolders);
        Assert.Contains(first.NewIssues, i => i.Kind == "missing_folder" && i.SessionId == "s1");
        Assert.Contains(first.NewIssues, i => i.Kind == "missing_file" && i.MatchId == "m1");
        Assert.Contains("1 session folder is missing", first.Summary);

        Assert.False(service.Check().ShouldAlert);

        service.Reset();
        var afterReset = service.Check();
        Assert.True(afterReset.ShouldAlert);
        Assert.Equal(2, afterReset.NewIssues.Count);

        // With no issues, a reset check stays quiet.
        var cleanDir = Path.Combine(_dir, "clean-guard");
        var cleanDb = new DatabaseService(cleanDir);
        var cleanSettings = new SettingsService(cleanDb);
        var cleanService = new ArchiveGuardService(cleanDb, cleanSettings);
        cleanService.Reset();
        var clean = cleanService.Check();
        Assert.False(clean.ShouldAlert);
        Assert.Equal("Archive is healthy.", clean.Summary);
    }

    [Fact]
    public void Disabled_Setting_Returns_Disabled_Result_Without_Alerts()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Off");
        Directory.CreateDirectory(sessionDir);
        db.InsertSession(NewSession("s1", "Off Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", Path.Combine(sessionDir, "gone.replay"), "hash-off"));

        settings.Current.ArchiveGuardEnabled = false;
        settings.Save(settings.Current);
        var service = new ArchiveGuardService(db, settings);
        var off = service.Check();
        Assert.False(off.Enabled);
        Assert.False(off.ShouldAlert);
        Assert.Empty(off.NewIssues);
        Assert.Equal("Archive guard is off.", off.Summary);

        settings.Current.ArchiveGuardEnabled = true;
        settings.Save(settings.Current);
        var on = service.Check();
        Assert.True(on.Enabled);
        Assert.True(on.ShouldAlert);
        Assert.Single(on.NewIssues);
    }

    [Fact]
    public void Orphan_Files_And_Duplicate_Entries_Do_Not_Trigger_Alerts()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Dupes");
        Directory.CreateDirectory(sessionDir);
        var file = Path.Combine(sessionDir, "Game 01.replay");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var orphan = Path.Combine(archive, "orphan-guard.replay");
        File.WriteAllBytes(orphan, new byte[] { 7, 8, 9 });

        db.InsertSession(NewSession("s1", "Dupe Session", sessionDir));
        db.InsertMatch(NewMatch("m-old", "s1", "Game 1", file, "same-hash", "2026-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m-new", "s1", "Game 2", file, "SAME-HASH", "2026-01-01T11:00:00.0000000Z"));

        var service = new ArchiveGuardService(db, settings);
        var result = service.Check();
        Assert.True(result.Enabled);
        Assert.False(result.ShouldAlert);
        Assert.Empty(result.NewIssues);
        Assert.Empty(result.Issues);
        Assert.Equal(0, result.TotalIssues);
        Assert.Equal(1, result.DuplicateEntries);
        Assert.Equal(1, result.OrphanFiles);
        Assert.Equal("Archive is healthy.", result.Summary);
    }
}
