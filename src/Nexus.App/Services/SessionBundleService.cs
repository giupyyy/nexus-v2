using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexus.App.Models;
using Nexus.App.Services.Tracking;

namespace Nexus.App.Services;

public sealed class SessionBundleCounts
{
    public int Matches { get; set; }
    public int TrackedMatches { get; set; }
    public int Notes { get; set; }
    public int Clips { get; set; }
    public int ReplayFiles { get; set; }
}

public sealed class SessionBundleFileEntry
{
    public string? MatchId { get; set; }
    public string? ClipId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ZipPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class SessionBundleExportResult
{
    public bool Ok { get; set; }
    public bool Cancelled { get; set; }
    public string Path { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public int Matches { get; set; }
    public int Tracked { get; set; }
    public int Notes { get; set; }
    public int Replays { get; set; }
    public int Clips { get; set; }
    public long Bytes { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class SessionBundlePreview
{
    public bool Valid { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int FormatVersion { get; set; }
    public string AppVersion { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string StartedAtUtc { get; set; } = string.Empty;
    public bool IncludeReplays { get; set; }
    public bool IncludeClips { get; set; }
    public int Matches { get; set; }
    public int Tracked { get; set; }
    public int Notes { get; set; }
    public int ReplayFiles { get; set; }
    public int IncludedReplayFiles { get; set; }
    public int ClipFiles { get; set; }
    public int IncludedClipFiles { get; set; }
}

public sealed class SessionBundleImportResult
{
    public bool Ok { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public int Matches { get; set; }
    public int Tracked { get; set; }
    public int Notes { get; set; }
    public int Replays { get; set; }
    public int Clips { get; set; }
    public long RestoredReplayBytes { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// One-session transfer bundle: manifest, stats, notes, optional replay files and optional linked clips.
/// Contains no settings, API keys, local paths or unrelated sessions. Sources are never changed or deleted.
/// </summary>
public sealed class SessionBundleService
{
    private const int FormatVersion = 1;
    private const string BundleKind = "nexus-session";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService? _clips;

    public SessionBundleService(DatabaseService db, SettingsService settings, ClipLibraryService? clips = null)
    {
        _db = db;
        _settings = settings;
        _clips = clips;
    }

    private sealed class BundleManifest
    {
        public int FormatVersion { get; set; } = SessionBundleService.FormatVersion;
        public string Kind { get; set; } = BundleKind;
        public string AppVersion { get; set; } = string.Empty;
        public string CreatedAtUtc { get; set; } = string.Empty;
        public bool IncludeReplays { get; set; }
        public bool IncludeClips { get; set; }
        public SessionBundleSession? Session { get; set; }
        public List<SessionBundleMatch> Matches { get; set; } = new();
        public List<TrackedMatch> TrackedMatches { get; set; } = new();
        public List<SessionBundleNote> Notes { get; set; } = new();
        public List<SessionBundleClip> Clips { get; set; } = new();
        public List<SessionBundleFileEntry> ReplayFiles { get; set; } = new();
        public List<SessionBundleFileEntry> ClipFiles { get; set; } = new();
    }

    private sealed class SessionBundleSession
    {
        public string Name { get; set; } = string.Empty;
        public string Mode { get; set; } = string.Empty;
        public string StartedAtUtc { get; set; } = string.Empty;
        public string? EndedAtUtc { get; set; }
        public string Status { get; set; } = "completed";
        public string Notes { get; set; } = string.Empty;
        public string Game { get; set; } = string.Empty;
    }

    private sealed class SessionBundleMatch
    {
        public string Id { get; set; } = string.Empty;
        public int GameNumber { get; set; }
        public string Label { get; set; } = string.Empty;
        public string OriginalFileName { get; set; } = string.Empty;
        public string FileHash { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public string RecordedAtUtc { get; set; } = string.Empty;
        public int? DurationSeconds { get; set; }
        public uint? Changelist { get; set; }
        public bool IsEncrypted { get; set; }
        public string Mode { get; set; } = string.Empty;
        public int? Placement { get; set; }
        public int? Eliminations { get; set; }
        public int? Deaths { get; set; }
        public int? Assists { get; set; }
        public int? DamageDealt { get; set; }
        public int? DamageTaken { get; set; }
        public string DropSpot { get; set; } = string.Empty;
        public string Tags { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        public string CreatedAtUtc { get; set; } = string.Empty;
    }

    private sealed class SessionBundleNote
    {
        public string Text { get; set; } = string.Empty;
        public string CreatedAtUtc { get; set; } = string.Empty;
    }

    private sealed class SessionBundleClip
    {
        public string Id { get; set; } = string.Empty;
        public string? MatchId { get; set; }
        public string? TrackedMatchId { get; set; }
        public string? SessionId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string FolderGroup { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public string CreatedAtUtc { get; set; } = string.Empty;
        public string ModifiedAtUtc { get; set; } = string.Empty;
        public bool IsFavorite { get; set; }
        public string Tags { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
    }

    public SessionBundleExportResult Export(string sessionId, string bundlePath, bool includeReplays, bool includeClips, string appVersion)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) throw new InvalidOperationException("Choose a session to export.");
        var session = _db.GetSessionById(sessionId)
            ?? throw new InvalidOperationException("Session was not found.");
        if (string.IsNullOrWhiteSpace(bundlePath)) throw new InvalidOperationException("Choose where to save the session bundle.");

        var fullPath = Path.GetFullPath(bundlePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(fullPath)) File.Delete(fullPath);

        var matches = _db.GetMatches(session.Id, null);
        var archivedHashes = new HashSet<string>(
            matches.Where(m => !string.IsNullOrWhiteSpace(m.FileHash)).Select(m => m.FileHash),
            StringComparer.OrdinalIgnoreCase);
        var tracked = new TrackingRepository(_db).GetTrackedMatches(null, 5000)
            .Where(t => string.Equals(t.SessionId, session.Id, StringComparison.OrdinalIgnoreCase))
            .Where(t => string.IsNullOrWhiteSpace(t.ExternalId) || !archivedHashes.Contains(t.ExternalId))
            .ToList();
        var matchIds = new HashSet<string>(matches.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        var trackedIds = new HashSet<string>(tracked.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
        // Include clips linked by archived match, tracked match or session time.
        var clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips())
            .Where(c => string.Equals(c.SessionId, session.Id, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(c.MatchId) && matchIds.Contains(c.MatchId!))
                || (!string.IsNullOrWhiteSpace(c.TrackedMatchId) && trackedIds.Contains(c.TrackedMatchId!)))
            .OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var notes = _db.GetSessionNotes(session.Id);
        _ = _clips; // kept in the constructor for callers that already pass it; metadata comes from the shared database.

        var manifest = new BundleManifest
        {
            AppVersion = appVersion ?? string.Empty,
            CreatedAtUtc = DateTime.UtcNow.ToString("O"),
            IncludeReplays = includeReplays,
            IncludeClips = includeClips,
            Session = new SessionBundleSession
            {
                Name = session.Name,
                Mode = session.Mode,
                StartedAtUtc = session.StartedAtUtc,
                EndedAtUtc = session.EndedAtUtc,
                Status = session.Status,
                Notes = session.Notes,
                Game = session.Game
            },
            Matches = matches.OrderBy(m => m.GameNumber).ThenBy(m => m.RecordedAtUtc, StringComparer.Ordinal).Select(m => new SessionBundleMatch
            {
                Id = m.Id,
                GameNumber = m.GameNumber,
                Label = m.Label,
                OriginalFileName = string.IsNullOrWhiteSpace(m.OriginalFileName) ? Path.GetFileName(m.ArchivedFilePath ?? string.Empty) : m.OriginalFileName,
                FileHash = m.FileHash,
                FileSizeBytes = m.FileSizeBytes,
                RecordedAtUtc = m.RecordedAtUtc,
                DurationSeconds = m.DurationSeconds,
                Changelist = m.Changelist,
                IsEncrypted = m.IsEncrypted,
                Mode = m.Mode,
                Placement = m.Placement,
                Eliminations = m.Eliminations,
                Deaths = m.Deaths,
                Assists = m.Assists,
                DamageDealt = m.DamageDealt,
                DamageTaken = m.DamageTaken,
                DropSpot = m.DropSpot,
                Tags = m.Tags,
                Notes = m.Notes,
                CreatedAtUtc = m.CreatedAtUtc
            }).ToList(),
            TrackedMatches = tracked,
            Notes = notes.Select(n => new SessionBundleNote { Text = n.Text, CreatedAtUtc = n.CreatedAtUtc }).ToList(),
            Clips = clips.Select(c => new SessionBundleClip
            {
                Id = c.Id,
                MatchId = c.MatchId,
                TrackedMatchId = c.TrackedMatchId,
                SessionId = c.SessionId,
                FileName = c.FileName,
                FolderGroup = c.FolderGroup,
                FileSizeBytes = c.FileSizeBytes,
                CreatedAtUtc = c.CreatedAtUtc,
                ModifiedAtUtc = c.ModifiedAtUtc,
                IsFavorite = c.IsFavorite,
                Tags = c.Tags,
                Notes = c.Notes
            }).ToList()
        };

        var usedZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in matches)
        {
            var source = (match.ArchivedFilePath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) continue;
            var fileName = SafeName(Path.GetFileName(source), 140);
            var zipPath = UniqueZipPath($"replays/{fileName}", usedZipPaths);
            try
            {
                manifest.ReplayFiles.Add(new SessionBundleFileEntry
                {
                    MatchId = match.Id,
                    Label = match.Label,
                    FileName = fileName,
                    ZipPath = zipPath,
                    SizeBytes = new FileInfo(source).Length,
                    Sha256 = Sha256File(source)
                });
            }
            catch { }
        }
        foreach (var clip in clips)
        {
            var source = (clip.FilePath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) continue;
            var fileName = SafeName(Path.GetFileName(source), 140);
            var zipPath = UniqueZipPath($"clips/{fileName}", usedZipPaths);
            try
            {
                manifest.ClipFiles.Add(new SessionBundleFileEntry
                {
                    ClipId = clip.Id,
                    MatchId = clip.MatchId,
                    Label = clip.FileName,
                    FileName = fileName,
                    ZipPath = zipPath,
                    SizeBytes = new FileInfo(source).Length,
                    Sha256 = Sha256File(source)
                });
            }
            catch { }
        }

        using (var zipStream = new FileStream(fullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
        {
            var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
                writer.Write(JsonSerializer.Serialize(manifest, JsonOpts));

            var summaryEntry = zip.CreateEntry("summary.txt", CompressionLevel.Optimal);
            using (var writer = new StreamWriter(summaryEntry.Open(), new UTF8Encoding(false)))
                writer.Write(BuildSummary(manifest, includeReplays, includeClips));

            if (includeReplays)
            {
                foreach (var entry in manifest.ReplayFiles)
                {
                    var match = matches.FirstOrDefault(m => string.Equals(m.Id, entry.MatchId, StringComparison.OrdinalIgnoreCase));
                    var source = match?.ArchivedFilePath ?? string.Empty;
                    if (!File.Exists(source)) continue;
                    try { zip.CreateEntryFromFile(source, entry.ZipPath, CompressionLevel.Optimal); } catch { }
                }
            }
            if (includeClips)
            {
                foreach (var entry in manifest.ClipFiles)
                {
                    var clip = clips.FirstOrDefault(c => string.Equals(c.Id, entry.ClipId, StringComparison.OrdinalIgnoreCase));
                    var source = clip?.FilePath ?? string.Empty;
                    if (!File.Exists(source)) continue;
                    try { zip.CreateEntryFromFile(source, entry.ZipPath, CompressionLevel.Optimal); } catch { }
                }
            }
        }

        var replaysIncluded = manifest.ReplayFiles.Count(e => zipContains(fullPath, e.ZipPath));
        var clipsIncluded = manifest.ClipFiles.Count(e => zipContains(fullPath, e.ZipPath));
        return new SessionBundleExportResult
        {
            Ok = true,
            Path = fullPath,
            SessionId = session.Id,
            SessionName = session.Name,
            Matches = matches.Count,
            Tracked = tracked.Count,
            Notes = notes.Count,
            Replays = replaysIncluded,
            Clips = clipsIncluded,
            Bytes = new FileInfo(fullPath).Length,
            Message = $"Session bundle saved: {matches.Count} match(es), {notes.Count} note(s), {replaysIncluded} replay file(s), {clipsIncluded} clip file(s)."
        };
    }

    public SessionBundlePreview Preview(string bundlePath)
    {
        var preview = new SessionBundlePreview { Path = bundlePath ?? string.Empty };
        if (string.IsNullOrWhiteSpace(bundlePath) || !File.Exists(bundlePath))
        {
            preview.Message = "Session bundle was not found.";
            return preview;
        }
        try
        {
            preview.SizeBytes = new FileInfo(bundlePath).Length;
            using var zip = ZipFile.OpenRead(bundlePath);
            if (!EntriesAreSafe(zip))
            {
                preview.Message = "This session bundle contains unsafe file paths.";
                return preview;
            }
            var manifestEntry = zip.GetEntry("manifest.json");
            if (manifestEntry == null)
            {
                preview.Message = "This file is not a NEXUS session bundle.";
                return preview;
            }
            BundleManifest? manifest;
            using (var stream = manifestEntry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                manifest = JsonSerializer.Deserialize<BundleManifest>(reader.ReadToEnd(), JsonOpts);
            if (manifest == null || !string.Equals(manifest.Kind, BundleKind, StringComparison.OrdinalIgnoreCase) || manifest.FormatVersion < 1)
            {
                preview.Message = "The session bundle manifest is invalid.";
                return preview;
            }
            if (string.IsNullOrWhiteSpace(manifest.Session?.Name))
            {
                preview.Message = "The session bundle does not contain a session.";
                return preview;
            }
            var replayPaths = manifest.ReplayFiles ?? new List<SessionBundleFileEntry>();
            var clipPaths = manifest.ClipFiles ?? new List<SessionBundleFileEntry>();
            if (replayPaths.Any(e => !IsSafeZipPath(e.ZipPath)) || clipPaths.Any(e => !IsSafeZipPath(e.ZipPath)))
            {
                preview.Message = "The session bundle contains unsafe file paths.";
                return preview;
            }
            preview.FormatVersion = manifest.FormatVersion;
            preview.AppVersion = manifest.AppVersion;
            preview.CreatedAtUtc = manifest.CreatedAtUtc;
            preview.SessionName = manifest.Session?.Name ?? string.Empty;
            preview.Game = manifest.Session?.Game ?? string.Empty;
            preview.StartedAtUtc = manifest.Session?.StartedAtUtc ?? string.Empty;
            preview.IncludeReplays = manifest.IncludeReplays;
            preview.IncludeClips = manifest.IncludeClips;
            preview.Matches = manifest.Matches?.Count ?? 0;
            preview.Tracked = manifest.TrackedMatches?.Count ?? 0;
            preview.Notes = manifest.Notes?.Count ?? 0;
            preview.ReplayFiles = replayPaths.Count;
            preview.ClipFiles = clipPaths.Count;
            preview.IncludedReplayFiles = replayPaths.Count(e => zip.GetEntry(NormalizeZipPath(e.ZipPath)) != null || zip.GetEntry(e.ZipPath) != null);
            preview.IncludedClipFiles = clipPaths.Count(e => zip.GetEntry(NormalizeZipPath(e.ZipPath)) != null || zip.GetEntry(e.ZipPath) != null);
            preview.Valid = true;
            preview.Message = $"Valid session bundle: {preview.SessionName} · {preview.Matches} match(es), {preview.Tracked} tracked, {preview.Notes} note(s), {preview.IncludedReplayFiles} replay file(s), {preview.IncludedClipFiles} clip file(s).";
            return preview;
        }
        catch (Exception ex)
        {
            preview.Valid = false;
            preview.Message = "Could not read the session bundle: " + ex.Message;
            return preview;
        }
    }

    public SessionBundleImportResult Import(string bundlePath, bool includeReplays, bool includeClips, string archiveFolder, string? clipsFolder)
    {
        var preview = Preview(bundlePath);
        if (!preview.Valid) throw new InvalidOperationException(preview.Message);
        if (string.IsNullOrWhiteSpace(archiveFolder)) throw new InvalidOperationException("Choose an archive folder before importing a session bundle.");
        var archiveRoot = Path.GetFullPath(archiveFolder);
        Directory.CreateDirectory(archiveRoot);

        BundleManifest manifest;
        using (var readZip = ZipFile.OpenRead(bundlePath))
        using (var stream = readZip.GetEntry("manifest.json")!.Open())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            manifest = JsonSerializer.Deserialize<BundleManifest>(reader.ReadToEnd(), JsonOpts)
                ?? throw new InvalidOperationException("The session bundle manifest is invalid.");

        var sourceSession = manifest.Session!;
        var sessionId = "ses-" + Guid.NewGuid().ToString("N");
        var shortId = sessionId[^8..];
        var gameFolder = SafeName(string.IsNullOrWhiteSpace(sourceSession.Game) ? "general" : sourceSession.Game, 40);
        var sessionLabel = SafeName(sourceSession.Name, 60);
        var sessionArchiveDir = UniqueDirectoryPath(Path.Combine(archiveRoot, gameFolder, $"{sessionLabel}_{shortId}"));

        var oldToNewMatchIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var newMatches = new List<MatchRecord>();
        var gameNumber = 0;
        foreach (var m in manifest.Matches ?? new List<SessionBundleMatch>())
        {
            gameNumber++;
            var newId = "match-" + Guid.NewGuid().ToString("N");
            if (!string.IsNullOrWhiteSpace(m.Id)) oldToNewMatchIds.TryAdd(m.Id, newId);
            var recorded = m.RecordedAtUtc;
            if (string.IsNullOrWhiteSpace(recorded)) recorded = DateTime.UtcNow.ToString("O");
            newMatches.Add(new MatchRecord
            {
                Id = newId,
                SessionId = sessionId,
                TournamentId = null,
                GameNumber = m.GameNumber > 0 ? m.GameNumber : gameNumber,
                Label = string.IsNullOrWhiteSpace(m.Label) ? $"Game {gameNumber}" : m.Label,
                OriginalFileName = m.OriginalFileName ?? string.Empty,
                OriginalFilePath = string.Empty,
                ArchivedFilePath = string.Empty,
                FileHash = string.IsNullOrWhiteSpace(m.FileHash) ? "bundle-" + Guid.NewGuid().ToString("N") : m.FileHash,
                FileSizeBytes = m.FileSizeBytes,
                RecordedAtUtc = recorded,
                DurationSeconds = m.DurationSeconds,
                Changelist = m.Changelist,
                IsEncrypted = m.IsEncrypted,
                Mode = m.Mode ?? string.Empty,
                Placement = m.Placement,
                Eliminations = m.Eliminations,
                Deaths = m.Deaths,
                Assists = m.Assists,
                DamageDealt = m.DamageDealt,
                DamageTaken = m.DamageTaken,
                DropSpot = m.DropSpot ?? string.Empty,
                Tags = m.Tags ?? string.Empty,
                Notes = m.Notes ?? string.Empty,
                CreatedAtUtc = string.IsNullOrWhiteSpace(m.CreatedAtUtc) ? recorded : m.CreatedAtUtc,
                StatsComplete = m.Placement.HasValue && m.Eliminations.HasValue
            });
        }
        var matchById = newMatches.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var newMatchByOldId = new Dictionary<string, MatchRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in oldToNewMatchIds)
            if (matchById.TryGetValue(pair.Value, out var nm)) newMatchByOldId[pair.Key] = nm;

        var result = new SessionBundleImportResult { SessionId = sessionId, SessionName = sourceSession.Name };
        var extractedReplayFiles = new List<string>();
        using var zip = ZipFile.OpenRead(bundlePath);
        if (includeReplays && manifest.IncludeReplays)
        {
            foreach (var entry in manifest.ReplayFiles ?? new List<SessionBundleFileEntry>())
            {
                if (string.IsNullOrWhiteSpace(entry.MatchId) || !oldToNewMatchIds.TryGetValue(entry.MatchId, out var newMatchId)) continue;
                if (!matchById.TryGetValue(newMatchId, out var match)) continue;
                var zipEntry = FindEntry(zip, entry.ZipPath);
                if (zipEntry == null)
                {
                    result.Warnings.Add($"Replay file for {entry.Label} ({entry.FileName}) is missing from the bundle.");
                    continue;
                }
                try
                {
                    Directory.CreateDirectory(sessionArchiveDir);
                    var target = UniqueFilePath(Path.Combine(sessionArchiveDir, SafeName(entry.FileName, 140)));
                    zipEntry.ExtractToFile(target, overwrite: false);
                    var hash = Sha256File(target);
                    if (!string.IsNullOrWhiteSpace(entry.Sha256) && !hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(target); } catch { }
                        result.Warnings.Add($"Replay checksum mismatch for {entry.FileName}. The file was skipped.");
                        continue;
                    }
                    match.ArchivedFilePath = target;
                    match.OriginalFileName = string.IsNullOrWhiteSpace(match.OriginalFileName) ? Path.GetFileName(target) : match.OriginalFileName;
                    match.FileSizeBytes = new FileInfo(target).Length;
                    match.FileHash = hash;
                    extractedReplayFiles.Add(target);
                    result.Replays++;
                    result.RestoredReplayBytes += match.FileSizeBytes;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Could not restore replay {entry.FileName}: {ex.Message}");
                }
            }
        }
        else if (includeReplays && (manifest.ReplayFiles?.Count ?? 0) > 0)
        {
            result.Warnings.Add("This session bundle does not include replay files.");
        }

        var endedAt = sourceSession.EndedAtUtc;
        var status = string.Equals(sourceSession.Status, "active", StringComparison.OrdinalIgnoreCase) ? "completed" : (string.IsNullOrWhiteSpace(sourceSession.Status) ? "completed" : sourceSession.Status);
        if (string.Equals(sourceSession.Status, "active", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(endedAt))
            endedAt = DateTime.UtcNow.ToString("O");
        var newSession = new SessionRecord
        {
            Id = sessionId,
            Name = sourceSession.Name,
            Mode = sourceSession.Mode ?? string.Empty,
            TournamentId = null,
            StartedAtUtc = sourceSession.StartedAtUtc,
            EndedAtUtc = endedAt,
            Status = status,
            ArchivePath = result.Replays > 0 ? sessionArchiveDir : string.Empty,
            Notes = sourceSession.Notes ?? string.Empty,
            Game = sourceSession.Game ?? string.Empty,
            Source = "manual"
        };
        _db.InsertSession(newSession);
        foreach (var match in newMatches)
        {
            _db.InsertMatch(match);
            result.Matches++;
        }

        foreach (var note in manifest.Notes ?? new List<SessionBundleNote>())
        {
            if (string.IsNullOrWhiteSpace(note.Text)) continue;
            try
            {
                var noteId = "note-" + Guid.NewGuid().ToString("N");
                var createdAt = string.IsNullOrWhiteSpace(note.CreatedAtUtc) ? DateTime.UtcNow.ToString("O") : note.CreatedAtUtc;
                _db.SessionToolsTransaction((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO session_notes (id, session_id, text, created_at_utc) VALUES ($id, $sid, $text, $at)";
                    cmd.Parameters.AddWithValue("$id", noteId);
                    cmd.Parameters.AddWithValue("$sid", sessionId);
                    cmd.Parameters.AddWithValue("$text", note.Text);
                    cmd.Parameters.AddWithValue("$at", createdAt);
                    cmd.ExecuteNonQuery();
                    return true;
                });
                result.Notes++;
            }
            catch (Exception ex)
            {
                result.Warnings.Add("Could not restore a session note: " + ex.Message);
            }
        }

        var trackingRepo = new TrackingRepository(_db);
        foreach (var old in manifest.TrackedMatches ?? new List<TrackedMatch>())
        {
            try
            {
                var copy = new TrackedMatch
                {
                    Id = "trk-" + Guid.NewGuid().ToString("N"),
                    Game = old.Game,
                    ExternalId = "bundle-" + Guid.NewGuid().ToString("N"),
                    SessionId = sessionId,
                    Mode = old.Mode ?? string.Empty,
                    Map = old.Map ?? string.Empty,
                    Agent = old.Agent ?? string.Empty,
                    Kills = old.Kills,
                    Deaths = old.Deaths,
                    Assists = old.Assists,
                    Damage = old.Damage,
                    Placement = old.Placement,
                    Score = old.Score,
                    Win = old.Win,
                    DurationSeconds = old.DurationSeconds,
                    StartedAtUtc = old.StartedAtUtc,
                    EndedAtUtc = old.EndedAtUtc,
                    Source = string.IsNullOrWhiteSpace(old.Source) ? "manual" : old.Source,
                    Label = old.Label ?? string.Empty,
                    Notes = old.Notes ?? string.Empty,
                    Corrected = old.Corrected,
                    CreatedAtUtc = string.IsNullOrWhiteSpace(old.CreatedAtUtc) ? DateTime.UtcNow.ToString("O") : old.CreatedAtUtc,
                    Extra = old.Extra != null ? new Dictionary<string, double>(old.Extra) : new Dictionary<string, double>(),
                    IsFavorite = old.IsFavorite
                };
                if (trackingRepo.InsertTrackedMatch(copy)) result.Tracked++;
            }
            catch (Exception ex)
            {
                result.Warnings.Add("Could not restore a tracked match: " + ex.Message);
            }
        }

        if (includeClips && manifest.IncludeClips)
        {
            var clipRoot = ResolveClipFolder(clipsFolder, archiveRoot);
            var clipMeta = (manifest.Clips ?? new List<SessionBundleClip>())
                .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var entry in manifest.ClipFiles ?? new List<SessionBundleFileEntry>())
            {
                if (string.IsNullOrWhiteSpace(entry.ClipId) || !clipMeta.TryGetValue(entry.ClipId, out var meta)) continue;
                var zipEntry = FindEntry(zip, entry.ZipPath);
                if (zipEntry == null)
                {
                    result.Warnings.Add($"Clip file {entry.FileName} is missing from the bundle.");
                    continue;
                }
                try
                {
                    var clipDir = Path.Combine(clipRoot, SafeName(sourceSession.Name, 60));
                    Directory.CreateDirectory(clipDir);
                    var target = UniqueFilePath(Path.Combine(clipDir, SafeName(entry.FileName, 140)));
                    zipEntry.ExtractToFile(target, overwrite: false);
                    var hash = Sha256File(target);
                    if (!string.IsNullOrWhiteSpace(entry.Sha256) && !hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(target); } catch { }
                        result.Warnings.Add($"Clip checksum mismatch for {entry.FileName}. The file was skipped.");
                        continue;
                    }
                    string? newMatchId = null;
                    if (!string.IsNullOrWhiteSpace(meta.MatchId) && oldToNewMatchIds.TryGetValue(meta.MatchId, out var mappedMatch))
                        newMatchId = mappedMatch;
                    var info = new FileInfo(target);
                    _db.UpsertClip(new ClipRecord
                    {
                        Id = "clip-" + Guid.NewGuid().ToString("N"),
                        FileName = Path.GetFileName(target),
                        FilePath = target,
                        FolderGroup = string.IsNullOrWhiteSpace(meta.FolderGroup) ? SafeName(sourceSession.Name, 60) : SafeName(meta.FolderGroup, 90),
                        SourceRoot = clipRoot,
                        FileSizeBytes = info.Length,
                        CreatedAtUtc = string.IsNullOrWhiteSpace(meta.CreatedAtUtc) ? DateTime.UtcNow.ToString("O") : meta.CreatedAtUtc,
                        ModifiedAtUtc = string.IsNullOrWhiteSpace(meta.ModifiedAtUtc) ? DateTime.UtcNow.ToString("O") : meta.ModifiedAtUtc,
                        MatchId = newMatchId,
                        SessionId = sessionId,
                        IsFavorite = meta.IsFavorite,
                        Tags = meta.Tags ?? string.Empty,
                        Notes = meta.Notes ?? string.Empty
                    });
                    result.Clips++;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Could not restore clip {entry.FileName}: {ex.Message}");
                }
            }
        }

        result.Ok = true;
        result.Message = $"Session \"{newSession.Name}\" imported: {result.Matches} match(es), {result.Tracked} tracked, {result.Notes} note(s), {result.Replays} replay file(s), {result.Clips} clip(s).";
        return result;
    }

    private string ResolveClipFolder(string? clipsFolder, string archiveRoot)
    {
        if (!string.IsNullOrWhiteSpace(clipsFolder)) return Path.GetFullPath(clipsFolder);
        var configured = (_settings.Current.ClipFolders ?? new List<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .FirstOrDefault(Directory.Exists);
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        return Path.Combine(archiveRoot, "Session Bundle Clips");
    }

    private static string BuildSummary(BundleManifest manifest, bool includeReplays, bool includeClips)
    {
        var s = manifest.Session ?? new SessionBundleSession();
        var sb = new StringBuilder();
        sb.AppendLine("NEXUS Session Bundle");
        sb.AppendLine("====================");
        sb.AppendLine($"Session: {s.Name}");
        sb.AppendLine($"Game: {s.Game}");
        sb.AppendLine($"Started: {s.StartedAtUtc}");
        if (!string.IsNullOrWhiteSpace(s.EndedAtUtc)) sb.AppendLine($"Ended: {s.EndedAtUtc}");
        sb.AppendLine($"Exported: {manifest.CreatedAtUtc}");
        sb.AppendLine();
        sb.AppendLine($"Matches: {manifest.Matches.Count}");
        sb.AppendLine($"Tracked matches: {manifest.TrackedMatches.Count}");
        sb.AppendLine($"Notes: {manifest.Notes.Count}");
        sb.AppendLine($"Linked clips: {manifest.Clips.Count}");
        sb.AppendLine($"Replay files included: {(includeReplays ? manifest.ReplayFiles.Count : 0)}");
        sb.AppendLine($"Clip files included: {(includeClips ? manifest.ClipFiles.Count : 0)}");
        sb.AppendLine();
        if (manifest.Matches.Count > 0)
        {
            sb.AppendLine("Match list");
            sb.AppendLine("----------");
            foreach (var m in manifest.Matches)
            {
                var bits = new List<string> { m.Label };
                if (m.Placement.HasValue) bits.Add($"place #{m.Placement}");
                if (m.Eliminations.HasValue) bits.Add($"{m.Eliminations} elims");
                if (m.Deaths.HasValue) bits.Add($"{m.Deaths} deaths");
                if (m.Assists.HasValue) bits.Add($"{m.Assists} assists");
                sb.AppendLine("- " + string.Join(" · ", bits));
                if (!string.IsNullOrWhiteSpace(m.Notes)) sb.AppendLine($"  Note: {m.Notes}");
            }
            sb.AppendLine();
        }
        if (manifest.Notes.Count > 0)
        {
            sb.AppendLine("Session notes");
            sb.AppendLine("-------------");
            foreach (var n in manifest.Notes)
                sb.AppendLine($"- [{n.CreatedAtUtc}] {n.Text}");
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(s.Notes))
        {
            sb.AppendLine("Session description");
            sb.AppendLine("-------------------");
            sb.AppendLine(s.Notes);
        }
        return sb.ToString();
    }

    private static string NormalizeZipPath(string path) => (path ?? string.Empty).Replace('\\', '/').TrimStart('/');

    private static bool IsSafeZipPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var norm = path.Replace('\\', '/');
        if (norm.StartsWith("/", StringComparison.Ordinal) || norm.Contains(':')) return false;
        foreach (var part in norm.Split('/'))
            if (part == ".." || part == ".") return false;
        return true;
    }

    private static bool EntriesAreSafe(ZipArchive zip)
    {
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0) continue;
            if (name.StartsWith("/", StringComparison.Ordinal) || name.Contains(':')) return false;
            foreach (var part in name.Split('/'))
                if (part == "..") return false;
        }
        return true;
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string? zipPath)
    {
        var norm = NormalizeZipPath(zipPath ?? string.Empty);
        if (!IsSafeZipPath(norm)) return null;
        return zip.GetEntry(norm) ?? zip.GetEntry(norm.Replace('/', '\\'));
    }

    private static bool zipContains(string zipPath, string entryPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return FindEntry(zip, entryPath) != null;
        }
        catch { return false; }
    }

    private static string UniqueZipPath(string path, HashSet<string> used)
    {
        if (used.Add(path)) return path;
        var dir = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var n = 2;
        while (true)
        {
            var candidate = string.IsNullOrEmpty(dir) ? $"{stem}_{n}{ext}" : $"{dir}/{stem}_{n}{ext}";
            if (used.Add(candidate)) return candidate;
            n++;
        }
    }

    private static string UniqueDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full)) return full;
        var n = 2;
        while (Directory.Exists($"{full}_{n}")) n++;
        return $"{full}_{n}";
    }

    private static string UniqueFilePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) return full;
        var dir = Path.GetDirectoryName(full) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(full);
        var ext = Path.GetExtension(full);
        var n = 2;
        while (File.Exists(Path.Combine(dir, $"{stem} ({n}){ext}"))) n++;
        return Path.Combine(dir, $"{stem} ({n}){ext}");
    }

    private static string SafeName(string? value, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
            sb.Append(invalid.Contains(ch) || ch == '\\' || ch == '/' || ch == ':' ? '_' : ch);
        var cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0) cleaned = "session";
        if (cleaned.Length > maxLength) cleaned = cleaned[..maxLength].Trim().TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "session" : cleaned;
    }

    private static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }
}
