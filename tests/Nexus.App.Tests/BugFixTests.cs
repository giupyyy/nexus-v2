using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class BugFixTests : IDisposable
{
    private readonly string _dir;
    private readonly DatabaseService _db;

    public BugFixTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-bugfix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _db = new DatabaseService(Path.Combine(_dir, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name, string status = "completed", string game = "fortnite") => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked",
        StartedAtUtc = "2027-01-02T10:00:00.0000000Z",
        EndedAtUtc = status == "completed" ? "2027-01-02T11:00:00.0000000Z" : null,
        Status = status,
        ArchivePath = "",
        Notes = "",
        Game = game,
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string? archivedPath = null) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = "Manual Match 1",
        OriginalFileName = archivedPath == null ? "" : "replay.replay",
        OriginalFilePath = archivedPath == null ? "" : @"C:\demos\replay.replay",
        ArchivedFilePath = archivedPath ?? "",
        FileHash = archivedPath == null ? "manual-" + id : "hash-" + id,
        FileSizeBytes = 0,
        RecordedAtUtc = "2027-01-02T10:10:00.0000000Z",
        CreatedAtUtc = "2027-01-02T10:10:00.0000000Z",
        DurationSeconds = 600,
        Mode = "Ranked"
    };

    private static ClipRecord NewClip(string id, string filePath) => new()
    {
        Id = id,
        FileName = Path.GetFileName(filePath),
        FilePath = filePath,
        FolderGroup = "Clips",
        SourceRoot = Path.GetDirectoryName(filePath) ?? "",
        FileSizeBytes = 10,
        CreatedAtUtc = "2027-01-02T10:20:00.0000000Z",
        ModifiedAtUtc = "2027-01-02T10:20:00.0000000Z",
        Tags = "",
        Notes = ""
    };

    [Fact]
    public void ArchiveHealth_Ignores_Manual_Matches_With_No_Replay_File()
    {
        _db.InsertSession(NewSession("s1", "Manual Session"));
        _db.InsertMatch(NewMatch("m1", "s1"));
        var report = new ArchiveHealthService(_db, new SettingsService(_db)).Scan();

        Assert.Equal(0, report.TotalMatches);
        Assert.Equal(0, report.MissingFiles);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void Manual_Match_Validation_Failure_Does_Not_Leave_An_Empty_Session()
    {
        var service = new ManualTrackingService(_db, new SettingsService(_db));
        Assert.Throws<InvalidOperationException>(() => service.Create(new ManualMatchRequest
        {
            SessionName = "Rejected Session",
            Game = "Apex Legends",
            Eliminations = -1
        }));
        Assert.Empty(_db.GetSessions());
    }

    [Fact]
    public void Duplicate_Replay_Import_Does_Not_Create_An_Empty_Session_Or_Folder()
    {
        var settings = new SettingsService(_db);
        settings.Current.ArchiveFolder = Path.Combine(_dir, "Replays");
        settings.Current.ReplaySourceFolder = "";
        settings.Save(settings.Current);
        using var watcher = new ReplayWatcherService(_db, settings, new TournamentService(_db));
        var source = Path.Combine(_dir, "duplicate.replay");
        File.WriteAllBytes(source, new byte[] { 9, 8, 7, 6, 5, 4 });

        var first = watcher.ImportReplays(new List<string> { source });
        var sessionsAfterFirst = _db.GetSessions().Count;
        Assert.Single(first);
        Assert.Equal(1, sessionsAfterFirst);

        var second = watcher.ImportReplays(new List<string> { source }, null, "Should Not Exist", out var duplicates);
        Assert.Empty(second);
        Assert.Single(duplicates);
        Assert.Single(_db.GetSessions());
        Assert.DoesNotContain(_db.GetSessions(), s => s.Name == "Should Not Exist");
    }

    [Fact]
    public void Merge_Moves_Session_Clips_And_Undo_Restores_Their_Session()
    {
        _db.InsertSession(NewSession("s1", "Source"));
        _db.InsertSession(NewSession("s2", "Target"));
        var clip = NewClip("c1", Path.Combine(_dir, "clips", "ace.mp4"));
        clip.SessionId = "s1";
        _db.UpsertClip(clip);

        var organizer = new SessionOrganizerService(_db);
        var merged = organizer.Merge("s1", "s2");
        Assert.Equal("s2", _db.GetClips().Single(c => c.Id == "c1").SessionId);

        organizer.Undo(merged.UndoId);
        Assert.Equal("s1", _db.GetClips().Single(c => c.Id == "c1").SessionId);
    }

    [Fact]
    public void Move_Items_Carries_Linked_Clips_And_Undo_Restores_Them()
    {
        _db.InsertSession(NewSession("s1", "Source"));
        _db.InsertSession(NewSession("s2", "Target"));
        _db.InsertMatch(NewMatch("m1", "s1"));
        var clip = NewClip("c1", Path.Combine(_dir, "clips", "clutch.mp4"));
        clip.SessionId = "s1";
        clip.MatchId = "m1";
        _db.UpsertClip(clip);

        var organizer = new SessionOrganizerService(_db);
        var moved = organizer.MoveItems("s1", "s2", null, new[] { "m1" }, null);
        Assert.Equal("s2", _db.GetClips().Single(c => c.Id == "c1").SessionId);

        organizer.Undo(moved.UndoId);
        Assert.Equal("s1", _db.GetClips().Single(c => c.Id == "c1").SessionId);
        Assert.Equal("m1", _db.GetClips().Single(c => c.Id == "c1").MatchId);
    }

    [Fact]
    public void Explicit_Unlink_Removes_Tracked_And_Session_Links_And_Stays_Unlinked()
    {
        _db.InsertSession(NewSession("s1", "Valorant Night", game: "valorant"));
        var clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(clipsDir);
        var settings = new SettingsService(_db);
        settings.Current.ClipFolders = new List<string> { clipsDir };
        settings.Save(settings.Current);
        var clip = NewClip("c1", Path.Combine(clipsDir, "ace.mp4"));
        clip.SessionId = "s1";
        clip.TrackedMatchId = "tm1";
        _db.UpsertClip(clip);
        var library = new ClipLibraryService(_db, settings);

        // Editing metadata keeps an automatic link.
        library.UpdateClip("c1", null, true, "clutch", "note");
        var kept = _db.GetClips().Single(c => c.Id == "c1");
        Assert.Equal("s1", kept.SessionId);
        Assert.Equal("tm1", kept.TrackedMatchId);

        // The explicit Remove link action clears it and blocks auto-relinking.
        library.UpdateClip("c1", null, true, "clutch", "note", unlink: true);
        var cleared = _db.GetClips().Single(c => c.Id == "c1");
        Assert.Null(cleared.SessionId);
        Assert.Null(cleared.TrackedMatchId);
        Assert.Null(cleared.MatchId);
        Assert.True(cleared.LinkExcluded);
    }

    [Fact]
    public void Restoring_A_Deleted_Match_Restores_Its_Clip_Link()
    {
        _db.InsertSession(NewSession("s1", "Fortnite Night"));
        _db.InsertMatch(NewMatch("m1", "s1", Path.Combine(_dir, "replay.replay")));
        var clip = NewClip("c1", Path.Combine(_dir, "clips", "linked.mp4"));
        clip.SessionId = "s1";
        clip.MatchId = "m1";
        _db.UpsertClip(clip);

        var undoId = _db.DeleteMatch("m1");
        Assert.NotNull(undoId);
        var restored = _db.RestoreDeleted(undoId!);

        Assert.True(restored.Ok);
        var restoredClip = _db.GetClips().Single(c => c.Id == "c1");
        Assert.Equal("m1", restoredClip.MatchId);
        Assert.Equal("s1", restoredClip.SessionId);
    }
}
