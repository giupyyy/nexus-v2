using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class TopPlayScope
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public int ClipCount { get; set; }
}

public sealed class TopPlaysScopes
{
    public List<TopPlayScope> Sessions { get; set; } = new();
    public List<TopPlayScope> Tournaments { get; set; } = new();
}

public sealed class TopPlayItem
{
    public string ClipId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FolderGroup { get; set; } = string.Empty;
    public string MediaUrl { get; set; } = string.Empty;
    public string ModifiedAtUtc { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public bool IsFavorite { get; set; }
    public string Tags { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string? MatchId { get; set; }
    public string MatchLabel { get; set; } = string.Empty;
    public int? Placement { get; set; }
    public int? Eliminations { get; set; }
    public int Score { get; set; }
    public List<string> Reasons { get; set; } = new();
}

public sealed class TopPlaysResult
{
    public string Scope { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<TopPlayItem> Plays { get; set; } = new();
    public int TotalLinked { get; set; }
}

/// <summary>Ranks clips that are linked to matches of one session or tournament into a Top Plays list.</summary>
public sealed class TopPlaysService
{
    public const int DefaultLimit = 10;
    private readonly DatabaseService _db;

    public TopPlaysService(DatabaseService db)
    {
        _db = db;
    }

    public TopPlaysScopes GetScopes()
    {
        var sessions = _db.GetSessions();
        var tournaments = _db.GetTournaments();
        var matches = _db.GetMatches();
        var matchById = matches.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips());

        var sessionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sessionsByTournament = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.TournamentId))
            .GroupBy(s => s.TournamentId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

        foreach (var clip in clips)
        {
            string? sid = clip.SessionId;
            if (string.IsNullOrWhiteSpace(sid) && !string.IsNullOrWhiteSpace(clip.MatchId) && matchById.TryGetValue(clip.MatchId, out var match))
                sid = match.SessionId;
            if (!string.IsNullOrWhiteSpace(sid))
                sessionCounts[sid] = sessionCounts.TryGetValue(sid, out var sc) ? sc + 1 : 1;
        }

        var tournamentCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tournaments)
        {
            var sessionIds = sessionsByTournament.TryGetValue(t.Id, out var sids) ? sids : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matchIds = matches
                .Where(m => string.Equals(m.TournamentId, t.Id, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(m.SessionId) && sessionIds.Contains(m.SessionId!)))
                .Select(m => m.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            tournamentCounts[t.Id] = clips.Count(c =>
                (!string.IsNullOrWhiteSpace(c.MatchId) && matchIds.Contains(c.MatchId!))
                || (!string.IsNullOrWhiteSpace(c.SessionId) && sessionIds.Contains(c.SessionId!)));
        }

        return new TopPlaysScopes
        {
            Sessions = sessions
                .OrderByDescending(s => s.StartedAtUtc, StringComparer.Ordinal)
                .Select(s => new TopPlayScope
                {
                    Id = s.Id,
                    Name = s.Name,
                    Game = s.Game,
                    ClipCount = sessionCounts.TryGetValue(s.Id, out var c) ? c : 0
                }).ToList(),
            Tournaments = tournaments
                .OrderByDescending(t => t.EventDate, StringComparer.Ordinal)
                .Select(t => new TopPlayScope
                {
                    Id = t.Id,
                    Name = t.Name,
                    Game = string.Empty,
                    ClipCount = tournamentCounts.TryGetValue(t.Id, out var c) ? c : 0
                }).ToList()
        };
    }

    public TopPlaysResult Build(string scope, string id, int limit = DefaultLimit)
    {
        var kind = string.Equals(scope, "tournament", StringComparison.OrdinalIgnoreCase) ? "tournament" : "session";
        var result = new TopPlaysResult { Scope = kind, Id = id ?? string.Empty };
        if (string.IsNullOrWhiteSpace(id)) return result;

        var sessions = _db.GetSessions();
        var matches = new List<MatchRecord>();
        HashSet<string> targetSessionIds;
        if (kind == "session")
        {
            var session = sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (session == null) throw new InvalidOperationException("Session was not found.");
            result.Title = session.Name;
            matches = _db.GetMatches(session.Id, null);
            targetSessionIds = new HashSet<string>(new[] { session.Id }, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            var tournament = _db.GetTournaments().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (tournament == null) throw new InvalidOperationException("Tournament was not found.");
            result.Title = tournament.Name;
            targetSessionIds = sessions
                .Where(s => string.Equals(s.TournamentId, id, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var match in _db.GetMatches())
            {
                if (!string.Equals(match.TournamentId, id, StringComparison.OrdinalIgnoreCase)
                    && !(match.SessionId != null && targetSessionIds.Contains(match.SessionId)))
                    continue;
                if (seen.Add(match.Id)) matches.Add(match);
            }
        }

        var matchById = matches.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // Include clips linked by archived match, tracked match or session time.
        var clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips())
            .Where(c => (!string.IsNullOrWhiteSpace(c.MatchId) && matchById.ContainsKey(c.MatchId!))
                || (!string.IsNullOrWhiteSpace(c.SessionId) && targetSessionIds.Contains(c.SessionId!)))
            .ToList();
        result.TotalLinked = clips.Count;

        var plays = new List<TopPlayItem>();
        foreach (var clip in clips)
        {
            MatchRecord? match = !string.IsNullOrWhiteSpace(clip.MatchId) && matchById.TryGetValue(clip.MatchId!, out var foundMatch) ? foundMatch : null;
            var item = new TopPlayItem
            {
                ClipId = clip.Id,
                FileName = clip.FileName,
                FilePath = clip.FilePath,
                FolderGroup = clip.FolderGroup,
                MediaUrl = string.IsNullOrWhiteSpace(clip.MediaUrl) ? $"https://nexus-media.local/clip?id={Uri.EscapeDataString(clip.Id)}" : clip.MediaUrl,
                ModifiedAtUtc = clip.ModifiedAtUtc,
                FileSizeBytes = clip.FileSizeBytes,
                IsFavorite = clip.IsFavorite,
                Tags = clip.Tags,
                Notes = clip.Notes,
                MatchId = match?.Id ?? clip.MatchId,
                MatchLabel = !string.IsNullOrWhiteSpace(match?.Label)
                    ? match!.Label
                    : !string.IsNullOrWhiteSpace(clip.TrackedMatchLabel)
                        ? clip.TrackedMatchLabel!
                        : !string.IsNullOrWhiteSpace(clip.SessionName) ? clip.SessionName! : clip.FileName,
                Placement = match?.Placement,
                Eliminations = match?.Eliminations
            };
            if (clip.IsFavorite)
            {
                item.Score += 50;
                item.Reasons.Add("Favorite clip");
            }
            if (match?.Placement == 1)
            {
                item.Score += 30;
                item.Reasons.Add("Won match");
            }
            if (match?.Eliminations.HasValue == true)
            {
                if (match.Eliminations.Value >= 10)
                {
                    item.Score += 15;
                    item.Reasons.Add("10+ eliminations");
                }
                else if (match.Eliminations.Value >= 5)
                {
                    item.Score += 8;
                    item.Reasons.Add("5+ eliminations");
                }
            }
            if (!string.IsNullOrWhiteSpace(clip.Tags))
            {
                item.Score += 5;
                item.Reasons.Add("Tagged");
            }
            if (!string.IsNullOrWhiteSpace(clip.Notes)) item.Score += 2;
            if (item.Reasons.Count == 0) item.Reasons.Add("Linked clip");
            plays.Add(item);
        }

        result.Plays = plays
            .OrderByDescending(p => p.Score)
            .ThenByDescending(p => p.ModifiedAtUtc, StringComparer.Ordinal)
            .ThenBy(p => p.FileName, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();
        return result;
    }
}
