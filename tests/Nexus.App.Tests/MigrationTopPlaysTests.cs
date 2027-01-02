using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class MigrationTopPlaysTests : IDisposable
{
    private readonly List<string> _dirs = new();

    private string NewDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"nexus-{tag}-{Guid.NewGuid():N}");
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

    private static SessionRecord NewSession(string id, string name, string archivePath, string? tournamentId = null) => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked",
        StartedAtUtc = "2027-01-02T10:00:00.0000000Z",
        EndedAtUtc = "2027-01-02T11:00:00.0000000Z",
        Status = "completed",
        ArchivePath = archivePath,
        Notes = "",
        Game = "fortnite",
        Source = "manual",
        TournamentId = tournamentId
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label, string archivedPath, int placement = 5, int eliminations = 3) => new()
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
        Placement = placement,
        Eliminations = eliminations
    };

    [Fact]
    public void Export_With_Replays_Writes_Database_Manifest_Checksums_And_Preview_Works()
    {
        var sourceDir = NewDir("bundle-src");
        var db = new DatabaseService(sourceDir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Fortnite", "Migration Session");
        Directory.CreateDirectory(sessionDir);
        var replayPath = Path.Combine(sessionDir, "Migration Session - Game 01.replay");
        var bytes = Encoding.UTF8.GetBytes("replay-migration-test");
        File.WriteAllBytes(replayPath, bytes);
        db.InsertSession(NewSession("s1", "Migration Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", replayPath));
        var clipRoot = NewDir("bundle-clips");
        db.UpsertClip(new ClipRecord
        {
            Id = "clip1",
            FileName = "clip.mp4",
            FilePath = Path.Combine(clipRoot, "clip.mp4"),
            FolderGroup = "Clips",
            SourceRoot = clipRoot,
            FileSizeBytes = 10,
            CreatedAtUtc = "2027-01-02T10:00:00.0000000Z",
            ModifiedAtUtc = "2027-01-02T10:00:00.0000000Z",
            MatchId = "m1"
        });

        var bundle = Path.Combine(sourceDir, "NEXUS-Migration-test.nexusbundle.zip");
        var service = new MigrationBundleService(db, settings);
        var result = service.Export(bundle, includeReplays: true, "0.15.0");

        Assert.True(result.Ok);
        Assert.True(File.Exists(bundle));
        Assert.True(result.Bytes > 0);
        Assert.Equal(1, result.ReplayFiles);
        Assert.Equal(bytes.Length, result.ReplayBytes);
        Assert.Equal(1, result.Counts.Sessions);
        Assert.Equal(1, result.Counts.Matches);
        Assert.Equal(1, result.Counts.Clips);

        using (var zip = ZipFile.OpenRead(bundle))
        {
            var dbEntry = zip.GetEntry("nexus.db");
            var manifestEntry = zip.GetEntry("manifest.json");
            var replayEntry = zip.GetEntry("Replays/fortnite/Migration Session/Migration Session - Game 01.replay");
            Assert.NotNull(dbEntry);
            Assert.NotNull(manifestEntry);
            Assert.NotNull(replayEntry);
            using var reader = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
            var manifest = reader.ReadToEnd();
            Assert.Contains("\"databaseSha256\"", manifest);
            Assert.Contains("\"replayFiles\"", manifest);
            Assert.Contains("0.15.0", manifest);
        }

        var preview = service.Preview(bundle);
        Assert.True(preview.Valid, preview.Message);
        Assert.Equal("0.15.0", preview.AppVersion);
        Assert.True(preview.IncludeReplays);
        Assert.Equal(1, preview.ReplayFileCount);
        Assert.Equal(bytes.Length, preview.ReplayBytes);
        Assert.Equal(1, preview.Counts.Sessions);
        Assert.Equal(1, preview.Counts.Matches);
        Assert.Equal(0, preview.Counts.TrackedMatches);
        Assert.Equal(1, preview.Counts.Clips);
    }

    [Fact]
    public void Export_Without_Replays_Omits_Files_And_Preview_Detects_A_Bad_Checksum()
    {
        var sourceDir = NewDir("bundle-noreplays");
        var db = new DatabaseService(sourceDir);
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Session No Copy");
        Directory.CreateDirectory(sessionDir);
        var replayPath = Path.Combine(sessionDir, "Game 01.replay");
        File.WriteAllBytes(replayPath, new byte[] { 1, 2, 3, 4 });
        db.InsertSession(NewSession("s1", "Session No Copy", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", replayPath));

        var bundle = Path.Combine(sourceDir, "NEXUS-Migration-noreplays.nexusbundle.zip");
        var service = new MigrationBundleService(db, settings);
        var result = service.Export(bundle, includeReplays: false, "0.15.0");
        Assert.True(result.Ok);
        Assert.False(result.IncludeReplays);
        Assert.Equal(1, result.ReplayFiles);

        using (var zip = ZipFile.OpenRead(bundle))
        {
            Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("Replays/", StringComparison.OrdinalIgnoreCase));
        }
        var preview = service.Preview(bundle);
        Assert.True(preview.Valid, preview.Message);
        Assert.False(preview.IncludeReplays);

        // Damage the manifest checksum inside the zip; Preview must reject the bundle.
        using (var zip = ZipFile.Open(bundle, ZipArchiveMode.Update))
        {
            var manifestEntry = zip.GetEntry("manifest.json")!;
            string manifestJson;
            using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                manifestJson = reader.ReadToEnd();
            manifestEntry.Delete();
            var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(manifestJson)!;
            manifestJson = manifestJson.Replace(doc["databaseSha256"].GetString()!, new string('0', 64));
            var replacement = zip.CreateEntry("manifest.json");
            using var writer = new StreamWriter(replacement.Open(), new UTF8Encoding(false));
            writer.Write(manifestJson);
        }
        var bad = service.Preview(bundle);
        Assert.False(bad.Valid);
        Assert.Contains("checksum", bad.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Preview_Rejects_A_Damaged_Or_Plain_File()
    {
        var dir = NewDir("bundle-bad");
        var plain = Path.Combine(dir, "not-a-bundle.zip");
        File.WriteAllText(plain, "hello");
        var db = new DatabaseService(dir);
        var service = new MigrationBundleService(db, new SettingsService(db));
        var preview = service.Preview(plain);
        Assert.False(preview.Valid);
        Assert.True(preview.Message.Length > 0);
        Assert.False(service.Preview(Path.Combine(dir, "missing.zip")).Valid);
    }

    [Fact]
    public void Import_Restores_Database_And_Extracts_Replays_Into_New_Archive_Folder()
    {
        var sourceDir = NewDir("bundle-import-src");
        var sourceDb = new DatabaseService(sourceDir);
        var sourceSettings = new SettingsService(sourceDb);
        var sourceArchive = sourceSettings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(sourceArchive, "Fortnite", "Imported Session");
        Directory.CreateDirectory(sessionDir);
        var replayPath = Path.Combine(sessionDir, "Imported Session - Game 01.replay");
        var bytes = Encoding.UTF8.GetBytes("replay-import-source");
        File.WriteAllBytes(replayPath, bytes);
        sourceDb.InsertSession(NewSession("s1", "Imported Session", sessionDir));
        sourceDb.InsertMatch(NewMatch("m1", "s1", "Game 1", replayPath));

        var bundle = Path.Combine(sourceDir, "bundle.nexusbundle.zip");
        new MigrationBundleService(sourceDb, sourceSettings).Export(bundle, includeReplays: true, "0.15.0");

        var destDir = NewDir("bundle-import-dest");
        var destDb = new DatabaseService(destDir);
        var destSettings = new SettingsService(destDb);
        var destArchive = destSettings.Current.ArchiveFolder;
        var destService = new MigrationBundleService(destDb, destSettings);

        var result = destService.Import(bundle, includeReplays: true, archiveFolder: destArchive, restoreDatabase: tempDb =>
        {
            new DataSafetyService(destDb).RestoreFromFile(tempDb);
        });

        Assert.True(result.Ok);
        Assert.Equal(1, result.RestoredReplays);
        Assert.Equal(bytes.Length, result.RestoredReplayBytes);
        Assert.Empty(result.Warnings);
        var restoredSession = Assert.Single(destDb.GetSessions());
        Assert.Equal("Imported Session", restoredSession.Name);
        var restoredMatch = Assert.Single(destDb.GetMatches());
        Assert.True(restoredMatch.ArchivedFilePath.StartsWith(destArchive, StringComparison.OrdinalIgnoreCase), restoredMatch.ArchivedFilePath);
        Assert.True(File.Exists(restoredMatch.ArchivedFilePath));
        Assert.Equal(bytes, File.ReadAllBytes(restoredMatch.ArchivedFilePath));
        Assert.Equal("Game 1", restoredMatch.Label);
        Assert.True(Directory.Exists(restoredSession.ArchivePath));
        Assert.True(restoredSession.ArchivePath.StartsWith(destArchive, StringComparison.OrdinalIgnoreCase));
        var health = new ArchiveHealthService(destDb, destSettings).Scan();
        Assert.True(health.Ok, string.Join("; ", health.Issues.Select(i => i.Detail)));
        Assert.Equal(1, health.ExistingFiles);
    }

    [Fact]
    public void Import_Without_Replays_Restores_Database_And_Leaves_Archive_Alone()
    {
        var sourceDir = NewDir("bundle-import2-src");
        var sourceDb = new DatabaseService(sourceDir);
        var sourceSettings = new SettingsService(sourceDb);
        var sourceArchive = sourceSettings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(sourceArchive, "Session Two");
        Directory.CreateDirectory(sessionDir);
        var replayPath = Path.Combine(sessionDir, "Game 01.replay");
        File.WriteAllBytes(replayPath, new byte[] { 7, 8, 9 });
        sourceDb.InsertSession(NewSession("s1", "Session Two", sessionDir));
        sourceDb.InsertMatch(NewMatch("m1", "s1", "Game 1", replayPath));
        var bundle = Path.Combine(sourceDir, "bundle.nexusbundle.zip");
        new MigrationBundleService(sourceDb, sourceSettings).Export(bundle, includeReplays: false, "0.15.0");

        var destDir = NewDir("bundle-import2-dest");
        var destDb = new DatabaseService(destDir);
        var destSettings = new SettingsService(destDb);
        var destArchive = destSettings.Current.ArchiveFolder;
        var result = new MigrationBundleService(destDb, destSettings).Import(bundle, includeReplays: true, archiveFolder: destArchive, restoreDatabase: tempDb =>
        {
            new DataSafetyService(destDb).RestoreFromFile(tempDb);
        });

        Assert.True(result.Ok);
        Assert.Equal(0, result.RestoredReplays);
        Assert.Equal("Session Two", Assert.Single(destDb.GetSessions()).Name);
        var restoredMatch = Assert.Single(destDb.GetMatches());
        Assert.Equal(replayPath, restoredMatch.ArchivedFilePath);
        Assert.False(Directory.Exists(Path.Combine(destArchive, "fortnite")));
    }

    [Fact]
    public void Top_Plays_Ranks_Favorite_And_Winning_Clips_And_Counts_Scopes()
    {
        var dir = NewDir("top-plays");
        var db = new DatabaseService(dir);
        var archive = Path.Combine(dir, "Replays");
        db.UpsertTournament(new TournamentRecord
        {
            Id = "t1",
            Name = "Top Plays Cup",
            Format = "Custom",
            EventDate = "2027-01-02",
            Status = "completed",
            Scoring = new TournamentScoringConfig(),
            CreatedAtUtc = "2027-01-02T09:00:00.0000000Z"
        });
        var s1Dir = Path.Combine(archive, "Session One");
        var s2Dir = Path.Combine(archive, "Session Two");
        Directory.CreateDirectory(s1Dir);
        Directory.CreateDirectory(s2Dir);
        db.InsertSession(NewSession("s1", "Session One", s1Dir, "t1"));
        db.InsertSession(NewSession("s2", "Session Two", s2Dir));
        var m1Path = Path.Combine(s1Dir, "Game 01.replay");
        var m2Path = Path.Combine(s1Dir, "Game 02.replay");
        var m3Path = Path.Combine(s2Dir, "Game 01.replay");
        File.WriteAllText(m1Path, "a");
        File.WriteAllText(m2Path, "b");
        File.WriteAllText(m3Path, "c");
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", m1Path, placement: 1, eliminations: 12));
        var m2 = NewMatch("m2", "s1", "Game 2", m2Path, placement: 5, eliminations: 2);
        m2.GameNumber = 2;
        db.InsertMatch(m2);
        db.InsertMatch(NewMatch("m3", "s2", "Game 1", m3Path, placement: 3, eliminations: 6));

        var clipRoot = Path.Combine(dir, "Clips");
        Directory.CreateDirectory(clipRoot);
        void AddClip(string id, string file, string matchId, bool favorite, string tags)
        {
            db.UpsertClip(new ClipRecord
            {
                Id = id,
                FileName = file,
                FilePath = Path.Combine(clipRoot, file),
                FolderGroup = "Clips",
                SourceRoot = clipRoot,
                FileSizeBytes = 100,
                CreatedAtUtc = "2027-01-02T10:00:00.0000000Z",
                ModifiedAtUtc = "2027-01-02T10:00:00.0000000Z",
                MatchId = matchId,
                IsFavorite = favorite,
                Tags = tags,
                Notes = ""
            });
        }
        AddClip("c1", "favorite.mp4", "m1", true, "clutch");
        AddClip("c2", "normal.mp4", "m2", false, "");
        AddClip("c3", "other.mp4", "m3", false, "tag");

        var service = new TopPlaysService(db);
        var scopes = service.GetScopes();
        Assert.Equal(2, scopes.Sessions.First(s => s.Id == "s1").ClipCount);
        Assert.Equal(1, scopes.Sessions.First(s => s.Id == "s2").ClipCount);
        Assert.Equal(2, scopes.Tournaments.First(t => t.Id == "t1").ClipCount);

        var s1 = service.Build("session", "s1");
        Assert.Equal("Session One", s1.Title);
        Assert.Equal(2, s1.TotalLinked);
        Assert.Equal(2, s1.Plays.Count);
        Assert.Equal("favorite.mp4", s1.Plays[0].FileName);
        Assert.Equal(100, s1.Plays[0].Score);
        Assert.Contains("Favorite clip", s1.Plays[0].Reasons);
        Assert.Contains("Won match", s1.Plays[0].Reasons);
        Assert.Contains("10+ eliminations", s1.Plays[0].Reasons);
        Assert.Equal("normal.mp4", s1.Plays[1].FileName);
        Assert.StartsWith("https://nexus-media.local/clip?id=", s1.Plays[0].MediaUrl);

        var tour = service.Build("tournament", "t1");
        Assert.Equal("Top Plays Cup", tour.Title);
        Assert.Equal(2, tour.TotalLinked);
        Assert.Equal("favorite.mp4", tour.Plays[0].FileName);

        var s2 = service.Build("session", "s2");
        Assert.Single(s2.Plays);
        Assert.Equal("other.mp4", s2.Plays[0].FileName);
        Assert.Contains("Tagged", s2.Plays[0].Reasons);
    }
}
