using System.Text.RegularExpressions;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ManualGameOption
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Custom { get; set; }
}

public sealed class ManualMatchRequest
{
    public string? SessionId { get; set; }
    public string? SessionName { get; set; }
    public string? Game { get; set; }
    public string? Label { get; set; }
    public string? Map { get; set; }
    public string? Agent { get; set; }
    public int? Placement { get; set; }
    public int? Eliminations { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? DamageDealt { get; set; }
    public int? DurationMinutes { get; set; }
    public string? Notes { get; set; }
    public string? Tags { get; set; }
    public bool? Win { get; set; }
}

public sealed class ManualMatchResult
{
    public bool Ok { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public SessionRecord? Session { get; set; }
    public MatchRecord? Match { get; set; }
}

/// <summary>
/// Adds matches and sessions by hand for games without a safe automatic data source
/// (Apex Legends, Overwatch 2, Marvel Rivals, or any custom game name).
/// Everything stays in the local NEXUS database; no capture or game access is used.
/// </summary>
public sealed class ManualTrackingService
{
    private static readonly ManualGameOption[] KnownGames =
    {
        new() { Id = "apex", Name = "Apex Legends" },
        new() { Id = "overwatch2", Name = "Overwatch 2" },
        new() { Id = "marvel_rivals", Name = "Marvel Rivals" }
    };

    private readonly DatabaseService _db;
    private readonly SettingsService _settings;

    public ManualTrackingService(DatabaseService db, SettingsService settings)
    {
        _db = db;
        _settings = settings;
    }

    public static List<ManualGameOption> GetSupportedGames()
    {
        var list = KnownGames.Select(g => new ManualGameOption { Id = g.Id, Name = g.Name }).ToList();
        list.Add(new ManualGameOption { Id = "custom", Name = "Custom game", Custom = true });
        return list;
    }

    /// <summary>Maps a game name to a stable id and a display name. Custom names become a safe slug.</summary>
    public static string NormalizeGame(string? game, out string displayName)
    {
        var raw = (game ?? string.Empty).Trim();
        if (raw.Length == 0)
            throw new InvalidOperationException("Choose a game or enter a custom game name.");

        var compact = Regex.Replace(raw.ToLowerInvariant(), @"\s+", " ");
        switch (compact)
        {
            case "apex":
            case "apex legends":
                displayName = "Apex Legends";
                return "apex";
            case "overwatch":
            case "overwatch 2":
            case "overwatch2":
                displayName = "Overwatch 2";
                return "overwatch2";
            case "marvel rivals":
            case "marvel_rivals":
            case "marvelrivals":
                displayName = "Marvel Rivals";
                return "marvel_rivals";
        }

        var cleaned = new string(raw
            .Select(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '_' || ch == '-' || ch == '.'
                ? char.ToLowerInvariant(ch)
                : '-')
            .ToArray());
        cleaned = Regex.Replace(cleaned, @"[\s_.]+", "-").Trim('-');
        cleaned = Regex.Replace(cleaned, "-+", "-");
        if (cleaned.Length == 0)
            throw new InvalidOperationException("Enter a valid game name.");
        if (cleaned.Length > 60) cleaned = cleaned[..60].Trim('-');
        displayName = raw;
        return cleaned;
    }

    public ManualMatchResult Create(ManualMatchRequest? request)
    {
        if (request == null) throw new InvalidOperationException("Missing manual match data.");

        var gameId = NormalizeGame(request.Game, out _);

        var placement = request.Placement;
        if (placement.HasValue && placement.Value < 1)
            throw new InvalidOperationException("Placement must be 1 or higher.");
        if (request.Win == true)
        {
            if (!placement.HasValue)
                placement = 1;
            else if (placement.Value != 1)
                throw new InvalidOperationException("A win must have placement 1.");
        }

        var eliminations = NonNegative(request.Eliminations, "Eliminations");
        var deaths = NonNegative(request.Deaths, "Deaths");
        var assists = NonNegative(request.Assists, "Assists");
        var damageDealt = NonNegative(request.DamageDealt, "Damage dealt");
        var durationMinutes = NonNegative(request.DurationMinutes, "Duration");
        if (durationMinutes.HasValue && durationMinutes.Value > 24 * 60)
            throw new InvalidOperationException("Duration cannot be more than 24 hours.");
        int? durationSeconds = durationMinutes.HasValue ? durationMinutes.Value * 60 : null;

        // Validate everything before creating a session, so a rejected form does not leave an empty session behind.
        SessionRecord? session = null;
        var sessionId = (request.SessionId ?? string.Empty).Trim();
        if (sessionId.Length > 0)
        {
            session = _db.GetSessionById(sessionId)
                ?? throw new InvalidOperationException("The selected session was not found.");
        }
        else
        {
            var sessionName = (request.SessionName ?? string.Empty).Trim();
            if (sessionName.Length == 0)
                throw new InvalidOperationException("Choose an existing session or enter a new session name.");
            var nowStamp = DateTime.UtcNow.ToString("O");
            session = new SessionRecord
            {
                Id = "ses-" + Guid.NewGuid().ToString("N")[..12],
                Name = sessionName,
                Mode = "Manual",
                StartedAtUtc = nowStamp,
                EndedAtUtc = nowStamp,
                Status = "completed",
                ArchivePath = string.Empty,
                Notes = string.Empty,
                Game = gameId,
                Source = "manual"
            };
            _db.InsertSession(session);
        }

        var existingMatches = _db.GetMatches(sessionId: session.Id);
        var nextNumber = existingMatches.Select(m => m.GameNumber).DefaultIfEmpty(0).Max() + 1;
        var label = (request.Label ?? string.Empty).Trim();
        if (label.Length == 0) label = $"Manual Match {nextNumber}";
        if (label.Length > 120) label = label[..120].Trim();
        var now = DateTime.UtcNow.ToString("O");
        var id = "man-" + Guid.NewGuid().ToString("N")[..12];
        var map = (request.Map ?? string.Empty).Trim();
        var agent = (request.Agent ?? string.Empty).Trim();

        var match = new MatchRecord
        {
            Id = id,
            SessionId = session.Id,
            GameNumber = nextNumber,
            Label = label,
            OriginalFileName = string.Empty,
            OriginalFilePath = string.Empty,
            ArchivedFilePath = string.Empty,
            FileHash = "manual-" + id,
            FileSizeBytes = 0,
            RecordedAtUtc = now,
            DurationSeconds = durationSeconds,
            IsEncrypted = false,
            Mode = agent.Length > 0 ? agent : "Manual",
            Placement = placement,
            Eliminations = eliminations,
            Deaths = deaths,
            Assists = assists,
            DamageDealt = damageDealt,
            DamageTaken = null,
            DropSpot = map,
            Tags = NormalizeTags(request.Tags),
            Notes = (request.Notes ?? string.Empty).Trim(),
            CreatedAtUtc = now
        };
        _db.InsertMatch(match);

        return new ManualMatchResult
        {
            Ok = true,
            SessionId = session.Id,
            Session = _db.GetSessionById(session.Id),
            Match = _db.GetMatchById(id)
        };
    }

    private static int? NonNegative(int? value, string label)
    {
        if (value.HasValue && value.Value < 0)
            throw new InvalidOperationException($"{label} cannot be negative.");
        return value;
    }

    private static string NormalizeTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var tags = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        return string.Join(", ", tags);
    }
}
