using System.IO;
using System.Security.Cryptography;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ReplayMirrorTests : IDisposable
{
    private readonly string _dir;

    public ReplayMirrorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-replay-mirror-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name, string archivePath, string startedUtc, string game = "fortnite") => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked Solo",
        StartedAtUtc = startedUtc,
        EndedAtUtc = startedUtc,
        Status = "completed",
        ArchivePath = archivePath,
        Notes = "",
        Game = game,
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label, string archivedPath) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = label,
        OriginalFileName = Path.GetFileName(archivedPath),
        OriginalFilePath = archivedPath,
        ArchivedFilePath = archivedPath,
        FileHash = "hash-" + id,
        FileSizeBytes = 0,
        RecordedAtUtc = "2027-01-02T04:00:00.0000000Z",
        CreatedAtUtc = "2027-01-02T04:00:00.0000000Z",
        Mode = "Ranked Solo"
    };

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static string WriteFile(string folder, string name, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Sync_Copies_Only_Replays_Into_Game_And_Session_Folders_And_Never_Clips()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        var clipsDir = Path.Combine(_dir, "clips");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Current.ClipFolders = new List<string> { clipsDir };
        settings.Save(settings.Current);

        var archive = settings.Current.ArchiveFolder;
        var fridayFolder = Path.Combine(archive, "Fortnite", "2026-12-31_20-00-00_Friday Ranked");
        var fridayOne = WriteFile(fridayFolder, "Friday Ranked - Game 01.replay", new byte[] { 1, 2, 3, 4, 5 });
        var fridayTwo = WriteFile(fridayFolder, "Friday Ranked - Game 02.replay", new byte[] { 9, 8, 7 });
        var saturdayFolder = Path.Combine(archive, "Fortnite", "2027-01-01_10-00-00_Saturday Duo");
        var saturdayOne = WriteFile(saturdayFolder, "Saturday Duo - Game 01.replay", new byte[] { 4, 4, 4, 4 });

        db.InsertSession(NewSession("s1", "Friday Ranked", fridayFolder, "2026-12-31T20:00:00.0000000Z"));
        db.InsertSession(NewSession("s2", "Saturday Duo", saturdayFolder, "2027-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", fridayOne));
        db.InsertMatch(NewMatch("m2", "s1", "Game 2", fridayTwo));
        db.InsertMatch(NewMatch("m3", "s2", "Game 1", saturdayOne));

        var clipPath = WriteFile(Path.Combine(clipsDir, "Smoke Game"), "smoke-clip.mp4", new byte[] { 7, 7, 7 });
        db.UpsertClip(new ClipRecord
        {
            Id = "clip1",
            FileName = "smoke-clip.mp4",
            FilePath = clipPath,
            FolderGroup = "Smoke Game",
            SourceRoot = clipsDir,
            FileSizeBytes = 3,
            CreatedAtUtc = "2027-01-02T04:00:00.0000000Z",
            ModifiedAtUtc = "2027-01-02T04:00:00.0000000Z"
        });

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        Assert.Equal("Nexus Replays", Path.GetFileName(service.DefaultFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        Assert.Equal(mirrorRoot, service.MirrorFolder);

        var before = service.GetStatus();
        Assert.False(before.HasSynced);
        Assert.Equal(mirrorRoot, before.Folder);
        Assert.Equal(service.DefaultFolder, before.DefaultFolder);
        Assert.False(service.ListMirror().RootExists);

        var first = service.SyncAll();

        Assert.True(first.Ok);
        Assert.Equal(0, first.Errors);
        Assert.Equal(3, first.ReplaysCopied);
        Assert.Equal(0, first.ReplaysSkipped);
        Assert.Equal(2, first.Sessions);
        Assert.Equal(3, first.TotalReplays);

        var copiedFriday = Path.Combine(mirrorRoot, "Fortnite", "2026-12-31_20-00-00_Friday Ranked", "Friday Ranked - Game 01.replay");
        var copiedFridayTwo = Path.Combine(mirrorRoot, "Fortnite", "2026-12-31_20-00-00_Friday Ranked", "Friday Ranked - Game 02.replay");
        var copiedSaturday = Path.Combine(mirrorRoot, "Fortnite", "2027-01-01_10-00-00_Saturday Duo", "Saturday Duo - Game 01.replay");
        Assert.True(File.Exists(copiedFriday));
        Assert.True(File.Exists(copiedFridayTwo));
        Assert.True(File.Exists(copiedSaturday));
        Assert.Equal(Sha256(fridayOne), Sha256(copiedFriday));
        Assert.Equal(Sha256(saturdayOne), Sha256(copiedSaturday));
        Assert.True(File.Exists(fridayOne));
        Assert.True(File.Exists(clipPath));
        Assert.False(Directory.Exists(Path.Combine(mirrorRoot, "_Clips")));
        Assert.Empty(Directory.GetFiles(mirrorRoot, "*.mp4", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(mirrorRoot, "*.mov", SearchOption.AllDirectories));
        Assert.All(Directory.GetFiles(mirrorRoot, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f) != ".nexus-mirror-status.json"),
            f => Assert.Equal(".replay", Path.GetExtension(f)));

        var second = service.SyncAll();
        Assert.True(second.Ok);
        Assert.Equal(0, second.ReplaysCopied);
        Assert.Equal(3, second.ReplaysSkipped);

        var status = service.GetStatus();
        Assert.True(status.HasSynced);
        Assert.True(status.FolderExists);
        Assert.Equal(2, status.Sessions);
        Assert.Equal(3, status.Replays);
        Assert.Equal(0, status.Errors);
        Assert.True(status.AutoSync);

        var list = service.ListMirror();
        Assert.True(list.RootExists);
        Assert.Equal(3, list.TotalReplays);
        Assert.Equal(2, list.Sessions.Count);
        var fridayGroup = list.Sessions.Single(g => g.FolderName == Path.Combine("Fortnite", "2026-12-31_20-00-00_Friday Ranked"));
        Assert.Equal("Friday Ranked", fridayGroup.SessionName);
        Assert.Equal(2, fridayGroup.Replays.Count);
        Assert.Contains(fridayGroup.Replays, r => r.Path == copiedFriday && r.SourcePath == fridayOne);

        var verify = service.VerifyCopies();
        Assert.True(verify.Ok);
        Assert.Equal(3, verify.OkCount);
        Assert.Equal(0, verify.MissingCount);
        Assert.Equal(0, verify.MismatchCount);

        var restore = service.TestRestore();
        Assert.True(restore.Ok);
        Assert.Equal(3, restore.Tested);
        Assert.Equal(0, restore.Failed);
        Assert.All(restore.Details, d => Assert.True(d.Ok));
    }

    [Fact]
    public void Verify_Detects_Changed_And_Missing_Copies_And_Test_Restore_Needs_Copies()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Save(settings.Current);

        var sessionFolder = Path.Combine(settings.Current.ArchiveFolder, "Fortnite", "2027-01-01_10-00-00_Mirror Test");
        var replayA = WriteFile(sessionFolder, "Mirror Test - Game 01.replay", new byte[] { 1, 1, 1 });
        var replayB = WriteFile(sessionFolder, "Mirror Test - Game 02.replay", new byte[] { 2, 2, 2 });
        db.InsertSession(NewSession("s1", "Mirror Test", sessionFolder, "2027-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", replayA));
        db.InsertMatch(NewMatch("m2", "s1", "Game 2", replayB));

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        var emptyTest = service.TestRestore();
        Assert.False(emptyTest.Ok);
        Assert.Equal(0, emptyTest.Tested);

        var sync = service.SyncAll();
        Assert.True(sync.Ok);
        Assert.Equal(2, sync.ReplaysCopied);
        Assert.Equal(2, sync.TotalReplays);

        var folder = Path.Combine(mirrorRoot, "Fortnite", "2027-01-01_10-00-00_Mirror Test");
        var copyA = Path.Combine(folder, "Mirror Test - Game 01.replay");
        var copyB = Path.Combine(folder, "Mirror Test - Game 02.replay");
        File.WriteAllBytes(copyA, new byte[] { 9, 9, 9, 9 });
        File.Delete(copyB);

        var verify = service.VerifyCopies();
        Assert.False(verify.Ok);
        Assert.Equal(1, verify.MismatchCount);
        Assert.Equal(1, verify.MissingCount);
        Assert.Contains(verify.Items, i => i.Status == "mismatch" && i.FileName == "Mirror Test - Game 01.replay");
        Assert.Contains(verify.Items, i => i.Status == "missing" && i.FileName == "Mirror Test - Game 02.replay");

        // A changed mirror copy is refreshed on the next sync and all sources stay untouched.
        var resync = service.SyncAll();
        Assert.True(resync.Ok);
        Assert.Equal(0, resync.ReplaysSkipped);
        Assert.Equal(2, resync.ReplaysCopied);
        Assert.Equal(Sha256(replayA), Sha256(copyA));
        Assert.Equal(Sha256(replayB), Sha256(copyB));

        // If a source disappears, a copy that still exists is reported but is not a failure.
        File.Delete(replayA);
        var afterSourceDelete = service.VerifyCopies();
        Assert.True(afterSourceDelete.Ok);
        Assert.Equal(1, afterSourceDelete.SourceMissingCount);
        Assert.Contains(afterSourceDelete.Items, i => i.Status == "source-missing" && i.FileName == "Mirror Test - Game 01.replay");
    }

    [Fact]
    public void Sessions_Without_Archive_Path_Get_Deterministic_Session_Folders_Without_Collisions()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Save(settings.Current);

        var sourceDir = Path.Combine(_dir, "source");
        var fileOne = WriteFile(sourceDir, "one.replay", new byte[] { 5, 5 });
        var fileTwo = WriteFile(sourceDir, "two.replay", new byte[] { 6, 6 });
        db.InsertSession(NewSession("abcd1111", "Same Name", "", "2027-01-01T10:00:00.0000000Z"));
        db.InsertSession(NewSession("abcd2222", "Same Name", "", "2027-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "abcd1111", "Game 1", fileOne));
        db.InsertMatch(NewMatch("m2", "abcd2222", "Game 1", fileTwo));

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        var sync = service.SyncAll();

        Assert.True(sync.Ok);
        Assert.Equal(2, sync.ReplaysCopied);
        var fortniteRoot = Path.Combine(mirrorRoot, "Fortnite");
        var dirs = Directory.GetDirectories(fortniteRoot).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(2, dirs.Count);
        Assert.All(dirs, d => Assert.StartsWith("2027-01-01_10-00-00_Same Name", d));
        Assert.NotEqual(dirs[0], dirs[1]);
        Assert.Contains(dirs, d => d!.Contains("abcd11"));
        Assert.Contains(dirs, d => d!.Contains("abcd22"));
    }

    [Fact]
    public void Mixed_Games_Use_Game_Then_Session_Folders_Under_Nexus_Replays_Root()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Save(settings.Current);

        var archive = settings.Current.ArchiveFolder;
        var fnFolder = Path.Combine(archive, "Fortnite", "2027-01-02_10-00-00_Fortnite Session");
        var fnReplay = WriteFile(fnFolder, "Fortnite Session - Game 01.replay", new byte[] { 1, 2, 3 });
        var valFolder = Path.Combine(archive, "Valorant", "2027-01-02_11-00-00_Valorant Session");
        var valReplay = WriteFile(valFolder, "Valorant Session - Game 01.replay", new byte[] { 4, 5, 6 });

        db.InsertSession(NewSession("sfn", "Fortnite Session", fnFolder, "2027-01-02T10:00:00.0000000Z"));
        db.InsertSession(NewSession("sval", "Valorant Session", valFolder, "2027-01-02T11:00:00.0000000Z", "valorant"));
        db.InsertMatch(NewMatch("mfn", "sfn", "Game 1", fnReplay));
        db.InsertMatch(NewMatch("mval", "sval", "Game 1", valReplay));

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        var sync = service.SyncAll();

        Assert.True(sync.Ok);
        Assert.Equal(2, sync.ReplaysCopied);
        Assert.Equal(2, sync.Sessions);
        var fortniteCopy = Path.Combine(mirrorRoot, "Fortnite", "2027-01-02_10-00-00_Fortnite Session", "Fortnite Session - Game 01.replay");
        var valorantCopy = Path.Combine(mirrorRoot, "Valorant", "2027-01-02_11-00-00_Valorant Session", "Valorant Session - Game 01.replay");
        Assert.True(File.Exists(fortniteCopy));
        Assert.True(File.Exists(valorantCopy));
        Assert.False(File.Exists(Path.Combine(mirrorRoot, "2027-01-02_10-00-00_Fortnite Session", "Fortnite Session - Game 01.replay")));
        Assert.Equal(Sha256(fnReplay), Sha256(fortniteCopy));
        Assert.Equal(Sha256(valReplay), Sha256(valorantCopy));

        var list = service.ListMirror();
        Assert.Equal(2, list.TotalReplays);
        Assert.Equal(2, list.Sessions.Count);
        Assert.Contains(list.Sessions, g => g.FolderName == Path.Combine("Fortnite", "2027-01-02_10-00-00_Fortnite Session") && g.SessionName == "Fortnite Session");
        Assert.Contains(list.Sessions, g => g.FolderName == Path.Combine("Valorant", "2027-01-02_11-00-00_Valorant Session") && g.SessionName == "Valorant Session");

        var verify = service.VerifyCopies();
        Assert.True(verify.Ok);
        Assert.Equal(2, verify.OkCount);
        var restore = service.TestRestore();
        Assert.True(restore.Ok);
        Assert.Equal(2, restore.Tested);
    }

    [Fact]
    public void Default_Folder_Is_Nexus_Replays_And_Legacy_Auto_Defaults_Switch()
    {
        var db = new DatabaseService(Path.Combine(_dir, "default-data"));
        var settings = new SettingsService(db);
        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        Assert.Equal("Nexus Replays", Path.GetFileName(service.DefaultFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        Assert.Equal(service.DefaultFolder, service.MirrorFolder);

        var parent = Path.GetDirectoryName(service.DefaultFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!;
        foreach (var legacyName in new[] { "Fortnite Replays Nexus", "Replays Nexus" })
        {
            settings.Current.ReplayMirrorFolder = Path.Combine(parent, legacyName);
            settings.Save(settings.Current);
            Assert.Equal(service.DefaultFolder, service.MirrorFolder);
        }

        settings.Current.ReplayMirrorFolder = service.DefaultFolder;
        settings.Save(settings.Current);
        Assert.Equal(service.DefaultFolder, service.MirrorFolder);

        var custom = Path.Combine(_dir, "Custom Mirror");
        settings.Current.ReplayMirrorFolder = custom;
        settings.Save(settings.Current);
        Assert.Equal(Path.GetFullPath(custom), service.MirrorFolder);
    }

    [Fact]
    public void ListMirror_Separates_Unused_Copies_And_RemoveOrphans_Only_Deletes_Inside_Mirror()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Save(settings.Current);

        var sessionFolder = Path.Combine(settings.Current.ArchiveFolder, "Fortnite", "2027-01-02_10-00-00_Orphan Test");
        var sourceReplay = WriteFile(sessionFolder, "Orphan Test - Game 01.replay", new byte[] { 1, 2, 3 });
        db.InsertSession(NewSession("s1", "Orphan Test", sessionFolder, "2027-01-02T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", sourceReplay));

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        var sync = service.SyncAll();
        Assert.True(sync.Ok);
        var activeCopy = Path.Combine(mirrorRoot, "Fortnite", "2027-01-02_10-00-00_Orphan Test", "Orphan Test - Game 01.replay");
        Assert.True(File.Exists(activeCopy));

        var ghostDir = Path.Combine(mirrorRoot, "Fortnite", "Deleted Session");
        var ghost = WriteFile(ghostDir, "ghost.replay", new byte[] { 4, 5, 6, 7 });
        var looseDir = Path.Combine(mirrorRoot, "Orphan Game");
        var loose = WriteFile(looseDir, "loose.replay", new byte[] { 8, 9 });
        var outside = WriteFile(_dir, "outside.replay", new byte[] { 10, 11, 12 });
        var clip = WriteFile(mirrorRoot, "not-a-replay.mp4", new byte[] { 13, 14 });

        var list = service.ListMirror();
        Assert.Equal(1, list.TotalReplays);
        Assert.Single(list.Sessions);
        Assert.Equal(2, list.OrphanCount);
        Assert.Equal(2, list.Orphans.Count);
        Assert.Equal(6L, list.OrphanBytes);
        Assert.Contains(list.Orphans, o => o.Path == ghost && o.FolderName == Path.Combine("Fortnite", "Deleted Session"));
        Assert.Contains(list.Orphans, o => o.Path == loose && o.FolderName == "Orphan Game");
        Assert.DoesNotContain(list.Orphans, o => o.Path == clip);

        var remove = service.RemoveOrphans(new[] { activeCopy, outside, ghost, loose, clip, Path.Combine(mirrorRoot, "..", "outside.replay") });
        Assert.False(remove.Ok);
        Assert.Equal(2, remove.Removed);
        Assert.Equal(4, remove.Failed);
        Assert.Equal(6L, remove.BytesFreed);
        Assert.False(File.Exists(ghost));
        Assert.False(File.Exists(loose));
        Assert.False(Directory.Exists(ghostDir));
        Assert.False(Directory.Exists(looseDir));
        Assert.True(File.Exists(activeCopy));
        Assert.True(File.Exists(sourceReplay));
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(clip));

        var after = service.ListMirror();
        Assert.Equal(0, after.OrphanCount);
        Assert.Equal(1, after.TotalReplays);
        Assert.Single(after.Sessions);
        Assert.True(service.VerifyCopies().Ok);
    }

    [Fact]
    public void Sync_Heals_Deleted_And_Changed_Copies_On_Disk()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Save(settings.Current);

        var sessionFolder = Path.Combine(settings.Current.ArchiveFolder, "Valorant", "2027-01-02_12-00-00_Heal Test");
        var sourceReplay = WriteFile(sessionFolder, "Heal Test - Game 01.replay", new byte[] { 1, 1, 2, 3 });
        db.InsertSession(NewSession("sv", "Heal Test", sessionFolder, "2027-01-02T12:00:00.0000000Z", "valorant"));
        db.InsertMatch(NewMatch("mv", "sv", "Game 1", sourceReplay));

        using var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        Assert.True(service.SyncAll().Ok);
        var copy = Path.Combine(mirrorRoot, "Valorant", "2027-01-02_12-00-00_Heal Test", "Heal Test - Game 01.replay");
        File.Delete(copy);
        var healed = service.SyncAll();
        Assert.True(healed.Ok);
        Assert.Equal(1, healed.ReplaysCopied);
        Assert.True(File.Exists(copy));

        File.WriteAllBytes(copy, new byte[] { 9, 9 });
        var repaired = service.SyncAll();
        Assert.True(repaired.Ok);
        Assert.Equal(1, repaired.ReplaysCopied);
        Assert.Equal(Sha256(sourceReplay), Sha256(copy));
    }

    [Fact]
    public void Open_And_Reveal_Reject_Missing_Files()
    {
        var missing = Path.Combine(_dir, "missing.replay");
        Assert.Throws<InvalidOperationException>(() => ReplayMirrorService.OpenWithShell(missing));
        Assert.Throws<InvalidOperationException>(() => ReplayMirrorService.OpenWithShell(""));
        Assert.Throws<InvalidOperationException>(() => ReplayMirrorService.RevealInExplorer(missing));
        Assert.Throws<InvalidOperationException>(() => ReplayMirrorService.RevealInExplorer(""));
    }
}
