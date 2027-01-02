using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class SessionBundleTests : IDisposable
{
    private readonly List<string> _dirs = new();

    private string NewDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"nexus-session-bundle-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static SessionRecord NewSession(string id, string name, string archivePath) => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked",
        StartedAtUtc = "2027-01-02T10:00:00.0000000Z",
        EndedAtUtc = "2027-01-02T11:00:00.0000000Z",
        Status = "completed",
        ArchivePath = archivePath,
        Notes = "Session description",
        Game = "fortnite",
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
        FileSizeBytes = File.Exists(archivedPath) ? new FileInfo(archivedPath).Length : 0,
        RecordedAtUtc = "2027-01-02T10:15:00.0000000Z",
        CreatedAtUtc = "2027-01-02T10:20:00.0000000Z",
        Mode = "Ranked",
        Placement = 3,
        Eliminations = 7,
        Deaths = 2,
        Assists = 4,
        DamageDealt = 1234,
        DamageTaken = 900,
        DropSpot = "Tilted",
        Tags = "clutch",
        Notes = "Great endgame"
    };

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private (DatabaseService Db, SettingsService Settings, SessionRecord Session, MatchRecord Match, string ReplayPath, string ClipPath, string SourceArchive) CreateSourceFixture(string tag)
    {
        var dir = NewDir(tag);
        var db = new DatabaseService(Path.Combine(dir, "data"));
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Fortnite", "2027-01-02_10-00-00_Review Session");
        Directory.CreateDirectory(sessionDir);
        var replayPath = Path.Combine(sessionDir, "Review Session - Game 01.replay");
        File.WriteAllBytes(replayPath, Encoding.UTF8.GetBytes("replay-bytes-for-bundle"));
        db.InsertSession(NewSession("s1", "Review Session", sessionDir));
        var match = NewMatch("m1", "s1", "Game 1", replayPath);
        db.InsertMatch(match);
        db.InsertSessionNote("s1", "Clutch round at the end");

        var repo = new TrackingRepository(db);
        Assert.True(repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "trk1",
            Game = "fortnite",
            ExternalId = "external-1",
            SessionId = "s1",
            Mode = "Ranked",
            Map = "Battle Royale",
            Agent = "Solo",
            Kills = 7,
            Deaths = 2,
            Assists = 4,
            Placement = 3,
            Score = 2200,
            Win = false,
            StartedAtUtc = "2027-01-02T10:15:00.0000000Z",
            EndedAtUtc = "2027-01-02T10:35:00.0000000Z",
            Source = "auto",
            Label = "Tracked Game 1",
            Notes = "tracked note",
            IsFavorite = true
        }));

        var clipDir = Path.Combine(dir, "source-clips");
        Directory.CreateDirectory(clipDir);
        var clipPath = Path.Combine(clipDir, "clip.mp4");
        File.WriteAllBytes(clipPath, new byte[] { 1, 2, 3, 4, 5, 6 });
        db.UpsertClip(new ClipRecord
        {
            Id = "clip1",
            FileName = "clip.mp4",
            FilePath = clipPath,
            FolderGroup = "Review Session",
            SourceRoot = clipDir,
            FileSizeBytes = 6,
            CreatedAtUtc = "2027-01-02T10:16:00.0000000Z",
            ModifiedAtUtc = "2027-01-02T10:16:00.0000000Z",
            MatchId = "m1",
            IsFavorite = true,
            Tags = "ace",
            Notes = "clip note"
        });

        return (db, settings, NewSession("s1", "Review Session", sessionDir), match, replayPath, clipPath, dir);
    }

    [Fact]
    public void Export_And_Preview_Contain_One_Session_With_Files_And_No_Local_Paths()
    {
        var f = CreateSourceFixture("export");
        var bundle = Path.Combine(Path.GetDirectoryName(f.Db.DatabasePath)!, "review.nexus-session.zip");
        var service = new SessionBundleService(f.Db, f.Settings, new ClipLibraryService(f.Db, f.Settings));

        var export = service.Export("s1", bundle, includeReplays: true, includeClips: true, "0.16.0");

        Assert.True(export.Ok);
        Assert.True(File.Exists(bundle));
        Assert.True(export.Bytes > 0);
        Assert.Equal("Review Session", export.SessionName);
        Assert.Equal(1, export.Matches);
        Assert.Equal(1, export.Tracked);
        Assert.Equal(1, export.Notes);
        Assert.Equal(1, export.Replays);
        Assert.Equal(1, export.Clips);

        using (var zip = ZipFile.OpenRead(bundle))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("manifest.json", names);
            Assert.Contains("summary.txt", names);
            Assert.Contains(names, n => n.StartsWith("replays/") && n.EndsWith(".replay"));
            Assert.Contains(names, n => n.StartsWith("clips/") && n.EndsWith(".mp4"));
            using var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open(), Encoding.UTF8);
            var manifest = reader.ReadToEnd();
            Assert.Contains("\"kind\": \"nexus-session\"", manifest);
            Assert.DoesNotContain(f.ReplayPath.Replace("\\", "\\\\"), manifest);
            Assert.DoesNotContain(f.ClipPath.Replace("\\", "\\\\"), manifest);
            Assert.False(manifest.Contains("apiKey", StringComparison.OrdinalIgnoreCase));
            using var summaryReader = new StreamReader(zip.GetEntry("summary.txt")!.Open(), Encoding.UTF8);
            var summary = summaryReader.ReadToEnd();
            Assert.Contains("Review Session", summary);
            Assert.Contains("Game 1", summary);
            Assert.Contains("Clutch round at the end", summary);
        }

        var preview = service.Preview(bundle);
        Assert.True(preview.Valid, preview.Message);
        Assert.Equal("Review Session", preview.SessionName);
        Assert.Equal("fortnite", preview.Game);
        Assert.Equal("0.16.0", preview.AppVersion);
        Assert.Equal(1, preview.Matches);
        Assert.Equal(1, preview.Tracked);
        Assert.Equal(1, preview.Notes);
        Assert.Equal(1, preview.ReplayFiles);
        Assert.Equal(1, preview.IncludedReplayFiles);
        Assert.Equal(1, preview.ClipFiles);
        Assert.Equal(1, preview.IncludedClipFiles);
        Assert.True(preview.IncludeReplays);
        Assert.True(preview.IncludeClips);
    }

    [Fact]
    public void Export_Without_Files_Includes_Only_Data()
    {
        var f = CreateSourceFixture("export-data");
        var bundle = Path.Combine(Path.GetDirectoryName(f.Db.DatabasePath)!, "data-only.nexus-session.zip");
        var service = new SessionBundleService(f.Db, f.Settings);

        var export = service.Export("s1", bundle, includeReplays: false, includeClips: false, "0.16.0");
        Assert.True(export.Ok);
        Assert.Equal(0, export.Replays);
        Assert.Equal(0, export.Clips);

        using (var zip = ZipFile.OpenRead(bundle))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Equal(2, names.Count);
            Assert.Contains("manifest.json", names);
            Assert.Contains("summary.txt", names);
        }
        var preview = service.Preview(bundle);
        Assert.True(preview.Valid, preview.Message);
        Assert.Equal(0, preview.IncludedReplayFiles);
        Assert.Equal(0, preview.IncludedClipFiles);
        Assert.Equal(1, preview.Matches);
    }

    [Fact]
    public void Import_Creates_New_Session_Ids_And_Restores_Replay_Clip_Note_And_Tracked_Match()
    {
        var f = CreateSourceFixture("import-src");
        var bundle = Path.Combine(Path.GetDirectoryName(f.Db.DatabasePath)!, "review.nexus-session.zip");
        new SessionBundleService(f.Db, f.Settings).Export("s1", bundle, includeReplays: true, includeClips: true, "0.16.0");

        var destDir = NewDir("import-dest");
        var destDb = new DatabaseService(Path.Combine(destDir, "data"));
        var destSettings = new SettingsService(destDb);
        var destArchive = destSettings.Current.ArchiveFolder;
        var destClips = Path.Combine(destDir, "imported-clips");
        var service = new SessionBundleService(destDb, destSettings);

        var result = service.Import(bundle, includeReplays: true, includeClips: true, destArchive, destClips);

        Assert.True(result.Ok, result.Message);
        Assert.NotEqual("s1", result.SessionId);
        Assert.Equal("Review Session", result.SessionName);
        Assert.Equal(1, result.Matches);
        Assert.Equal(1, result.Tracked);
        Assert.Equal(1, result.Notes);
        Assert.Equal(1, result.Replays);
        Assert.Equal(1, result.Clips);
        Assert.Empty(result.Warnings);

        var session = Assert.Single(destDb.GetSessions());
        Assert.Equal(result.SessionId, session.Id);
        Assert.Equal("Review Session", session.Name);
        Assert.Equal("fortnite", session.Game);
        Assert.Equal("Session description", session.Notes);
        Assert.True(session.ArchivePath.StartsWith(destArchive, StringComparison.OrdinalIgnoreCase));

        var match = Assert.Single(destDb.GetMatches(session.Id));
        Assert.NotEqual("m1", match.Id);
        Assert.Equal(result.SessionId, match.SessionId);
        Assert.Equal("Game 1", match.Label);
        Assert.Equal(3, match.Placement);
        Assert.Equal(7, match.Eliminations);
        Assert.Equal(2, match.Deaths);
        Assert.Equal(4, match.Assists);
        Assert.Equal(1234, match.DamageDealt);
        Assert.Equal("Tilted", match.DropSpot);
        Assert.Equal("clutch", match.Tags);
        Assert.Equal("Great endgame", match.Notes);
        Assert.True(match.ArchivedFilePath.StartsWith(destArchive, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(match.ArchivedFilePath));
        Assert.Equal(File.ReadAllBytes(f.ReplayPath), File.ReadAllBytes(match.ArchivedFilePath));
        Assert.Equal(Sha256(match.ArchivedFilePath), match.FileHash);

        var notes = destDb.GetSessionNotes(result.SessionId);
        var note = Assert.Single(notes);
        Assert.Equal("Clutch round at the end", note.Text);
        Assert.NotEqual(result.SessionId, note.Id);

        var tracked = new TrackingRepository(destDb).GetTrackedMatches(null, 100)
            .Where(t => t.SessionId == result.SessionId).ToList();
        var tm = Assert.Single(tracked);
        Assert.NotEqual("trk1", tm.Id);
        Assert.NotEqual("external-1", tm.ExternalId);
        Assert.Equal("fortnite", tm.Game);
        Assert.Equal("Battle Royale", tm.Map);
        Assert.Equal(7, tm.Kills);
        Assert.Equal(2200, tm.Score);
        Assert.Equal("tracked note", tm.Notes);
        Assert.True(tm.IsFavorite);

        var clip = Assert.Single(destDb.GetClips());
        Assert.NotEqual("clip1", clip.Id);
        Assert.Equal(match.Id, clip.MatchId);
        Assert.True(File.Exists(clip.FilePath));
        Assert.True(clip.FilePath.StartsWith(destClips, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(File.ReadAllBytes(f.ClipPath), File.ReadAllBytes(clip.FilePath));
        Assert.Equal("ace", clip.Tags);
        Assert.Equal("clip note", clip.Notes);
        Assert.True(clip.IsFavorite);

        // Source files stay untouched.
        Assert.True(File.Exists(f.ReplayPath));
        Assert.True(File.Exists(f.ClipPath));
        Assert.Equal("replay-bytes-for-bundle", File.ReadAllText(f.ReplayPath));
    }

    [Fact]
    public void Duplicate_Import_Creates_New_Copies_Without_Overwriting_Files()
    {
        var f = CreateSourceFixture("dup-src");
        var bundle = Path.Combine(Path.GetDirectoryName(f.Db.DatabasePath)!, "review.nexus-session.zip");
        new SessionBundleService(f.Db, f.Settings).Export("s1", bundle, includeReplays: true, includeClips: true, "0.16.0");

        var destDir = NewDir("dup-dest");
        var destDb = new DatabaseService(Path.Combine(destDir, "data"));
        var destSettings = new SettingsService(destDb);
        var service = new SessionBundleService(destDb, destSettings);

        var first = service.Import(bundle, true, true, destSettings.Current.ArchiveFolder, Path.Combine(destDir, "clips"));
        var firstMatch = Assert.Single(destDb.GetMatches(first.SessionId));
        var firstBytes = File.ReadAllBytes(firstMatch.ArchivedFilePath);
        var second = service.Import(bundle, true, true, destSettings.Current.ArchiveFolder, Path.Combine(destDir, "clips"));

        Assert.True(first.Ok && second.Ok);
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Equal(2, destDb.GetSessions().Count);
        Assert.Equal(2, destDb.GetMatches().Count);
        var secondMatch = Assert.Single(destDb.GetMatches(second.SessionId));
        Assert.NotEqual(firstMatch.Id, secondMatch.Id);
        Assert.NotEqual(firstMatch.ArchivedFilePath, secondMatch.ArchivedFilePath);
        Assert.True(File.Exists(firstMatch.ArchivedFilePath));
        Assert.True(File.Exists(secondMatch.ArchivedFilePath));
        Assert.Equal(firstBytes, File.ReadAllBytes(firstMatch.ArchivedFilePath));
        Assert.Equal(2, destDb.GetClips().Count);
        Assert.NotEqual(destDb.GetClips()[0].FilePath, destDb.GetClips()[1].FilePath);
    }

    [Fact]
    public void Preview_Rejects_Missing_Plain_And_Unsafe_Bundles()
    {
        var dir = NewDir("invalid");
        var db = new DatabaseService(Path.Combine(dir, "data"));
        var service = new SessionBundleService(db, new SettingsService(db));
        Assert.False(service.Preview(Path.Combine(dir, "missing.zip")).Valid);

        var plain = Path.Combine(dir, "plain.zip");
        using (var zip = ZipFile.Open(plain, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("hello.txt");
            using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
            w.Write("hello");
        }
        var plainPreview = service.Preview(plain);
        Assert.False(plainPreview.Valid);
        Assert.Contains("not a NEXUS session bundle", plainPreview.Message);

        var unsafeBundle = Path.Combine(dir, "unsafe.nexus-session.zip");
        using (var zip = ZipFile.Open(unsafeBundle, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("manifest.json");
            using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
            w.Write(JsonSerializer.Serialize(new
            {
                formatVersion = 1,
                kind = "nexus-session",
                includeReplays = true,
                session = new { name = "Bad", game = "fortnite" },
                replayFiles = new[] { new { matchId = "m1", fileName = "evil.replay", zipPath = "../evil.replay" } }
            }));
        }
        var unsafePreview = service.Preview(unsafeBundle);
        Assert.False(unsafePreview.Valid);
        Assert.Contains("unsafe", unsafePreview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidOperationException>(() => service.Import(unsafeBundle, true, true, Path.Combine(dir, "archive"), null));
    }

    [Fact]
    public void Import_Without_Replay_Files_Preserves_Stats_And_Leaves_No_Broken_Path()
    {
        var f = CreateSourceFixture("no-replay");
        var bundle = Path.Combine(Path.GetDirectoryName(f.Db.DatabasePath)!, "review.nexus-session.zip");
        new SessionBundleService(f.Db, f.Settings).Export("s1", bundle, includeReplays: false, includeClips: false, "0.16.0");

        var destDir = NewDir("no-replay-dest");
        var destDb = new DatabaseService(Path.Combine(destDir, "data"));
        var destSettings = new SettingsService(destDb);
        var result = new SessionBundleService(destDb, destSettings)
            .Import(bundle, includeReplays: true, includeClips: true, destSettings.Current.ArchiveFolder, null);

        Assert.True(result.Ok);
        Assert.Equal(1, result.Matches);
        Assert.Equal(0, result.Replays);
        Assert.Equal(0, result.Clips);
        Assert.NotEmpty(result.Warnings);
        var match = Assert.Single(destDb.GetMatches(result.SessionId));
        Assert.Equal(string.Empty, match.ArchivedFilePath);
        Assert.Equal(7, match.Eliminations);
        Assert.Equal(3, match.Placement);
        var session = destDb.GetSessionById(result.SessionId);
        Assert.NotNull(session);
        Assert.Equal(string.Empty, session!.ArchivePath);
    }
}
