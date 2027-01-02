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

    private static string WriteReplay(string folder, string name, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Sync_Copies_Replays_Into_Session_Folders_And_Clips_Into_Clips_Folder()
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
        var fridayOne = WriteReplay(fridayFolder, "Friday Ranked - Game 01.replay", new byte[] { 1, 2, 3, 4, 5 });
        var fridayTwo = WriteReplay(fridayFolder, "Friday Ranked - Game 02.replay", new byte[] { 9, 8, 7 });
        var saturdayFolder = Path.Combine(archive, "Fortnite", "2027-01-01_10-00-00_Saturday Duo");
        var saturdayOne = WriteReplay(saturdayFolder, "Saturday Duo - Game 01.replay", new byte[] { 4, 4, 4, 4 });

        db.InsertSession(NewSession("s1", "Friday Ranked", fridayFolder, "2026-12-31T20:00:00.0000000Z"));
        db.InsertSession(NewSession("s2", "Saturday Duo", saturdayFolder, "2027-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", fridayOne));
        db.InsertMatch(NewMatch("m2", "s1", "Game 2", fridayTwo));
        db.InsertMatch(NewMatch("m3", "s2", "Game 1", saturdayOne));

        var clipPath = WriteReplay(Path.Combine(clipsDir, "Smoke Game"), "smoke-clip.mp4", new byte[] { 7, 7, 7 });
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
        Assert.EndsWith("Fortnite Replays Nexus", service.DefaultFolder);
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
        Assert.Equal(1, first.ClipsCopied);
        Assert.Equal(2, first.Sessions);
        Assert.Equal(3, first.TotalReplays);
        Assert.Equal(1, first.TotalClips);

        var copiedFriday = Path.Combine(mirrorRoot, "2026-12-31_20-00-00_Friday Ranked", "Friday Ranked - Game 01.replay");
        var copiedFridayTwo = Path.Combine(mirrorRoot, "2026-12-31_20-00-00_Friday Ranked", "Friday Ranked - Game 02.replay");
        var copiedSaturday = Path.Combine(mirrorRoot, "2027-01-01_10-00-00_Saturday Duo", "Saturday Duo - Game 01.replay");
        var copiedClip = Path.Combine(mirrorRoot, "_Clips", "Smoke Game", "smoke-clip.mp4");
        Assert.True(File.Exists(copiedFriday));
        Assert.True(File.Exists(copiedFridayTwo));
        Assert.True(File.Exists(copiedSaturday));
        Assert.True(File.Exists(copiedClip));
        Assert.Equal(Sha256(fridayOne), Sha256(copiedFriday));
        Assert.Equal(Sha256(saturdayOne), Sha256(copiedSaturday));
        Assert.Equal(Sha256(clipPath), Sha256(copiedClip));
        Assert.True(File.Exists(fridayOne));
        Assert.True(File.Exists(clipPath));

        var second = service.SyncAll();
        Assert.True(second.Ok);
        Assert.Equal(0, second.ReplaysCopied);
        Assert.Equal(3, second.ReplaysSkipped);
        Assert.Equal(0, second.ClipsCopied);
        Assert.Equal(1, second.ClipsSkipped);

        var status = service.GetStatus();
        Assert.True(status.HasSynced);
        Assert.True(status.FolderExists);
        Assert.Equal(2, status.Sessions);
        Assert.Equal(3, status.Replays);
        Assert.Equal(1, status.Clips);
        Assert.Equal(0, status.Errors);
        Assert.True(status.IncludesClips);
        Assert.True(status.AutoSync);

        var list = service.ListMirror();
        Assert.True(list.RootExists);
        Assert.Equal(3, list.TotalReplays);
        Assert.Equal(1, list.TotalClips);
        Assert.Equal(2, list.Sessions.Count);
        var fridayGroup = list.Sessions.Single(g => g.FolderName == "2026-12-31_20-00-00_Friday Ranked");
        Assert.Equal("Friday Ranked", fridayGroup.SessionName);
        Assert.Equal(2, fridayGroup.Replays.Count);
        Assert.Contains(fridayGroup.Replays, r => r.Path == copiedFriday && r.SourcePath == fridayOne);
        Assert.Equal("smoke-clip.mp4", list.Clips[0].FileName);

        var verify = service.VerifyCopies();
        Assert.True(verify.Ok);
        Assert.Equal(4, verify.OkCount);
        Assert.Equal(0, verify.MissingCount);
        Assert.Equal(0, verify.MismatchCount);

        var restore = service.TestRestore();
        Assert.True(restore.Ok);
        Assert.Equal(4, restore.Tested);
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
        settings.Current.ReplayMirrorClips = false;
        settings.Save(settings.Current);

        var sessionFolder = Path.Combine(settings.Current.ArchiveFolder, "Fortnite", "2027-01-01_10-00-00_Mirror Test");
        var replayA = WriteReplay(sessionFolder, "Mirror Test - Game 01.replay", new byte[] { 1, 1, 1 });
        var replayB = WriteReplay(sessionFolder, "Mirror Test - Game 02.replay", new byte[] { 2, 2, 2 });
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
        Assert.Equal(0, sync.TotalClips);

        var folder = Path.Combine(mirrorRoot, "2027-01-01_10-00-00_Mirror Test");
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
        var fileOne = WriteReplay(sourceDir, "one.replay", new byte[] { 5, 5 });
        var fileTwo = WriteReplay(sourceDir, "two.replay", new byte[] { 6, 6 });
        db.InsertSession(NewSession("abcd1111", "Same Name", "", "2027-01-01T10:00:00.0000000Z"));
        db.InsertSession(NewSession("abcd2222", "Same Name", "", "2027-01-01T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("m1", "abcd1111", "Game 1", fileOne));
        db.InsertMatch(NewMatch("m2", "abcd2222", "Game 1", fileTwo));

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        var sync = service.SyncAll();

        Assert.True(sync.Ok);
        Assert.Equal(2, sync.ReplaysCopied);
        var dirs = Directory.GetDirectories(mirrorRoot).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(2, dirs.Count);
        Assert.All(dirs, d => Assert.StartsWith("2027-01-01_10-00-00_Same Name", d));
        Assert.NotEqual(dirs[0], dirs[1]);
        Assert.Contains(dirs, d => d!.Contains("abcd11"));
        Assert.Contains(dirs, d => d!.Contains("abcd22"));
    }

    [Fact]
    public void Mixed_Games_Use_Game_Then_Session_Folders_Under_Replays_Root()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Current.ReplayMirrorClips = false;
        settings.Save(settings.Current);

        var archive = settings.Current.ArchiveFolder;
        var fnFolder = Path.Combine(archive, "Fortnite", "2027-01-02_10-00-00_Fortnite Session");
        var fnReplay = WriteReplay(fnFolder, "Fortnite Session - Game 01.replay", new byte[] { 1, 2, 3 });
        var valFolder = Path.Combine(archive, "Valorant", "2027-01-02_11-00-00_Valorant Session");
        var valReplay = WriteReplay(valFolder, "Valorant Session - Game 01.replay", new byte[] { 4, 5, 6 });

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
    public void Default_Folder_Switches_To_Replays_Nexus_When_Other_Game_Replays_Exist()
    {
        var db = new DatabaseService(Path.Combine(_dir, "default-data"));
        var settings = new SettingsService(db);
        var sourceDir = Path.Combine(_dir, "default-source");
        var fnReplay = WriteReplay(sourceDir, "fn.replay", new byte[] { 1 });
        db.InsertSession(NewSession("sfn", "Fortnite Session", "", "2027-01-02T10:00:00.0000000Z"));
        db.InsertMatch(NewMatch("mfn", "sfn", "Game 1", fnReplay));

        var service = new ReplayMirrorService(db, settings, new ClipLibraryService(db, settings));
        Assert.Equal("Fortnite Replays Nexus", Path.GetFileName(service.DefaultFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        Assert.Equal(service.DefaultFolder, service.MirrorFolder);

        // Saving the default Fortnite folder must still switch when another game's replay appears.
        settings.Current.ReplayMirrorFolder = service.DefaultFolder;
        settings.Save(settings.Current);

        var valReplay = WriteReplay(sourceDir, "val.replay", new byte[] { 2 });
        db.InsertSession(NewSession("sval", "Valorant Session", "", "2027-01-02T11:00:00.0000000Z", "valorant"));
        db.InsertMatch(NewMatch("mval", "sval", "Game 1", valReplay));

        Assert.Equal("Replays Nexus", Path.GetFileName(service.DefaultFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        Assert.Equal("Replays Nexus", Path.GetFileName(service.MirrorFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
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
