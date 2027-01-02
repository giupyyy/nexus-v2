using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class MigrationCounts
{
    public int Sessions { get; set; }
    public int Matches { get; set; }
    public int TrackedMatches { get; set; }
    public int Clips { get; set; }
    public int Tournaments { get; set; }
}

public sealed class MigrationReplayEntry
{
    public string MatchId { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string OriginalPath { get; set; } = string.Empty;
    public string ZipPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class MigrationExportResult
{
    public bool Ok { get; set; }
    public bool Cancelled { get; set; }
    public string Path { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public MigrationCounts Counts { get; set; } = new();
    public int ReplayFiles { get; set; }
    public long ReplayBytes { get; set; }
    public bool IncludeReplays { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class MigrationPreview
{
    public bool Valid { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int FormatVersion { get; set; }
    public string AppVersion { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public bool IncludeReplays { get; set; }
    public int ReplayFileCount { get; set; }
    public long ReplayBytes { get; set; }
    public MigrationCounts Counts { get; set; } = new();
    public string ProfileName { get; set; } = string.Empty;
    public List<MigrationReplayEntry> ReplayFiles { get; set; } = new();
    public long SizeBytes { get; set; }
}

public sealed class MigrationImportResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = string.Empty;
    public MigrationCounts Counts { get; set; } = new();
    public int RestoredReplays { get; set; }
    public long RestoredReplayBytes { get; set; }
    public string ImportedFrom { get; set; } = string.Empty;
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// One-file transfer bundle for moving NEXUS to another PC: database (which also holds settings, themes and profile),
/// a manifest with checksums, an archive manifest and optional replay files.
/// </summary>
public sealed class MigrationBundleService
{
    private const int FormatVersion = 1;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;

    public MigrationBundleService(DatabaseService db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    private sealed class BundleManifest
    {
        public int FormatVersion { get; set; } = MigrationBundleService.FormatVersion;
        public string AppVersion { get; set; } = string.Empty;
        public string CreatedAtUtc { get; set; } = string.Empty;
        public string DatabaseEntry { get; set; } = "nexus.db";
        public string DatabaseSha256 { get; set; } = string.Empty;
        public MigrationCounts Counts { get; set; } = new();
        public bool IncludeReplays { get; set; }
        public List<MigrationReplayEntry> ReplayFiles { get; set; } = new();
    }

    private MigrationCounts ReadCounts()
    {
        return new MigrationCounts
        {
            Sessions = _db.GetSessions().Count,
            Matches = _db.GetMatches().Count,
            TrackedMatches = _db.GetTrackedMatchesForScoring().Count,
            Clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips()).Count,
            Tournaments = _db.GetTournaments().Count
        };
    }

    public MigrationExportResult Export(string bundlePath, bool includeReplays, string appVersion)
    {
        if (string.IsNullOrWhiteSpace(bundlePath)) throw new InvalidOperationException("Choose where to save the migration bundle.");
        var fullPath = Path.GetFullPath(bundlePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(fullPath)) File.Delete(fullPath);

        var tempDir = Path.Combine(Path.GetTempPath(), "nexus-bundle-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var tempDb = Path.Combine(tempDir, "nexus.db");
            _db.BackupDatabase(tempDb);
            var dbHash = Sha256File(tempDb);
            var counts = ReadCounts();
            var manifest = new BundleManifest
            {
                FormatVersion = FormatVersion,
                AppVersion = appVersion ?? string.Empty,
                CreatedAtUtc = DateTime.UtcNow.ToString("O"),
                DatabaseEntry = "nexus.db",
                DatabaseSha256 = dbHash,
                Counts = counts,
                IncludeReplays = includeReplays
            };

            var sessions = _db.GetSessions().ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
            var usedZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var match in _db.GetMatches())
            {
                if (string.IsNullOrWhiteSpace(match.ArchivedFilePath) || !File.Exists(match.ArchivedFilePath)) continue;
                sessions.TryGetValue(match.SessionId ?? string.Empty, out var session);
                var game = SafeName(string.IsNullOrWhiteSpace(session?.Game) ? "general" : session!.Game, 40);
                var sessionLabel = session != null && !string.IsNullOrWhiteSpace(session.ArchivePath)
                    ? Path.GetFileName(session.ArchivePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : SafeName(session?.Name ?? "Session", 60);
                if (string.IsNullOrWhiteSpace(sessionLabel)) sessionLabel = "Session";
                sessionLabel = SafeName(sessionLabel, 80);
                var fileName = SafeName(Path.GetFileName(match.ArchivedFilePath), 120);
                var zipPath = $"Replays/{game}/{sessionLabel}/{fileName}";
                if (!usedZipPaths.Add(zipPath))
                {
                    var stem = Path.GetFileNameWithoutExtension(fileName);
                    var ext = Path.GetExtension(fileName);
                    var suffix = string.IsNullOrWhiteSpace(match.Id) ? usedZipPaths.Count.ToString() : match.Id[..Math.Min(6, match.Id.Length)];
                    zipPath = $"Replays/{game}/{sessionLabel}/{stem}_{suffix}{ext}";
                    usedZipPaths.Add(zipPath);
                }
                var info = new FileInfo(match.ArchivedFilePath);
                manifest.ReplayFiles.Add(new MigrationReplayEntry
                {
                    MatchId = match.Id,
                    SessionId = match.SessionId,
                    Label = match.Label,
                    OriginalPath = match.ArchivedFilePath,
                    ZipPath = zipPath,
                    SizeBytes = info.Length,
                    Sha256 = Sha256File(match.ArchivedFilePath)
                });
            }

            using (var zipStream = new FileStream(fullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(tempDb, "nexus.db", CompressionLevel.Optimal);
                var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
                using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
                    writer.Write(JsonSerializer.Serialize(manifest, JsonOpts));

                if (includeReplays)
                {
                    foreach (var entry in manifest.ReplayFiles)
                    {
                        if (!File.Exists(entry.OriginalPath)) continue;
                        zip.CreateEntryFromFile(entry.OriginalPath, entry.ZipPath, CompressionLevel.Optimal);
                    }
                }
            }

            return new MigrationExportResult
            {
                Ok = true,
                Path = fullPath,
                Bytes = new FileInfo(fullPath).Length,
                Counts = counts,
                ReplayFiles = manifest.ReplayFiles.Count,
                ReplayBytes = manifest.ReplayFiles.Sum(r => r.SizeBytes),
                IncludeReplays = includeReplays,
                Message = includeReplays
                    ? $"Migration bundle saved with {manifest.ReplayFiles.Count} replay file(s)."
                    : "Migration bundle saved. Replay files were not included."
            };
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    public MigrationPreview Preview(string bundlePath)
    {
        var preview = new MigrationPreview { Path = bundlePath ?? string.Empty };
        if (string.IsNullOrWhiteSpace(bundlePath) || !File.Exists(bundlePath))
        {
            preview.Message = "Migration bundle was not found.";
            return preview;
        }
        preview.SizeBytes = new FileInfo(bundlePath).Length;
        var tempDir = Path.Combine(Path.GetTempPath(), "nexus-bundle-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var zip = ZipFile.OpenRead(bundlePath);
            var manifestEntry = zip.GetEntry("manifest.json");
            var dbEntry = zip.GetEntry("nexus.db");
            if (manifestEntry == null || dbEntry == null)
            {
                preview.Message = "This file is not a NEXUS migration bundle.";
                return preview;
            }
            BundleManifest? manifest;
            using (var stream = manifestEntry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                manifest = JsonSerializer.Deserialize<BundleManifest>(reader.ReadToEnd(), JsonOpts);
            if (manifest == null || manifest.FormatVersion < 1)
            {
                preview.Message = "The bundle manifest is invalid.";
                return preview;
            }
            preview.FormatVersion = manifest.FormatVersion;
            preview.AppVersion = manifest.AppVersion;
            preview.CreatedAtUtc = manifest.CreatedAtUtc;
            preview.IncludeReplays = manifest.IncludeReplays;
            preview.ReplayFiles = manifest.ReplayFiles ?? new List<MigrationReplayEntry>();
            preview.ReplayFileCount = preview.ReplayFiles.Count;
            preview.ReplayBytes = preview.ReplayFiles.Sum(r => r.SizeBytes);

            var tempDb = Path.Combine(tempDir, "nexus.db");
            dbEntry.ExtractToFile(tempDb, overwrite: true);
            var hash = Sha256File(tempDb);
            if (string.IsNullOrWhiteSpace(manifest.DatabaseSha256) ||
                !hash.Equals(manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
            {
                preview.Message = "The database checksum does not match the manifest. The bundle may be damaged.";
                return preview;
            }
            var check = DatabaseService.ValidateDatabaseFile(tempDb);
            if (!check.ok)
            {
                preview.Message = "The database in this bundle is not valid: " + check.message;
                return preview;
            }
            var dbPreview = DataSafetyService.ReadPreview(tempDb);
            preview.Counts = dbPreview != null
                ? new MigrationCounts
                {
                    Sessions = dbPreview.Sessions,
                    Matches = dbPreview.Matches,
                    TrackedMatches = dbPreview.TrackedMatches,
                    Clips = dbPreview.Clips,
                    Tournaments = dbPreview.Tournaments
                }
                : (manifest.Counts ?? new MigrationCounts());
            preview.ProfileName = dbPreview?.ProfileName ?? string.Empty;
            preview.Valid = true;
            preview.Message = preview.IncludeReplays && preview.ReplayFileCount > 0
                ? $"Bundle is valid. It contains the database and {preview.ReplayFileCount} replay file(s)."
                : "Bundle is valid. It contains the database. Replay files are not included.";
            return preview;
        }
        catch (Exception ex)
        {
            preview.Valid = false;
            preview.Message = "Could not read the migration bundle: " + ex.Message;
            return preview;
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    public MigrationImportResult Import(string bundlePath, bool includeReplays, string archiveFolder, Action<string> restoreDatabase)
    {
        if (restoreDatabase == null) throw new ArgumentNullException(nameof(restoreDatabase));
        var preview = Preview(bundlePath);
        if (!preview.Valid) throw new InvalidOperationException(preview.Message);

        var tempDir = Path.Combine(Path.GetTempPath(), "nexus-bundle-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var result = new MigrationImportResult
        {
            ImportedFrom = preview.Path,
            Counts = preview.Counts
        };
        try
        {
            using var zip = ZipFile.OpenRead(bundlePath);
            var dbEntry = zip.GetEntry("nexus.db") ?? throw new InvalidOperationException("The bundle does not contain a database.");
            var tempDb = Path.Combine(tempDir, "nexus.db");
            dbEntry.ExtractToFile(tempDb, overwrite: true);
            restoreDatabase(tempDb);

            if (includeReplays && preview.IncludeReplays && preview.ReplayFiles.Count > 0 && !string.IsNullOrWhiteSpace(archiveFolder))
            {
                var root = Path.GetFullPath(archiveFolder);
                Directory.CreateDirectory(root);
                foreach (var entry in preview.ReplayFiles)
                {
                    var zipEntry = zip.GetEntry(entry.ZipPath.Replace('\\', '/'));
                    if (zipEntry == null)
                    {
                        result.Warnings.Add($"Replay file for {entry.Label} ({entry.MatchId}) is missing from the bundle.");
                        continue;
                    }
                    var relative = entry.ZipPath.Replace('\\', '/');
                    if (relative.StartsWith("Replays/", StringComparison.OrdinalIgnoreCase))
                        relative = relative.Substring("Replays/".Length);
                    relative = relative.TrimStart('/');
                    var targetPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!targetPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Warnings.Add("Skipped an unsafe replay path in the bundle manifest.");
                        continue;
                    }
                    var targetDir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrWhiteSpace(targetDir)) Directory.CreateDirectory(targetDir);
                    zipEntry.ExtractToFile(targetPath, overwrite: true);
                    var extractedHash = Sha256File(targetPath);
                    if (!string.IsNullOrWhiteSpace(entry.Sha256) && !extractedHash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Warnings.Add($"Checksum mismatch after extracting {entry.Label}. The file may be damaged.");
                        continue;
                    }
                    _db.RelinkMatchArchive(entry.MatchId, targetPath, new FileInfo(targetPath).Length, extractedHash);
                    if (!string.IsNullOrWhiteSpace(entry.SessionId) && !string.IsNullOrWhiteSpace(targetDir))
                    {
                        var session = _db.GetSessionById(entry.SessionId);
                        if (session != null && !string.Equals(session.ArchivePath, targetDir, StringComparison.OrdinalIgnoreCase))
                        {
                            session.ArchivePath = targetDir;
                            _db.UpdateSession(session);
                        }
                    }
                    result.RestoredReplays++;
                    result.RestoredReplayBytes += new FileInfo(targetPath).Length;
                }
            }
            else if (includeReplays && preview.ReplayFiles.Count > 0 && !preview.IncludeReplays)
            {
                result.Warnings.Add("This bundle does not include replay files. Match paths stay as recorded in the database.");
            }
            else if (includeReplays && preview.ReplayFiles.Count > 0)
            {
                result.Warnings.Add("No archive folder is configured, so replay files were not extracted.");
            }

            result.Ok = true;
            result.Message = result.RestoredReplays > 0
                ? $"Migration bundle imported. {result.RestoredReplays} replay file(s) restored."
                : "Migration bundle imported. Your previous database was saved as a safety backup.";
            return result;
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static string SafeName(string? value, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
            sb.Append(invalid.Contains(ch) || ch == '\\' || ch == '/' ? '_' : ch);
        var cleaned = sb.ToString().Trim().TrimEnd('.');
        if (cleaned.Length == 0) cleaned = "item";
        if (cleaned.Length > maxLength) cleaned = cleaned.Substring(0, maxLength).Trim();
        return cleaned;
    }

    private static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }
}
