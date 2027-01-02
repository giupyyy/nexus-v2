using System.IO;

namespace Nexus.App.Services;

public sealed class ArchiveGuardIssue
{
    public string Kind { get; set; } = string.Empty; // missing_file | missing_folder
    public string? MatchId { get; set; }
    public string? SessionId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public bool CanRelink { get; set; }
}

public sealed class ArchiveGuardResult
{
    public bool Enabled { get; set; }
    public bool ShouldAlert { get; set; }
    public List<ArchiveGuardIssue> NewIssues { get; set; } = new();
    public List<ArchiveGuardIssue> Issues { get; set; } = new();
    public int TotalIssues { get; set; }
    public int TotalMissingFiles { get; set; }
    public int TotalMissingFolders { get; set; }
    public int DuplicateEntries { get; set; }
    public int OrphanFiles { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string CheckedAtUtc { get; set; } = string.Empty;
}

/// <summary>
/// Quiet background check for archived replay files. It reports only new missing files
/// or session folders, so the same problem does not alert again and again.
/// Duplicate entries and orphan files are counted but do not raise alerts.
/// </summary>
public sealed class ArchiveGuardService
{
    private readonly ArchiveHealthService _archiveHealth;
    private readonly SettingsService _settings;
    private readonly object _gate = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialized;

    public ArchiveGuardService(DatabaseService db, SettingsService settings)
    {
        _settings = settings;
        _archiveHealth = new ArchiveHealthService(db, settings);
    }

    /// <summary>Clears the remembered issues so the next check alerts again.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _seen.Clear();
            _initialized = false;
        }
    }

    public ArchiveGuardResult Check()
    {
        if (!_settings.Current.ArchiveGuardEnabled)
        {
            return new ArchiveGuardResult
            {
                Enabled = false,
                ShouldAlert = false,
                Summary = "Archive guard is off.",
                CheckedAtUtc = DateTime.UtcNow.ToString("O")
            };
        }

        var report = _archiveHealth.Scan();
        var alertIssues = report.Issues
            .Where(i => i.Kind == "missing_file" || i.Kind == "missing_folder")
            .ToList();
        var current = alertIssues
            .Select(i => new { Issue = i, Signature = SignatureOf(i) })
            .ToList();
        var currentSignatures = new HashSet<string>(current.Select(x => x.Signature), StringComparer.OrdinalIgnoreCase);

        List<ArchiveGuardIssue> newIssues;
        bool shouldAlert;
        lock (_gate)
        {
            if (!_initialized)
            {
                _seen.Clear();
                foreach (var sig in currentSignatures) _seen.Add(sig);
                _initialized = true;
                newIssues = alertIssues.Select(ToGuardIssue).ToList();
                shouldAlert = newIssues.Count > 0;
            }
            else
            {
                var fresh = new List<ArchiveGuardIssue>();
                foreach (var item in current)
                {
                    if (_seen.Contains(item.Signature)) continue;
                    fresh.Add(ToGuardIssue(item.Issue));
                    _seen.Add(item.Signature);
                }
                // Forget fixed issues so a file that goes missing again alerts again.
                _seen.RemoveWhere(sig => !currentSignatures.Contains(sig));
                newIssues = fresh;
                shouldAlert = fresh.Count > 0;
            }
        }

        return new ArchiveGuardResult
        {
            Enabled = true,
            ShouldAlert = shouldAlert,
            NewIssues = newIssues,
            Issues = alertIssues.Select(ToGuardIssue).ToList(),
            TotalIssues = alertIssues.Count,
            TotalMissingFiles = report.MissingFiles,
            TotalMissingFolders = report.MissingFolders,
            DuplicateEntries = report.DuplicateEntries,
            OrphanFiles = report.OrphanFiles,
            Summary = BuildSummary(report.MissingFiles, report.MissingFolders),
            CheckedAtUtc = report.CheckedAtUtc
        };
    }

    private static ArchiveGuardIssue ToGuardIssue(ArchiveIssue issue) => new()
    {
        Kind = issue.Kind,
        MatchId = issue.MatchId,
        SessionId = issue.SessionId,
        Label = issue.Label ?? string.Empty,
        SessionName = issue.SessionName ?? string.Empty,
        Path = issue.Path ?? string.Empty,
        Detail = issue.Detail ?? string.Empty,
        CanRelink = issue.CanRelink
    };

    private static string SignatureOf(ArchiveIssue issue)
    {
        var owner = issue.Kind == "missing_folder"
            ? (issue.SessionId ?? string.Empty)
            : (issue.MatchId ?? issue.SessionId ?? string.Empty);
        var path = issue.Path ?? string.Empty;
        try { if (!string.IsNullOrWhiteSpace(path)) path = Path.GetFullPath(path); } catch { path = path.Trim(); }
        return $"{issue.Kind}|{owner}|{path}";
    }

    private static string BuildSummary(int missingFiles, int missingFolders)
    {
        if (missingFiles == 0 && missingFolders == 0) return "Archive is healthy.";
        var parts = new List<string>();
        if (missingFiles > 0) parts.Add($"{missingFiles} archived replay file{(missingFiles == 1 ? " is" : "s are")} missing");
        if (missingFolders > 0) parts.Add($"{missingFolders} session folder{(missingFolders == 1 ? " is" : "s are")} missing");
        return string.Join(" and ", parts) + ".";
    }
}
