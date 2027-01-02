using System.Globalization;
using System.IO;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ReplayTimingIssue
{
    public string Kind { get; set; } = string.Empty;
    public string Severity { get; set; } = "warn"; // warn | error
    public string? MatchId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? HeaderStartUtc { get; set; }
    public int? HeaderDurationSeconds { get; set; }
    public string StoredStartUtc { get; set; } = string.Empty;
    public int? StoredDurationSeconds { get; set; }
    public int? MismatchSeconds { get; set; }
    public bool CanApplyHeader { get; set; }
    public bool CanDismiss { get; set; }
}

public sealed class ReplayTimingRow
{
    public string MatchId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Status { get; set; } = "no_file"; // ok | warning | error | no_file
    public string HeaderStartUtc { get; set; } = string.Empty;
    public int? HeaderDurationSeconds { get; set; }
    public uint? HeaderVersion { get; set; }
    public bool HeaderEncrypted { get; set; }
    public string StoredStartUtc { get; set; } = string.Empty;
    public int? StoredDurationSeconds { get; set; }
    public string Detail { get; set; } = string.Empty;
}

public sealed class ReplayTimingReport
{
    public string CheckedAtUtc { get; set; } = string.Empty;
    public int TotalReplays { get; set; }
    public int WithReplayFile { get; set; }
    public int MissingFiles { get; set; }
    public int MissingStarts { get; set; }
    public int MissingLengths { get; set; }
    public int UnreadableHeaders { get; set; }
    public int EncryptedHeaders { get; set; }
    public int TimeMismatches { get; set; }
    public int FarFromSessions { get; set; }
    public List<ReplayTimingIssue> Issues { get; set; } = new();
    public List<ReplayTimingRow> Replays { get; set; } = new();
}

/// <summary>
/// Checks archived replay headers against stored match timing and session times.
/// It also reports timestamps that were refreshed from a replay header during linking.
/// Read-only except explicit ApplyHeaderTiming.
/// </summary>
public sealed class ReplayTimingService
{
    private readonly DatabaseService _db;

    public ReplayTimingService(DatabaseService db)
    {
        _db = db;
    }

    public ReplayTimingReport Scan()
    {
        var report = new ReplayTimingReport { CheckedAtUtc = DateTime.UtcNow.ToString("O") };
        var sessions = _db.GetSessions()
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var matches = _db.GetMatches();
        report.TotalReplays = matches.Count;

        foreach (var match in matches)
        {
            var hasReplayPath = !string.IsNullOrWhiteSpace(match.ArchivedFilePath) || !string.IsNullOrWhiteSpace(match.OriginalFilePath);
            var sessionName = !string.IsNullOrWhiteSpace(match.SessionName)
                ? match.SessionName
                : (match.SessionId != null && sessions.TryGetValue(match.SessionId, out var session) ? session.Name : string.Empty);
            var row = new ReplayTimingRow
            {
                MatchId = match.Id,
                Label = match.Label,
                SessionName = sessionName ?? string.Empty,
                StoredStartUtc = match.RecordedAtUtc,
                StoredDurationSeconds = match.DurationSeconds
            };
            report.Replays.Add(row);

            if (!hasReplayPath)
            {
                row.Status = "no_file";
                row.Detail = "Manual match or data-only row with no replay file.";
                continue;
            }

            var path = FirstExisting(match.ArchivedFilePath, match.OriginalFilePath);
            if (path == null)
            {
                report.MissingFiles++;
                row.Status = "error";
                row.FileName = Path.GetFileName(string.IsNullOrWhiteSpace(match.ArchivedFilePath) ? match.OriginalFilePath : match.ArchivedFilePath);
                row.Path = string.IsNullOrWhiteSpace(match.ArchivedFilePath) ? match.OriginalFilePath : match.ArchivedFilePath;
                row.Detail = "Replay file was not found.";
                report.Issues.Add(new ReplayTimingIssue
                {
                    Kind = "missing_replay",
                    Severity = "error",
                    MatchId = match.Id,
                    Label = match.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = row.FileName,
                    Path = row.Path,
                    Detail = "Replay file was not found. Relink it in Archive Health to restore exact timing.",
                    StoredStartUtc = match.RecordedAtUtc,
                    StoredDurationSeconds = match.DurationSeconds
                });
                continue;
            }

            report.WithReplayFile++;
            row.FileName = Path.GetFileName(path);
            row.Path = path;
            var header = ReplayHeaderParser.Parse(path);
            row.StoredStartUtc = match.RecordedAtUtc;
            row.StoredDurationSeconds = match.DurationSeconds;

            if (!header.IsValid)
            {
                report.UnreadableHeaders++;
                row.Status = "error";
                row.Detail = string.IsNullOrWhiteSpace(header.Error) ? "Replay header could not be read." : header.Error;
                report.Issues.Add(new ReplayTimingIssue
                {
                    Kind = "unreadable_header",
                    Severity = "error",
                    MatchId = match.Id,
                    Label = match.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = row.FileName,
                    Path = path,
                    Detail = "Replay header could not be read: " + row.Detail,
                    StoredStartUtc = match.RecordedAtUtc,
                    StoredDurationSeconds = match.DurationSeconds
                });
                continue;
            }

            var hasIssue = false;
            row.HeaderVersion = header.FileVersion;
            row.HeaderEncrypted = header.IsEncrypted;
            var headerStart = header.RecordedAtUtc?.ToUniversalTime();
            int? headerDuration = header.LengthInMs > 0 ? Math.Max(1, (int)Math.Round(header.LengthInMs / 1000.0)) : null;
            if (headerStart.HasValue) row.HeaderStartUtc = headerStart.Value.ToString("O");
            row.HeaderDurationSeconds = headerDuration;

            if (header.IsEncrypted)
            {
                report.EncryptedHeaders++;
                hasIssue = true;
                report.Issues.Add(new ReplayTimingIssue
                {
                    Kind = "encrypted_header",
                    Severity = "warn",
                    MatchId = match.Id,
                    Label = match.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = row.FileName,
                    Path = path,
                    HeaderStartUtc = row.HeaderStartUtc,
                    HeaderDurationSeconds = headerDuration,
                    StoredStartUtc = match.RecordedAtUtc,
                    StoredDurationSeconds = match.DurationSeconds,
                    Detail = "Replay internals are encrypted. Header timing is still read when present."
                });
            }

            if (!headerStart.HasValue)
            {
                report.MissingStarts++;
                hasIssue = true;
                report.Issues.Add(new ReplayTimingIssue
                {
                    Kind = "missing_start",
                    Severity = "error",
                    MatchId = match.Id,
                    Label = match.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = row.FileName,
                    Path = path,
                    HeaderDurationSeconds = headerDuration,
                    StoredStartUtc = match.RecordedAtUtc,
                    StoredDurationSeconds = match.DurationSeconds,
                    Detail = "Replay header has no start time. NEXUS keeps the stored match time for this replay."
                });
            }

            if (!headerDuration.HasValue)
            {
                report.MissingLengths++;
                hasIssue = true;
                report.Issues.Add(new ReplayTimingIssue
                {
                    Kind = "missing_length",
                    Severity = "error",
                    MatchId = match.Id,
                    Label = match.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = row.FileName,
                    Path = path,
                    HeaderStartUtc = row.HeaderStartUtc,
                    StoredStartUtc = match.RecordedAtUtc,
                    StoredDurationSeconds = match.DurationSeconds,
                    Detail = "Replay header has no length. Clips cannot link to this replay until its header has a length."
                });
            }

            // A stored mismatch means linking already refreshed the match time from the replay header.
            if (match.TimingMismatchSeconds is >= 120)
            {
                report.TimeMismatches++;
                hasIssue = true;
                var minutes = Math.Round(match.TimingMismatchSeconds.Value / 60.0, 1);
                report.Issues.Add(new ReplayTimingIssue
                {
                    Kind = "time_mismatch",
                    Severity = "warn",
                    MatchId = match.Id,
                    Label = match.Label,
                    SessionName = sessionName ?? string.Empty,
                    FileName = row.FileName,
                    Path = path,
                    HeaderStartUtc = row.HeaderStartUtc,
                    HeaderDurationSeconds = headerDuration,
                    StoredStartUtc = match.RecordedAtUtc,
                    StoredDurationSeconds = match.DurationSeconds,
                    MismatchSeconds = match.TimingMismatchSeconds,
                    CanApplyHeader = headerStart.HasValue && headerDuration.HasValue,
                    CanDismiss = true,
                    Detail = $"Replay header time differed from the stored match time by about {minutes} minute(s). The stored time now uses the replay header."
                });
            }
            else if (headerStart.HasValue && !string.IsNullOrWhiteSpace(match.RecordedAtUtc))
            {
                var stored = ParseUtc(match.RecordedAtUtc);
                if (stored != DateTime.MinValue)
                {
                    var diff = (int)Math.Abs((headerStart.Value - stored).TotalSeconds);
                    if (diff >= 120)
                    {
                        report.TimeMismatches++;
                        hasIssue = true;
                        report.Issues.Add(new ReplayTimingIssue
                        {
                            Kind = "time_mismatch",
                            Severity = "warn",
                            MatchId = match.Id,
                            Label = match.Label,
                            SessionName = sessionName ?? string.Empty,
                            FileName = row.FileName,
                            Path = path,
                            HeaderStartUtc = row.HeaderStartUtc,
                            HeaderDurationSeconds = headerDuration,
                            StoredStartUtc = match.RecordedAtUtc,
                            StoredDurationSeconds = match.DurationSeconds,
                            MismatchSeconds = diff,
                            CanApplyHeader = true,
                            Detail = $"Replay header starts at {headerStart.Value:yyyy-MM-dd HH:mm:ss} UTC, about {Math.Round(diff / 60.0, 1)} minute(s) from the stored match time."
                        });
                    }
                }
            }

            // Flag replays far outside their session time.
            if (headerStart.HasValue && match.SessionId != null && sessions.TryGetValue(match.SessionId, out var sessionRec))
            {
                var sessionStart = ParseUtc(sessionRec.StartedAtUtc);
                var sessionEnd = ParseUtc(sessionRec.EndedAtUtc);
                if (sessionStart != DateTime.MinValue && sessionEnd == DateTime.MinValue)
                {
                    sessionEnd = string.Equals(sessionRec.Status, "active", StringComparison.OrdinalIgnoreCase)
                        ? DateTime.UtcNow
                        : sessionStart;
                }
                if (sessionStart != DateTime.MinValue)
                {
                    var tooEarly = headerStart.Value < sessionStart.AddMinutes(-30);
                    var tooLate = sessionEnd != DateTime.MinValue && headerStart.Value > sessionEnd.AddMinutes(30);
                    if (tooEarly || tooLate)
                    {
                        report.FarFromSessions++;
                        hasIssue = true;
                        report.Issues.Add(new ReplayTimingIssue
                        {
                            Kind = "far_from_session",
                            Severity = "warn",
                            MatchId = match.Id,
                            Label = match.Label,
                            SessionName = sessionName ?? string.Empty,
                            FileName = row.FileName,
                            Path = path,
                            HeaderStartUtc = row.HeaderStartUtc,
                            HeaderDurationSeconds = headerDuration,
                            StoredStartUtc = match.RecordedAtUtc,
                            StoredDurationSeconds = match.DurationSeconds,
                            Detail = $"Replay header time {headerStart.Value:yyyy-MM-dd HH:mm} UTC is far outside its session time ({sessionStart:yyyy-MM-dd HH:mm} to {(sessionEnd == DateTime.MinValue ? "open" : sessionEnd.ToString("yyyy-MM-dd HH:mm"))} UTC)."
                        });
                    }
                }
            }

            row.Status = !hasIssue ? "ok" : "warning";
            if (!hasIssue) row.Detail = "Replay header time and length match the stored match.";
            else if (report.Issues.Any(i => i.MatchId == match.Id && i.Severity == "error")) row.Status = "error";
        }

        return report;
    }

    /// <summary>Stores the replay header time and length on the match and clears its old mismatch warning.</summary>
    public bool ApplyHeaderTiming(string matchId)
    {
        var match = _db.GetMatchById(matchId);
        if (match == null) return false;
        var path = FirstExisting(match.ArchivedFilePath, match.OriginalFilePath);
        if (path == null) return false;
        var header = ReplayHeaderParser.Parse(path);
        if (!header.IsValid || !header.RecordedAtUtc.HasValue || header.LengthInMs <= 0) return false;
        var start = header.RecordedAtUtc.Value.ToUniversalTime();
        var duration = Math.Max(1, (int)Math.Round(header.LengthInMs / 1000.0));
        _db.UpdateMatchTiming(match.Id, start.ToString("O"), duration);
        _db.SetMatchTimingMismatch(match.Id, null);
        return true;
    }

    public bool DismissWarning(string matchId)
    {
        var match = _db.GetMatchById(matchId);
        if (match == null) return false;
        _db.SetMatchTimingMismatch(matchId, null);
        return true;
    }

    private static string? FirstExisting(string? archived, string? original)
    {
        if (!string.IsNullOrWhiteSpace(archived) && File.Exists(archived)) return archived;
        if (!string.IsNullOrWhiteSpace(original) && File.Exists(original)) return original;
        return null;
    }

    private static DateTime ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return DateTime.MinValue;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt.ToUniversalTime()
            : DateTime.MinValue;
    }
}
