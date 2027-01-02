using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class HealthBackupTests : IDisposable
{
    private readonly string _dir;

    public HealthBackupTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-health-backup-" + Guid.NewGuid().ToString("N"));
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
        StartedAtUtc = "2027-01-02T10:00:00.0000000Z",
        EndedAtUtc = "2027-01-02T11:00:00.0000000Z",
        Status = "completed",
        ArchivePath = archivePath,
        Notes = "",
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
        Mode = "Ranked Solo"
    };

    [Fact]
    public void Health_Check_Reports_Core_Sections_And_Backup_Fix_Creates_Backup()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data"));
        var settings = new SettingsService(db);
        var dataSafety = new DataSafetyService(db);
        var tournaments = new TournamentService(db);
        var watcher = new ReplayWatcherService(db, settings, tournaments);
        var tracking = new AutoTrackingService(db, settings, watcher);
        try
        {
            var service = new HealthCheckService(db, settings, dataSafety, tracking);
            var report = service.Build();

            Assert.Equal(8, report.Checks.Count);
            Assert.Contains(report.Checks, c => c.Id == "database" && c.Status == "ok");
            Assert.Contains(report.Checks, c => c.Id == "archive" && c.Status == "ok");
            Assert.Contains(report.Checks, c => c.Id == "replay_copies" && c.Status == "ok");
            Assert.Contains(report.Checks, c => c.Id == "tracking");
            Assert.Contains(report.Checks, c => c.Id == "clips" && c.Status == "warn");
            Assert.Contains(report.Checks, c => c.Id == "disk" && c.Status == "ok");
            Assert.Contains(report.Checks, c => c.Id == "app" && c.Status == "ok");
            var backupsCheck = Assert.Single(report.Checks, c => c.Id == "backups");
            Assert.Equal("warn", backupsCheck.Status);
            Assert.True(backupsCheck.Fixable);
            Assert.Equal("create_backup", backupsCheck.FixId);
            Assert.Equal("warn", report.Overall);
            Assert.True(report.WarnCount >= 2);
            Assert.Equal(0, report.FailCount);
            Assert.NotEmpty(report.Summary);

            var fix = service.Fix("create_backup");
            Assert.True(fix.Ok);
            Assert.NotNull(fix.Report);
            Assert.Single(dataSafety.ListBackups());
            var after = Assert.Single(fix.Report!.Checks, c => c.Id == "backups");
            Assert.Equal("ok", after.Status);
        }
        finally
        {
            tracking.Dispose();
            watcher.Dispose();
        }
    }

    [Fact]
    public void Health_Check_Flags_Missing_Mirror_Copies_And_Sync_Fix_Copies_Them()
    {
        var dataDir = Path.Combine(_dir, "data2");
        var db = new DatabaseService(dataDir);
        var settings = new SettingsService(db);
        var dataSafety = new DataSafetyService(db);
        var mirrorRoot = Path.Combine(_dir, "Mirror");
        settings.Current.ReplayMirrorFolder = mirrorRoot;
        settings.Save(settings.Current);

        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Fortnite", "2027-01-02_10-00-00_Health Session");
        Directory.CreateDirectory(sessionDir);
        var replay = Path.Combine(sessionDir, "Health Session - Game 01.replay");
        File.WriteAllBytes(replay, new byte[] { 1, 2, 3, 4 });
        db.InsertSession(NewSession("s1", "Health Session", sessionDir));
        db.InsertMatch(NewMatch("m1", "s1", "Game 1", replay));

        var service = new HealthCheckService(db, settings, dataSafety);
        var before = service.Build();
        var copies = Assert.Single(before.Checks, c => c.Id == "replay_copies");
        Assert.Equal("warn", copies.Status);
        Assert.True(copies.Fixable);
        Assert.Equal("sync_mirror", copies.FixId);

        var fix = service.Fix("sync_mirror");
        Assert.True(fix.Ok);
        var copied = Path.Combine(mirrorRoot, "Fortnite", "2027-01-02_10-00-00_Health Session", "Health Session - Game 01.replay");
        Assert.True(File.Exists(copied));
        var after = Assert.Single(fix.Report!.Checks, c => c.Id == "replay_copies");
        Assert.Equal("ok", after.Status);
    }

    [Fact]
    public void OffPc_Backup_Exports_Verified_Copy_Keeps_Older_Copies_And_Test_Restore_Passes()
    {
        var db = new DatabaseService(Path.Combine(_dir, "data3"));
        var settings = new SettingsService(db);
        var archive = settings.Current.ArchiveFolder;
        var sessionDir = Path.Combine(archive, "Fortnite", "OffPC Session");
        Directory.CreateDirectory(sessionDir);
        db.InsertSession(NewSession("s1", "OffPC Session", sessionDir));
        var dataSafety = new DataSafetyService(db);
        var external = Path.Combine(_dir, "offpc");

        var first = dataSafety.ExportOffPcBackup(external);
        Assert.True(first.Ok, first.Message);
        Assert.True(first.Verified);
        Assert.True(File.Exists(first.Path));
        Assert.StartsWith("nexus-offpc-", first.FileName);
        Assert.Equal(64, first.Sha256.Length);
        Assert.NotNull(first.Preview);
        Assert.Equal(1, first.Preview!.Sessions);

        var second = dataSafety.ExportOffPcBackup(external);
        Assert.True(second.Ok, second.Message);
        Assert.NotEqual(first.Path, second.Path);
        Assert.Equal(2, Directory.GetFiles(external, "nexus-offpc-*.db").Length);

        var tested = dataSafety.TestOffPcBackup(external);
        Assert.True(tested.Ok, tested.Message);
        Assert.True(tested.IntegrityOk);
        Assert.True(tested.CopyVerified);
        Assert.Equal(64, tested.Sha256.Length);
        Assert.NotNull(tested.Preview);
        Assert.Equal(1, tested.Preview!.Sessions);
        Assert.True(File.Exists(tested.Path));
    }

    [Fact]
    public void OffPc_Backup_Rejects_Internal_Or_Missing_Folders_And_Bad_Backup_Files()
    {
        var dataDir = Path.Combine(_dir, "data4");
        var db = new DatabaseService(dataDir);
        new SettingsService(db);
        var dataSafety = new DataSafetyService(db);

        var internalFolder = dataSafety.ExportOffPcBackup(Path.Combine(dataDir, "inside"));
        Assert.False(internalFolder.Ok);
        Assert.Contains("outside", internalFolder.Message, StringComparison.OrdinalIgnoreCase);

        var emptyFolder = dataSafety.ExportOffPcBackup("");
        Assert.False(emptyFolder.Ok);

        var missing = dataSafety.TestOffPcBackup(Path.Combine(_dir, "no-such-folder"));
        Assert.False(missing.Ok);

        var emptyTestFolder = Path.Combine(_dir, "empty-offpc");
        Directory.CreateDirectory(emptyTestFolder);
        var noBackup = dataSafety.TestOffPcBackup(emptyTestFolder);
        Assert.False(noBackup.Ok);
        Assert.Contains("No off-PC backup", noBackup.Message, StringComparison.OrdinalIgnoreCase);

        var badFolder = Path.Combine(_dir, "bad-offpc");
        Directory.CreateDirectory(badFolder);
        File.WriteAllText(Path.Combine(badFolder, "nexus-offpc-20270102-120000.db"), "not a database");
        var bad = dataSafety.TestOffPcBackup(badFolder);
        Assert.False(bad.Ok);
        Assert.False(bad.IntegrityOk);
    }
}
