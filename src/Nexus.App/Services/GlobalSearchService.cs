using System.Globalization;
using System.IO;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class SearchRequest
{
    public string Query { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string FromUtc { get; set; } = string.Empty;
    public string ToUtc { get; set; } = string.Empty;
    // Empty = any, win = wins only, loss = losses only
    public string Result { get; set; } = string.Empty;
    public bool Favorite { get; set; }
    public string Tag { get; set; } = string.Empty;
    public int Limit { get; set; } = 25;
}

public sealed class SearchResultItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string SessionName { get; set; } = string.Empty;
    public string DateUtc { get; set; } = string.Empty;
    public bool Favorite { get; set; }
    public string Tags { get; set; } = string.Empty;
    public string Snippet { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string MatchId { get; set; } = string.Empty;
    public string MatchLabel { get; set; } = string.Empty;
}

public sealed class SearchCounts
{
    public int Sessions { get; set; }
    public int Matches { get; set; }
    public int Tracked { get; set; }
    public int Clips { get; set; }
    public int Tournaments { get; set; }
    public int Notes { get; set; }
    public int Total { get; set; }
}

public sealed class SearchResults
{
    public string Query { get; set; } = string.Empty;
    public SearchRequest Filters { get; set; } = new();
    public SearchCounts Counts { get; set; } = new();
    public List<SearchResultItem> Sessions { get; set; } = new();
    public List<SearchResultItem> Matches { get; set; } = new();
    public List<SearchResultItem> Tracked { get; set; } = new();
    public List<SearchResultItem> Clips { get; set; } = new();
    public List<SearchResultItem> Tournaments { get; set; } = new();
    public List<SearchResultItem> Notes { get; set; } = new();
}

/// <summary>Read-only unified search across every NEXUS library, plus saved views.</summary>
public sealed class GlobalSearchService
{
    private readonly DatabaseService _db;

    public GlobalSearchService(DatabaseService db)
    {
        _db = db;
    }

    public List<SavedViewRecord> ListSavedViews() => _db.ListSavedViews();
    public SavedViewRecord SaveView(string name, string queryJson) => _db.SaveSavedView(name, queryJson);
    public bool DeleteView(string id) => _db.DeleteSavedView(id);

    public SearchResults Query(SearchRequest request)
    {
        var q = (request.Query ?? string.Empty).Trim();
        var needle = q.ToLowerInvariant();
        var game = (request.Game ?? string.Empty).Trim().ToLowerInvariant();
        var tag = (request.Tag ?? string.Empty).Trim().ToLowerInvariant();
        var resultFilter = (request.Result ?? string.Empty).Trim().ToLowerInvariant();
        if (resultFilter != "win" && resultFilter != "loss") resultFilter = string.Empty;
        DateTime? fromUtc = TryParseUtc(request.FromUtc, out var parsedFrom) ? parsedFrom : null;
        DateTime? toUtc = TryParseUtc(request.ToUtc, out var parsedTo) ? parsedTo : null;
        var hasDateFilter = fromUtc.HasValue || toUtc.HasValue;
        var limit = Math.Clamp(request.Limit <= 0 ? 25 : request.Limit, 1, 200);
        var nonMatchScopeOnly = !string.IsNullOrEmpty(resultFilter) || request.Favorite || !string.IsNullOrEmpty(tag);

        var sessions = _db.GetSessions();
        var matches = _db.GetMatches();
        var clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips());
        var tournaments = _db.GetTournaments();
        var tracked = _db.SearchTrackedRows();
        var notes = _db.SearchSessionNotes();

        var sessionById = sessions
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var matchById = matches
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var trackedById = tracked
            .Where(t => !string.IsNullOrWhiteSpace(t.Id))
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string ClipGame(ClipRecord c)
        {
            if (!string.IsNullOrWhiteSpace(c.MatchId) && matchById.TryGetValue(c.MatchId, out var lm)
                && lm.SessionId != null && sessionById.TryGetValue(lm.SessionId, out var ls)) return ls.Game;
            if (!string.IsNullOrWhiteSpace(c.SessionId) && sessionById.TryGetValue(c.SessionId, out var cs)) return cs.Game;
            if (!string.IsNullOrWhiteSpace(c.TrackedMatchId) && trackedById.TryGetValue(c.TrackedMatchId, out var tm)) return tm.Game;
            return string.Empty;
        }
        var gamesByTournament = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        void AddTournamentGame(string? tid, string? g)
        {
            if (string.IsNullOrWhiteSpace(tid) || string.IsNullOrWhiteSpace(g)) return;
            if (!gamesByTournament.TryGetValue(tid, out var set)) gamesByTournament[tid] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(g);
        }
        foreach (var s in sessions) AddTournamentGame(s.TournamentId, s.Game);
        foreach (var m in matches) AddTournamentGame(m.TournamentId, sessionById.TryGetValue(m.SessionId ?? string.Empty, out var ms) ? ms.Game : null);

        bool InDateRange(string? iso)
        {
            if (!hasDateFilter) return true;
            if (!TryParseUtc(iso, out var dt)) return false;
            if (fromUtc.HasValue && dt < fromUtc.Value) return false;
            if (toUtc.HasValue && dt > toUtc.Value) return false;
            return true;
        }
        bool MatchesText(params string?[] fields)
        {
            if (needle.Length == 0) return true;
            foreach (var f in fields)
                if (!string.IsNullOrEmpty(f) && f.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
        bool MatchesTag(string? tags)
        {
            if (tag.Length == 0) return true;
            return !string.IsNullOrEmpty(tags) && tags.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        bool MatchesGame(string? g)
        {
            if (game.Length == 0) return true;
            return string.Equals(g ?? string.Empty, game, StringComparison.OrdinalIgnoreCase);
        }

        var results = new SearchResults
        {
            Query = q,
            Filters = new SearchRequest
            {
                Query = q,
                Game = game,
                FromUtc = request.FromUtc ?? string.Empty,
                ToUtc = request.ToUtc ?? string.Empty,
                Result = resultFilter,
                Favorite = request.Favorite,
                Tag = tag,
                Limit = limit
            }
        };

        // Sessions
        if (!nonMatchScopeOnly)
        {
            var found = sessions
                .Where(s => MatchesGame(s.Game) && InDateRange(s.StartedAtUtc)
                    && MatchesText(s.Name, s.Mode, s.Game, s.Notes, s.Source, s.TournamentName))
                .OrderByDescending(s => ParseSort(s.StartedAtUtc))
                .Select(s => new SearchResultItem
                {
                    Id = s.Id,
                    Title = s.Name,
                    Subtitle = JoinNonEmpty(" · ", GameName(s.Game), s.Mode, s.Status == "active" ? "Active" : "Completed"),
                    Game = s.Game,
                    SessionId = s.Id,
                    SessionName = s.Name,
                    DateUtc = s.StartedAtUtc,
                    Snippet = Shorten(s.Notes),
                    Status = s.Status,
                    Tags = s.TournamentName ?? string.Empty
                })
                .ToList();
            results.Counts.Sessions = found.Count;
            results.Sessions = found.Take(limit).ToList();
        }

        // Archived matches
        {
            var found = matches
                .Where(m =>
                {
                    var sess = m.SessionId != null && sessionById.TryGetValue(m.SessionId, out var s) ? s : null;
                    var mGame = sess?.Game ?? string.Empty;
                    if (!MatchesGame(mGame)) return false;
                    if (!InDateRange(m.RecordedAtUtc)) return false;
                    if (!MatchesTag(m.Tags)) return false;
                    if (!string.IsNullOrEmpty(resultFilter))
                    {
                        bool? win = m.Placement.HasValue ? m.Placement.Value == 1 : null;
                        if (resultFilter == "win" && win != true) return false;
                        if (resultFilter == "loss" && (win == null || win == true)) return false;
                    }
                    if (request.Favorite) return false;
                    return MatchesText(m.Label, m.OriginalFileName, m.DropSpot, m.Tags, m.Notes, m.SessionName, m.Mode);
                })
                .OrderByDescending(m => ParseSort(m.RecordedAtUtc))
                .Select(m =>
                {
                    var win = m.Placement.HasValue ? (m.Placement.Value == 1 ? "Win" : "Loss") : string.Empty;
                    return new SearchResultItem
                    {
                        Id = m.Id,
                        Title = (m.Label + (string.IsNullOrWhiteSpace(m.SessionName) ? string.Empty : " · " + m.SessionName)).Trim(),
                        Subtitle = JoinNonEmpty(" · ", win, m.DropSpot, m.Mode, m.Placement.HasValue ? "#" + m.Placement.Value + " placement" : string.Empty),
                        Game = m.SessionId != null && sessionById.TryGetValue(m.SessionId, out var ms) ? ms.Game : string.Empty,
                        SessionId = m.SessionId,
                        SessionName = m.SessionName ?? string.Empty,
                        DateUtc = m.RecordedAtUtc,
                        Tags = m.Tags,
                        Snippet = Shorten(m.Notes),
                        Result = win,
                        FileName = string.IsNullOrWhiteSpace(m.ArchivedFilePath) ? m.OriginalFileName : Path.GetFileName(m.ArchivedFilePath),
                        FilePath = m.ArchivedFilePath
                    };
                })
                .ToList();
            results.Counts.Matches = found.Count;
            results.Matches = found.Take(limit).ToList();
        }

        // Tracked matches
        {
            var found = tracked
                .Where(t =>
                {
                    if (!MatchesGame(t.Game)) return false;
                    if (!InDateRange(t.StartedAtUtc)) return false;
                    if (tag.Length > 0) return false;
                    if (request.Favorite && !t.IsFavorite) return false;
                    if (!string.IsNullOrEmpty(resultFilter))
                    {
                        bool? win = t.Win ?? (t.Placement.HasValue ? t.Placement.Value == 1 : null);
                        if (resultFilter == "win" && win != true) return false;
                        if (resultFilter == "loss" && (win == null || win == true)) return false;
                    }
                    return MatchesText(t.Label, t.Map, t.Agent, t.Mode, t.Notes, t.Game, t.SessionName, t.Source, t.ExternalId);
                })
                .OrderByDescending(t => ParseSort(t.StartedAtUtc))
                .Select(t =>
                {
                    bool? win = t.Win ?? (t.Placement.HasValue ? t.Placement.Value == 1 : null);
                    var result = win == true ? "Win" : win == false ? "Loss" : string.Empty;
                    return new SearchResultItem
                    {
                        Id = t.Id,
                        Title = JoinNonEmpty(" · ", string.IsNullOrWhiteSpace(t.Label) ? GameName(t.Game) : t.Label, t.Map, t.Agent),
                        Subtitle = JoinNonEmpty(" · ", GameName(t.Game), t.Mode, t.Kills.HasValue ? t.Kills + " K" : string.Empty, result),
                        Game = t.Game,
                        SessionId = t.SessionId,
                        SessionName = t.SessionName,
                        DateUtc = t.StartedAtUtc,
                        Favorite = t.IsFavorite,
                        Snippet = Shorten(t.Notes),
                        Result = result
                    };
                })
                .ToList();
            results.Counts.Tracked = found.Count;
            results.Tracked = found.Take(limit).ToList();
        }

        // Clips
        {
            var found = clips
                .Where(c =>
                {
                    var linked = !string.IsNullOrWhiteSpace(c.MatchId) && matchById.TryGetValue(c.MatchId, out var lm) ? lm : null;
                    var linkedTracked = !string.IsNullOrWhiteSpace(c.TrackedMatchId) && trackedById.TryGetValue(c.TrackedMatchId, out var tm) ? tm : null;
                    if (!MatchesGame(ClipGame(c))) return false;
                    if (!InDateRange(c.CreatedAtUtc) && !InDateRange(c.ModifiedAtUtc)) return false;
                    if (!MatchesTag(c.Tags)) return false;
                    if (request.Favorite && !c.IsFavorite) return false;
                    if (!string.IsNullOrEmpty(resultFilter))
                    {
                        if (linked == null && linkedTracked == null) return false;
                        bool? win = linked != null
                            ? (linked.Placement.HasValue ? linked.Placement.Value == 1 : null)
                            : (linkedTracked!.Win ?? (linkedTracked.Placement.HasValue ? linkedTracked.Placement.Value == 1 : null));
                        if (resultFilter == "win" && win != true) return false;
                        if (resultFilter == "loss" && (win == null || win == true)) return false;
                    }
                    return MatchesText(c.FileName, c.FolderGroup, c.Tags, c.Notes, c.MatchLabel, c.TrackedMatchLabel, c.SessionName, c.MatchId);
                })
                .OrderByDescending(c => ParseSort(string.IsNullOrWhiteSpace(c.CreatedAtUtc) ? c.ModifiedAtUtc : c.CreatedAtUtc))
                .Select(c => new SearchResultItem
                {
                    Id = c.Id,
                    Title = c.FileName,
                    Subtitle = JoinNonEmpty(" · ", c.FolderGroup,
                        !string.IsNullOrWhiteSpace(c.MatchLabel) ? c.MatchLabel
                            : !string.IsNullOrWhiteSpace(c.TrackedMatchLabel) ? c.TrackedMatchLabel : c.SessionName,
                        c.IsFavorite ? "Favorite" : string.Empty),
                    Game = ClipGame(c),
                    DateUtc = string.IsNullOrWhiteSpace(c.CreatedAtUtc) ? c.ModifiedAtUtc : c.CreatedAtUtc,
                    Favorite = c.IsFavorite,
                    Tags = c.Tags,
                    Snippet = Shorten(c.Notes),
                    FileName = c.FileName,
                    FilePath = c.FilePath,
                    MatchId = c.MatchId ?? c.TrackedMatchId ?? string.Empty,
                    MatchLabel = !string.IsNullOrWhiteSpace(c.MatchLabel) ? c.MatchLabel : c.TrackedMatchLabel ?? c.SessionName ?? string.Empty
                })
                .ToList();
            results.Counts.Clips = found.Count;
            results.Clips = found.Take(limit).ToList();
        }

        // Tournaments
        if (!nonMatchScopeOnly)
        {
            var found = tournaments
                .Where(t =>
                {
                    if (game.Length > 0 && !(gamesByTournament.TryGetValue(t.Id, out var gs) && gs.Contains(game))) return false;
                    if (!InDateRange(t.EventDate)) return false;
                    return MatchesText(t.Name, t.Format, t.Region, t.Status, t.Notes);
                })
                .OrderByDescending(t => ParseSort(t.EventDate))
                .Select(t => new SearchResultItem
                {
                    Id = t.Id,
                    Title = t.Name,
                    Subtitle = JoinNonEmpty(" · ", t.Format, t.Region, t.EventDate, t.Status),
                    DateUtc = t.EventDate,
                    Snippet = Shorten(t.Notes)
                })
                .ToList();
            results.Counts.Tournaments = found.Count;
            results.Tournaments = found.Take(limit).ToList();
        }

        // Session notes
        if (!nonMatchScopeOnly)
        {
            var found = notes
                .Where(n =>
                {
                    var sess = !string.IsNullOrWhiteSpace(n.SessionId) && sessionById.TryGetValue(n.SessionId, out var s) ? s : null;
                    if (!MatchesGame(sess?.Game)) return false;
                    if (!InDateRange(n.CreatedAtUtc)) return false;
                    return MatchesText(n.Text, n.SessionName);
                })
                .OrderByDescending(n => ParseSort(n.CreatedAtUtc))
                .Select(n => new SearchResultItem
                {
                    Id = n.Id,
                    Title = Shorten(n.Text, 90),
                    Subtitle = JoinNonEmpty(" · ", n.SessionName, "Session note"),
                    Game = !string.IsNullOrWhiteSpace(n.SessionId) && sessionById.TryGetValue(n.SessionId, out var s) ? s.Game : string.Empty,
                    SessionId = n.SessionId,
                    SessionName = n.SessionName,
                    DateUtc = n.CreatedAtUtc,
                    Snippet = Shorten(n.Text)
                })
                .ToList();
            results.Counts.Notes = found.Count;
            results.Notes = found.Take(limit).ToList();
        }

        results.Counts.Total = results.Counts.Sessions + results.Counts.Matches + results.Counts.Tracked
            + results.Counts.Clips + results.Counts.Tournaments + results.Counts.Notes;
        return results;
    }

    private static string GameName(string? id) => string.IsNullOrWhiteSpace(id) ? string.Empty : char.ToUpperInvariant(id[0]) + id[1..];

    private static string JoinNonEmpty(string sep, params string?[] parts) =>
        string.Join(sep, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    private static string Shorten(string? text, int max = 140)
    {
        var clean = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
    }

    private static DateTime ParseSort(string? iso) => TryParseUtc(iso, out var dt) ? dt : DateTime.MinValue;

    private static bool TryParseUtc(string? value, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return false;
        utc = dt;
        return true;
    }
}

