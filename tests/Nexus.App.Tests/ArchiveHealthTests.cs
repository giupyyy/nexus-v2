using System.IO;
using System.Security.Cryptography;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ArchiveHealthTests : IDisposable
{
    private readonly string _dir;

    public ArchiveHealthTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-archive-health-" + Guid.NewGuid().ToString("N"));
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

    private static MatchRecord NewMatch(string id, string sessionId, string label, string archivedPath, string hash = "", string createdAtUtc = "") => new()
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

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    [Fact]
    public void Clean_Archive_Scans_Ok_And_Counts_Files_And_Bytes()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Clean");
        Directory.CreateDirectory(sessionDir);
        var file = Path.Combine(sessionDir, "Game 01.replay");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5 });

        db.InsertSession(NewSession("s1", "Clean Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", file, "hash-clean"));

        var report = new ArchiveHealthService(db, settings).Scan();

        Assert.True(report.Ok);
        Assert.Equal(1, report.TotalMatches);
        Assert.Equal(1, report.ExistingFiles);
        Assert.Equal(0, report.MissingFiles);
        Assert.Equal(0, report.MissingFolders);
        Assert.Equal(0, report.DuplicateEntries);
        Assert.Equal(0, report.OrphanFiles);
        Assert.Equal(5, report.ArchiveBytes);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void Missing_File_Is_Reported_And_Relink_Updates_Path_Size_And_Hash()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Moved");
        Directory.CreateDirectory(sessionDir);
        var missingPath = Path.Combine(sessionDir, "Game 01 - missing.replay");
        var movedDir = Path.Combine(_dir, "Moved");
        Directory.CreateDirectory(movedDir);
        var movedPath = Path.Combine(movedDir, "moved.replay");
        File.WriteAllBytes(movedPath, new byte[] { 9, 8, 7, 6 });

        db.InsertSession(NewSession("s1", "Moved Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", missingPath, "old-hash"));

        var service = new ArchiveHealthService(db, settings);
        var before = service.Scan();
        Assert.False(before.Ok);
        Assert.Equal(1, before.MissingFiles);
        var issue = Assert.Single(before.Issues, i => i.Kind == "missing_file");
        Assert.Equal("m1", issue.MatchId);
        Assert.Equal("Moved Session", issue.SessionName);
        Assert.True(issue.CanRelink);
        Assert.True(issue.CanRemove);

        Assert.True(service.Relink("m1", movedPath));
        var updated = db.GetMatchById("m1")!;
        Assert.Equal(Path.GetFullPath(movedPath), updated.ArchivedFilePath);
        Assert.Equal(4, updated.FileSizeBytes);
        Assert.Equal(Sha256(movedPath), updated.FileHash);

        var after = service.Scan();
        Assert.True(after.Ok);
        Assert.Equal(0, after.MissingFiles);
        Assert.Equal(1, after.ExistingFiles);
        Assert.Equal(4, after.ArchiveBytes);

        Assert.Throws<InvalidOperationException>(() => service.Relink("m1", Path.Combine(movedDir, "wrong.txt")));
        Assert.Throws<InvalidOperationException>(() => service.Relink("missing-match", movedPath));
        Assert.Throws<InvalidOperationException>(() => service.Relink("m1", Path.Combine(movedDir, "not-there.replay")));
    }

    [Fact]
    public void Remove_Missing_Entry_Can_Be_Undone()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Dead");
        Directory.CreateDirectory(sessionDir);
        db.InsertSession(NewSession("s1", "Dead Entry Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", Path.Combine(sessionDir, "gone.replay"), "hash-gone"));

        var service = new ArchiveHealthService(db, settings);
        Assert.Equal(1, service.Scan().MissingFiles);

        var undoId = service.RemoveEntry("m1");
        Assert.NotNull(undoId);
        Assert.Null(db.GetMatchById("m1"));
        Assert.Empty(db.GetMatches());

        var restored = db.RestoreDeleted(undoId!);
        Assert.True(restored.Ok, restored.Message);
        Assert.NotNull(db.GetMatchById("m1"));
        Assert.Null(service.RemoveEntry(""));
    }

    [Fact]
    public void Duplicate_Hash_Flags_Later_Entry_Only()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session Dupes");
        Directory.CreateDirectory(sessionDir);
        var file = Path.Combine(sessionDir, "Game 01.replay");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });

        db.InsertSession(NewSession("s1", "Dupe Session", sessionDir));
        db.InsertMatch(NewMatch("m-old", "s1", "Game 1", file, "same-hash", "2026-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m-new", "s1", "Game 2", file, "SAME-HASH", "2026-01-01T11:00:00.0000000Z"));

        var report = new ArchiveHealthService(db, settings).Scan();
        Assert.False(report.Ok);
        Assert.Equal(1, report.DuplicateEntries);
        var issue = Assert.Single(report.Issues, i => i.Kind == "duplicate_entry");
        Assert.Equal("m-new", issue.MatchId);
        Assert.True(issue.CanRemove);
        Assert.False(issue.CanRelink);
        Assert.Contains("Game 1", issue.Detail);
    }

    [Fact]
    public void Orphan_Replay_Files_Are_Reported_Without_Making_Scan_Fail()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var orphanDir = Path.Combine(archive, "Fortnite", "Old Folder");
        Directory.CreateDirectory(orphanDir);
        var orphan = Path.Combine(orphanDir, "orphan.replay");
        File.WriteAllBytes(orphan, new byte[] { 4, 5, 6, 7 });

        var report = new ArchiveHealthService(db, settings).Scan();
        Assert.True(report.Ok);
        Assert.Equal(1, report.OrphanFiles);
        var issue = Assert.Single(report.Issues, i => i.Kind == "orphan_file");
        Assert.Equal(Path.GetFullPath(orphan), issue.Path);
        Assert.Equal("Not linked to any match.", issue.Detail);
        Assert.False(issue.CanRelink);
        Assert.False(issue.CanRemove);
    }

    [Fact]
    public void Missing_Session_Folder_Is_Reported_Once()
    {
        var db = new DatabaseService(_dir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var goneDir = Path.Combine(archive, "Session Gone");
        db.InsertSession(NewSession("s1", "Gone Session", goneDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", Path.Combine(goneDir, "one.replay"), "hash-1"));
        db.InsertMatch(NewMatch("m2", "s1", "Game 2", Path.Combine(goneDir, "two.replay"), "hash-2"));

        var report = new ArchiveHealthService(db, settings).Scan();
        Assert.False(report.Ok);
        Assert.Equal(1, report.MissingFolders);
        Assert.Equal(2, report.MissingFiles);
        var folderIssue = Assert.Single(report.Issues, i => i.Kind == "missing_folder");
        Assert.Equal("s1", folderIssue.SessionId);
        Assert.Equal("Gone Session", folderIssue.Label);
        Assert.False(folderIssue.CanRemove);
    }
}
