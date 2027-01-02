using System.IO;
using System.Globalization;
using Nexus.App.Models;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

public sealed class HealthCheckItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = "ok"; // ok | warn | fail
    public string Summary { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public bool Fixable { get; set; }
    public string FixLabel { get; set; } = string.Empty;
    public string FixId { get; set; } = string.Empty;
    public string Route { get; set; } = string.Empty;
}

public sealed class HealthCheckReport
{
    public string Overall { get; set; } = "ok"; // ok | warn | fail
    public string CheckedAtUtc { get; set; } = string.Empty;
    public int OkCount { get; set; }
    public int WarnCount { get; set; }
    public int FailCount { get; set; }
    public string Summary { get; set; } = string.Empty;
    public List<HealthCheckItem> Checks { get; set; } = new();
}

public sealed class HealthFixResult
{
    public bool Ok { get; set; }
    public string Id { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public HealthCheckReport? Report { get; set; }
}

/// <summary>
/// Runs one read-only check over every core part of NEXUS: database, replay archive,
/// replay copies, tracking setup, clip folders, automatic backups, free disk space and app data.
/// Safe local fixes can be run for the checks that support them.
/// </summary>
public sealed class HealthCheckService
{
    private const long WarnFreeBytes = 5L * 1024 * 1024 * 1024;
    private const long FailFreeBytes = 1L * 1024 * 1024 * 1024;

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly DataSafetyService _dataSafety;
    private readonly AutoTrackingService? _tracking;
    private readonly ArchiveHealthService _archiveHealth;
    private readonly ReplayMirrorService _mirror;

    public HealthCheckService(DatabaseService db, SettingsService settings, DataSafetyService dataSafety, AutoTrackingService? tracking = null)
    {
        _db = db;
        _settings = settings;
        _dataSafety = dataSafety;
        _tracking = tracking;
        _archiveHealth = new ArchiveHealthService(db, settings);
        _mirror = new ReplayMirrorService(db, settings);
    }

    public HealthCheckReport Build()
    {
        var checks = new List<HealthCheckItem>
        {
            SafeCheck("database", "Database", "data", CheckDatabase),
            SafeCheck("archive", "Replay Archive", "data", CheckArchive),
            SafeCheck("replay_copies", "Replay Copies", "replays", CheckReplayCopies),
            SafeCheck("tracking", "Auto Tracking", "tracker", CheckTracking),
            SafeCheck("clips", "Clip Folders", "settings", CheckClips),
            SafeCheck("backups", "Backups", "data", CheckBackups),
            SafeCheck("disk", "Free Disk Space", "data", CheckDiskSpace),
            SafeCheck("app", "NEXUS App & Data Folder", "info", CheckApp)
        };

        var report = new HealthCheckReport
        {
            CheckedAtUtc = DateTime.UtcNow.ToString("O"),
            Checks = checks,
            OkCount = checks.Count(c => c.Status == "ok"),
            WarnCount = checks.Count(c => c.Status == "warn"),
            FailCount = checks.Count(c => c.Status == "fail")
        };
        report.Overall = report.FailCount > 0 ? "fail" : report.WarnCount > 0 ? "warn" : "ok";
        report.Summary = report.Overall == "ok"
            ? $"All {checks.Count} checks passed."
            : $"{report.OkCount} OK, {report.WarnCount} warning{(report.WarnCount == 1 ? string.Empty : "s")}, {report.FailCount} failed.";
        return report;
    }

    public HealthFixResult Fix(string? id)
    {
        var action = (id ?? string.Empty).Trim().ToLowerInvariant();
        var result = new HealthFixResult { Id = action };
        try
        {
            switch (action)
            {
                case "repair_database":
                {
                    var repair = _db.Repair();
                    result.Ok = repair.Ok;
                    result.Message = repair.Summary;
                    break;
                }
                case "sync_mirror":
                {
                    var sync = _mirror.SyncAll();
                    result.Ok = sync.Ok;
                    result.Message = sync.Message;
                    break;
                }
                case "create_backup":
                {
                    var backup = _dataSafety.CreateBackup("manual");
                    result.Ok = true;
                    result.Message = $"Backup created: {backup.Name}";
                    break;
                }
                default:
                    result.Ok = false;
                    result.Message = "Unknown health fix action.";
                    break;
            }
        }
        catch (Exception ex)
        {
            result.Ok = false;
            result.Message = "Could not finish the fix: " + ex.Message;
        }
        try { result.Report = Build(); } catch { }
        return result;
    }

    private static HealthCheckItem SafeCheck(string id, string title, string route, Func<HealthCheckItem> check)
    {
        try
        {
            var item = check();
            item.Id = id;
            item.Title = title;
            item.Route = route;
            return item;
        }
        catch (Exception ex)
        {
            return new HealthCheckItem
            {
                Id = id,
                Title = title,
                Route = route,
                Status = "warn",
                Summary = "This check could not finish.",
                Detail = ex.Message
            };
        }
    }

    private HealthCheckItem CheckDatabase()
    {
        var d = _db.GetDiagnostics();
        if (!d.IntegrityOk)
        {
            return Item("fail", "Database integrity check failed.",
                $"Integrity result: {d.IntegrityText}. Restore a backup if repair does not help.",
                "repair_database", "Repair Database");
        }
        if (d.ForeignKeyIssues > 0)
        {
            return Item("warn", $"{d.ForeignKeyIssues} broken database link{(d.ForeignKeyIssues == 1 ? string.Empty : "s")} found.",
                "Run Repair Database to detach links that point at missing records.",
                "repair_database", "Repair Database");
        }
        return Item("ok", "Database is healthy.",
            $"{d.Sessions} session(s), {d.Matches} match(es), {d.TrackedMatches} tracked match(es), {FormatBytes(d.DatabaseBytes + d.WalBytes)}. Integrity OK.");
    }

    private HealthCheckItem CheckArchive()
    {
        var report = _archiveHealth.Scan();
        if (report.MissingFiles > 0 || report.MissingFolders > 0)
        {
            var parts = new List<string>();
            if (report.MissingFiles > 0) parts.Add($"{report.MissingFiles} missing replay file(s)");
            if (report.MissingFolders > 0) parts.Add($"{report.MissingFolders} missing session folder(s)");
            return Item("fail", string.Join(" and ", parts) + ".",
                "Open Data & Repair > Archive Health to find the moved file or remove the dead entry. Disk files are never deleted.");
        }
        if (report.DuplicateEntries > 0 || report.OrphanFiles > 0)
        {
            return Item("warn", $"{report.DuplicateEntries} duplicate entr{(report.DuplicateEntries == 1 ? "y" : "ies")} and {report.OrphanFiles} unlinked file(s) in the archive.",
                "Review them in Data & Repair > Archive Health.");
        }
        return Item("ok", $"{report.ExistingFiles} archived replay file(s) are present and linked.",
            $"Archive: {report.ArchiveFolder}.");
    }

    private HealthCheckItem CheckReplayCopies()
    {
        var matches = _db.GetMatches();
        var sources = matches
            .Select(m => (m.ArchivedFilePath ?? string.Empty).Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        if (sources == 0)
        {
            return Item("ok", "No archived replays to copy yet.",
                "Replay copies appear after replays are archived.");
        }

        var status = _mirror.GetStatus();
        var list = _mirror.ListMirror();
        if (!status.FolderExists || !status.HasSynced || status.Errors > 0)
        {
            var detail = status.Errors > 0
                ? $"The last sync had {status.Errors} error(s): {status.Message}"
                : "The replay copies folder has not been synced yet.";
            return Item("warn", "Replay copies need a sync.", detail, "sync_mirror", "Sync Replay Copies");
        }

        var unmatched = list.Sessions.SelectMany(g => g.Replays)
            .Count(r => string.IsNullOrWhiteSpace(r.SourcePath));
        if (list.TotalReplays < sources)
        {
            return Item("warn", $"{list.TotalReplays} of {sources} replay copy(ies) are present.",
                $"Folder: {status.Folder}. Run Sync to copy the missing replays.", "sync_mirror", "Sync Replay Copies");
        }
        if (unmatched > 0)
        {
            return Item("warn", $"{unmatched} replay copy(ies) are not linked to a NEXUS session.",
                "Review them in the Replay Copies page or remove old copies there.");
        }
        if (list.OrphanCount > 0)
        {
            return Item("warn", $"{list.OrphanCount} unused replay copy(ies) are not in any session.",
                "Open Replay Copies to review or remove unused copies.", "replays", "Open Replay Copies");
        }
        return Item("ok", $"{list.TotalReplays} replay copy(ies) in {Path.GetFileName(status.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}.",
            $"Folder: {status.Folder}. Last sync: {status.Message}");
    }

    private HealthCheckItem CheckTracking()
    {
        if (_tracking == null)
            return Item("ok", "Auto Tracking is not checked in this session.", "Open Auto Tracking for details.");
        var report = new TrackingHealthService(_db, _tracking).Build();
        if (report.Totals.Enabled == 0)
        {
            return Item("ok", "Auto Tracking is off.",
                "Turn on a game in Auto Tracking when you want matches recorded.");
        }
        if (report.Overall == "error")
        {
            return Item("fail", $"{report.Totals.Problems} enabled game(s) need setup or attention.",
                "Open Auto Tracking > Games & setup to fix the marked games.");
        }
        if (report.Overall == "warning")
        {
            var pending = report.PendingCount > 0 ? $" {report.PendingCount} match(es) are waiting." : string.Empty;
            return Item("warn", $"{report.Totals.Warnings} enabled game(s) have warnings.{pending}",
                "Open Auto Tracking > Games & setup to review them.");
        }
        return Item("ok", $"{report.Totals.Configured} game(s) are ready.",
            $"{report.Totals.Enabled} enabled, {report.PendingCount} pending match(es).");
    }

    private HealthCheckItem CheckClips()
    {
        var configured = (_settings.Current.ClipFolders ?? new List<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (configured.Count == 0)
        {
            return Item("warn", "No clip folders are configured yet.",
                "Add a clips folder in Settings to index your clips.");
        }
        var missing = configured.Where(f => !Directory.Exists(f)).ToList();
        if (missing.Count > 0)
        {
            return Item("warn", $"{missing.Count} clip folder(s) cannot be found.",
                string.Join(" · ", missing.Take(3)));
        }
        return Item("ok", $"{configured.Count} clip folder(s) are available.",
            string.Join(" · ", configured.Take(3)));
    }

    private HealthCheckItem CheckBackups()
    {
        var backups = _dataSafety.ListBackups();
        if (backups.Count == 0)
        {
            return Item("warn", "No backups exist yet.",
                "Create a backup now, or let NEXUS make the first automatic backup on the next start.",
                "create_backup", "Create Backup Now");
        }
        var newest = backups
            .OrderByDescending(b => b.CreatedAtUtc, StringComparer.Ordinal)
            .First();
        DateTime created;
        if (!DateTime.TryParse(newest.CreatedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out created))
            created = DateTime.UtcNow;
        var age = DateTime.UtcNow - created.ToUniversalTime();
        var autoCount = backups.Count(b => b.Kind == "auto");
        var detail = $"{backups.Count} backup(s) in {_dataSafety.BackupDirectory}, {autoCount} automatic. Newest: {newest.Name}.";
        if (age.TotalDays > 2)
        {
            return Item("warn", $"The newest backup is {FormatAge(age)} old.",
                detail + " Create a fresh backup.", "create_backup", "Create Backup Now");
        }
        return Item("ok", $"Backups are up to date ({FormatAge(age)} old).", detail);
    }

    private HealthCheckItem CheckDiskSpace()
    {
        var paths = new List<string> { _db.DataDirectory, _settings.Current.ArchiveFolder, _mirror.MirrorFolder, _dataSafety.BackupDirectory };
        paths.AddRange(_settings.Current.ClipFolders ?? new List<string>());
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path.Trim()));
                if (!string.IsNullOrWhiteSpace(root)) roots.Add(root);
            }
            catch { }
        }

        var drives = new List<DriveInfo>();
        foreach (var root in roots)
        {
            try
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady) drives.Add(drive);
            }
            catch { }
        }
        if (drives.Count == 0)
        {
            return Item("warn", "Free disk space could not be read.", "Check that the data, archive and replay folders are available.");
        }

        var low = drives.Where(d => d.AvailableFreeSpace < WarnFreeBytes)
            .OrderBy(d => d.AvailableFreeSpace)
            .ToList();
        var summary = string.Join(" · ", drives.Select(d => $"{d.Name.TrimEnd('\\')}: {FormatBytes(d.AvailableFreeSpace)} free"));
        if (low.Any(d => d.AvailableFreeSpace < FailFreeBytes))
        {
            var critical = low.Where(d => d.AvailableFreeSpace < FailFreeBytes)
                .Select(d => $"{d.Name.TrimEnd('\\')} only {FormatBytes(d.AvailableFreeSpace)} free");
            return Item("fail", "Disk space is very low: " + string.Join(", ", critical) + ".",
                "Free space or move old replays in Data & Repair > Storage Usage. " + summary);
        }
        if (low.Count > 0)
        {
            return Item("warn", "Disk space is getting low.",
                "Free space or move old replays in Data & Repair > Storage Usage. " + summary);
        }
        return Item("ok", "Disk space is healthy.", summary);
    }

    private HealthCheckItem CheckApp()
    {
        if (!Directory.Exists(_db.DataDirectory))
            return Item("warn", "The NEXUS data folder is missing.", $"Expected folder: {_db.DataDirectory}");
        return Item("ok", $"NEXUS v{UpdateService.CurrentVersion} is ready.",
            $"Data folder: {_db.DataDirectory}. Updates are checked when NEXUS starts.");
    }

    private static HealthCheckItem Item(string status, string summary, string detail = "",
        string fixId = "", string fixLabel = "")
    {
        return new HealthCheckItem
        {
            Status = status,
            Summary = summary,
            Detail = detail,
            Fixable = !string.IsNullOrWhiteSpace(fixId),
            FixId = fixId,
            FixLabel = fixLabel
        };
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double value = bytes;
        string[] units = { "KB", "MB", "GB", "TB" };
        var unit = -1;
        do
        {
            value /= 1024;
            unit++;
        } while (value >= 1024 && unit < units.Length - 1);
        return value >= 100 ? $"{value:0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} minute(s)";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours} hour(s)";
        return $"{(int)age.TotalDays} day(s)";
    }
}
