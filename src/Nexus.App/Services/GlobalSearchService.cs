using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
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
    // True when the query asks for sessions/matches that have at least one linked clip ("with clips").
    public bool HasClips { get; set; }
    // True when the query is only about clips (for example "Fortnite clips").
    public bool ClipsOnly { get; set; }
    // True when clips must have a match or session link ("linked clips").
    public bool LinkedOnly { get; set; }
    public string Tag { get; set; } = string.Empty;
    public int Limit { get; set; } = 25;
    // Opt-in local search inside clip transcripts and text sidecars.
    public bool SearchClipText { get; set; }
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
    public int ClipText { get; set; }
    public int Total { get; set; }
}

public sealed class NaturalSearchParse
{
    public SearchRequest Filters { get; set; } = new();
    public List<string> Interpreted { get; set; } = new();
}

public sealed class SearchResults
{
    public string Query { get; set; } = string.Empty;
    public SearchRequest Filters { get; set; } = new();
    // Short labels for the natural-language parts NEXUS understood, for example "Fortnite" or "This week".
    public List<string> Interpreted { get; set; } = new();
    public SearchCounts Counts { get; set; } = new();
    public List<SearchResultItem> Sessions { get; set; } = new();
    public List<SearchResultItem> Matches { get; set; } = new();
    public List<SearchResultItem> Tracked { get; set; } = new();
    public List<SearchResultItem> Clips { get; set; } = new();
    public List<SearchResultItem> Tournaments { get; set; } = new();
    public List<SearchResultItem> Notes { get; set; } = new();
    public List<ClipTextMatch> ClipTextMatches { get; set; } = new();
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

    public SearchResults Query(SearchRequest request) => Query(request, null);

    public SearchResults Query(SearchRequest request, DateTime? nowUtc)
    {
        var parsed = ParseNaturalQuery(request, nowUtc);
        var effective = parsed.Filters;
        var q = (request.Query ?? string.Empty).Trim();
        var needle = (effective.Query ?? string.Empty).Trim().ToLowerInvariant();
        var game = (effective.Game ?? string.Empty).Trim().ToLowerInvariant();
        var tag = (effective.Tag ?? string.Empty).Trim().ToLowerInvariant();
        var resultFilter = (effective.Result ?? string.Empty).Trim().ToLowerInvariant();
        if (resultFilter != "win" && resultFilter != "loss") resultFilter = string.Empty;
        DateTime? fromUtc = TryParseUtc(effective.FromUtc, out var parsedFrom) ? parsedFrom : null;
        DateTime? toUtc = TryParseUtc(effective.ToUtc, out var parsedTo) ? parsedTo : null;
        var hasDateFilter = fromUtc.HasValue || toUtc.HasValue;
        var limit = Math.Clamp(effective.Limit <= 0 ? 25 : effective.Limit, 1, 200);
        var favoriteOnly = effective.Favorite;
        var hasClips = effective.HasClips;
        var clipsOnly = effective.ClipsOnly;
        var linkedOnly = effective.LinkedOnly;
        var nonMatchScopeOnly = !string.IsNullOrEmpty(resultFilter) || favoriteOnly || !string.IsNullOrEmpty(tag) || clipsOnly;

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

        // Which sessions, archived matches and tracked matches have at least one clip?
        var clipSessionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clipMatchIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clipTrackedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in clips)
        {
            if (!string.IsNullOrWhiteSpace(c.SessionId)) clipSessionIds.Add(c.SessionId!);
            if (!string.IsNullOrWhiteSpace(c.MatchId))
            {
                clipMatchIds.Add(c.MatchId!);
                if (matchById.TryGetValue(c.MatchId!, out var linkedMatch) && !string.IsNullOrWhiteSpace(linkedMatch.SessionId))
                    clipSessionIds.Add(linkedMatch.SessionId!);
            }
            if (!string.IsNullOrWhiteSpace(c.TrackedMatchId))
            {
                clipTrackedIds.Add(c.TrackedMatchId!);
                if (trackedById.TryGetValue(c.TrackedMatchId!, out var linkedTracked) && !string.IsNullOrWhiteSpace(linkedTracked.SessionId))
                    clipSessionIds.Add(linkedTracked.SessionId!);
            }
        }
        bool SessionHasClip(SessionRecord s) => clipSessionIds.Contains(s.Id);
        // A match has a clip when a clip links to that match directly. Sessions count any clip linked to a match in that session.
        bool MatchHasClip(MatchRecord m) => clipMatchIds.Contains(m.Id);
        bool TrackedHasClip(TrackedSearchRow t) => clipTrackedIds.Contains(t.Id);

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
                Query = effective.Query ?? string.Empty,
                Game = game,
                FromUtc = effective.FromUtc ?? string.Empty,
                ToUtc = effective.ToUtc ?? string.Empty,
                Result = resultFilter,
                Favorite = favoriteOnly,
                HasClips = hasClips,
                ClipsOnly = clipsOnly,
                LinkedOnly = linkedOnly,
                Tag = tag,
                Limit = limit,
                SearchClipText = effective.SearchClipText
            },
            Interpreted = parsed.Interpreted
        };

        // Sessions
        if (!nonMatchScopeOnly)
        {
            var found = sessions
                .Where(s => MatchesGame(s.Game) && InDateRange(s.StartedAtUtc)
                    && (!hasClips || SessionHasClip(s))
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

        // Archived matches (clip-only searches return only clips)
        if (!clipsOnly)
        {
            var found = matches
                .Where(m =>
                {
                    var sess = m.SessionId != null && sessionById.TryGetValue(m.SessionId, out var s) ? s : null;
                    var mGame = sess?.Game ?? string.Empty;
                    if (!MatchesGame(mGame)) return false;
                    if (!InDateRange(m.RecordedAtUtc)) return false;
                    if (!MatchesTag(m.Tags)) return false;
                    if (hasClips && !MatchHasClip(m)) return false;
                    if (!string.IsNullOrEmpty(resultFilter))
                    {
                        bool? win = m.Placement.HasValue ? m.Placement.Value == 1 : null;
                        if (resultFilter == "win" && win != true) return false;
                        if (resultFilter == "loss" && (win == null || win == true)) return false;
                    }
                    if (favoriteOnly) return false;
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
        if (!clipsOnly)
        {
            var found = tracked
                .Where(t =>
                {
                    if (!MatchesGame(t.Game)) return false;
                    if (!InDateRange(t.StartedAtUtc)) return false;
                    if (tag.Length > 0) return false;
                    if (hasClips && !TrackedHasClip(t)) return false;
                    if (favoriteOnly && !t.IsFavorite) return false;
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
                    if (linkedOnly && string.IsNullOrWhiteSpace(c.MatchId) && string.IsNullOrWhiteSpace(c.TrackedMatchId) && string.IsNullOrWhiteSpace(c.SessionId)) return false;
                    if (favoriteOnly && !c.IsFavorite) return false;
                    if (!string.IsNullOrEmpty(resultFilter))
                    {
                        if (linked == null && linkedTracked == null) return false;
                        bool? win = linked != null
                            ? (linked.Placement.HasValue ? linked.Placement.Value == 1 : null)
                            : (linkedTracked!.Win ?? (linkedTracked.Placement.HasValue ? linkedTracked.Placement.Value == 1 : null));
                        if (resultFilter == "win" && win != true) return false;
                        if (resultFilter == "loss" && (win == null || win == true)) return false;
                    }
                    return MatchesText(c.FileName, c.Title, c.FolderGroup, c.Tags, c.Notes, c.MatchLabel, c.TrackedMatchLabel, c.SessionName, c.MatchId);
                })
                .OrderByDescending(c => ParseSort(string.IsNullOrWhiteSpace(c.CreatedAtUtc) ? c.ModifiedAtUtc : c.CreatedAtUtc))
                .Select(c => new SearchResultItem
                {
                    Id = c.Id,
                    Title = string.IsNullOrWhiteSpace(c.Title) ? c.FileName : c.Title,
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
        if (!nonMatchScopeOnly && !hasClips && !linkedOnly)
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
        if (!nonMatchScopeOnly && !hasClips && !linkedOnly)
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

        // Optional opt-in text search inside clips (local transcripts/sidecars only).
        if (effective.SearchClipText)
        {
            var transcriptQuery = (effective.Query ?? string.Empty).Trim();
            if (transcriptQuery.Length > 0)
            {
                var clipById = clips
                    .Where(c => !string.IsNullOrWhiteSpace(c.Id))
                    .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var textMatches = ClipTextIndexService.SearchText(_db, transcriptQuery, Math.Max(limit, 20))
                    .Where(m => clipById.TryGetValue(m.ClipId, out var clip)
                        && MatchesGame(ClipGame(clip))
                        && InDateRange(string.IsNullOrWhiteSpace(clip.CreatedAtUtc) ? clip.ModifiedAtUtc : clip.CreatedAtUtc)
                        && MatchesTag(clip.Tags)
                        && (!favoriteOnly || clip.IsFavorite))
                    .ToList();
                results.Counts.ClipText = textMatches.Count;
                results.ClipTextMatches = textMatches.Take(limit).ToList();
            }
        }

        results.Counts.Total = results.Counts.Sessions + results.Counts.Matches + results.Counts.Tracked
            + results.Counts.Clips + results.Counts.Tournaments + results.Counts.Notes + results.Counts.ClipText;
        return results;
    }

    private sealed class QueryToken
    {
        public string Text { get; set; } = string.Empty;
        public bool Used { get; set; }
    }

    private static bool TryPhrase(List<QueryToken> tokens, ref int index, params string[] words)
    {
        if (index + words.Length > tokens.Count) return false;
        for (var j = 0; j < words.Length; j++)
            if (tokens[index + j].Used || !string.Equals(tokens[index + j].Text, words[j], StringComparison.Ordinal)) return false;
        for (var j = 0; j < words.Length; j++) tokens[index + j].Used = true;
        index += words.Length;
        return true;
    }

    private static string NaturalGameLabel(string id) => id switch
    {
        "fortnite" => "Fortnite",
        "valorant" => "Valorant",
        "cs2" => "Counter-Strike 2",
        "lol" => "League of Legends",
        "dota2" => "Dota 2",
        "pubg" => "PUBG: Battlegrounds",
        "rocketleague" => "Rocket League",
        _ => GameName(id)
    };

    /// <summary>
    /// Turns a plain-language search into search filters. Explicit filters from the UI
    /// (game, result, tag, favorite, from/to) override anything parsed from the text.
    /// Time windows are rolling UTC windows from now: this week = last 7 days,
    /// last week = 7 days before that, this month = last 30 days, last month = 30 days before that;
    /// today/yesterday are UTC calendar days. Words that describe intent are removed
    /// from the literal keyword so words such as "with" and "this week" do not need to match records.
    /// </summary>
    public static NaturalSearchParse ParseNaturalQuery(SearchRequest request, DateTime? nowUtc = null)
    {
        request ??= new SearchRequest();
        var raw = (request.Query ?? string.Empty).Trim();
        var tokens = Regex.Matches(raw, "[A-Za-z0-9]+")
            .Select(m => new QueryToken { Text = m.Value.ToLowerInvariant() })
            .ToList();

        string? parsedGame = null;
        var parsedResult = string.Empty;
        var parsedDate = string.Empty;
        var parsedClipIntent = false;
        var parsedClipEntity = false; // "with clips"/"has clips": keep sessions/matches that contain clips
        var parsedExplicitClipsOnly = false;
        var parsedLinked = false;
        var parsedFavorite = false;
        var anyNatural = false;

        void SetGame(string id) { parsedGame ??= id; anyNatural = true; }
        void SetResult(string value) { if (parsedResult.Length == 0) parsedResult = value; anyNatural = true; }
        void SetDate(string value) { if (parsedDate.Length == 0) parsedDate = value; anyNatural = true; }
        void SetClip(bool entity = false, bool only = false)
        {
            parsedClipIntent = true;
            if (entity) parsedClipEntity = true;
            if (only) parsedExplicitClipsOnly = true;
            anyNatural = true;
        }

        var i = 0;
        while (i < tokens.Count)
        {
            if (tokens[i].Used) { i++; continue; }
            if (TryPhrase(tokens, ref i, "league", "of", "legends")) { SetGame("lol"); continue; }
            if (TryPhrase(tokens, ref i, "counter", "strike", "2")) { SetGame("cs2"); continue; }
            if (TryPhrase(tokens, ref i, "counter", "strike")) { SetGame("cs2"); continue; }
            if (TryPhrase(tokens, ref i, "rocket", "league")) { SetGame("rocketleague"); continue; }
            if (TryPhrase(tokens, ref i, "dota", "2")) { SetGame("dota2"); continue; }
            if (TryPhrase(tokens, ref i, "cs", "2")) { SetGame("cs2"); continue; }
            if (TryPhrase(tokens, ref i, "with", "clips")) { SetClip(entity: true); continue; }
            if (TryPhrase(tokens, ref i, "has", "clips")) { SetClip(entity: true); continue; }
            if (TryPhrase(tokens, ref i, "clips", "only")) { SetClip(only: true); continue; }
            if (TryPhrase(tokens, ref i, "only", "clips")) { SetClip(only: true); continue; }
            if (TryPhrase(tokens, ref i, "this", "week")) { SetDate("thisweek"); continue; }
            if (TryPhrase(tokens, ref i, "last", "week")) { SetDate("lastweek"); continue; }
            if (TryPhrase(tokens, ref i, "this", "month")) { SetDate("thismonth"); continue; }
            if (TryPhrase(tokens, ref i, "last", "month")) { SetDate("lastmonth"); continue; }

            var word = tokens[i].Text;
            var matched = true;
            switch (word)
            {
                case "fortnite":
                case "valorant":
                case "valo":
                case "lol":
                case "dota2":
                case "dota":
                case "pubg":
                case "battlegrounds":
                case "rocketleague":
                case "cs2":
                case "counterstrike":
                    SetGame(word switch
                    {
                        "fortnite" => "fortnite",
                        "valorant" or "valo" => "valorant",
                        "lol" => "lol",
                        "dota2" or "dota" => "dota2",
                        "pubg" or "battlegrounds" => "pubg",
                        "rocketleague" => "rocketleague",
                        _ => "cs2"
                    });
                    break;
                case "league":
                    SetGame("lol");
                    break;
                case "win":
                case "wins":
                case "won":
                case "victory":
                case "victories":
                    SetResult("win");
                    break;
                case "loss":
                case "losses":
                case "lost":
                case "lose":
                case "defeat":
                case "defeats":
                    SetResult("loss");
                    break;
                case "clip":
                case "clips":
                    SetClip();
                    break;
                case "linked":
                    parsedLinked = true;
                    anyNatural = true;
                    break;
                case "favorite":
                case "favorites":
                case "favourite":
                case "favourites":
                case "fav":
                case "favs":
                    parsedFavorite = true;
                    anyNatural = true;
                    break;
                case "today":
                    SetDate("today");
                    break;
                case "yesterday":
                    SetDate("yesterday");
                    break;
                default:
                    matched = false;
                    break;
            }
            if (matched) tokens[i].Used = true;
            i++;
        }

        if (parsedLinked) parsedClipIntent = true;

        var now = (nowUtc ?? DateTime.UtcNow).ToUniversalTime();
        var dayStart = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc);
        DateTime? parsedFrom = null;
        DateTime? parsedTo = null;
        switch (parsedDate)
        {
            case "today": parsedFrom = dayStart; parsedTo = now; break;
            case "yesterday": parsedFrom = dayStart.AddDays(-1); parsedTo = dayStart.AddTicks(-1); break;
            case "thisweek": parsedFrom = now.AddDays(-7); parsedTo = now; break;
            case "lastweek": parsedFrom = now.AddDays(-14); parsedTo = now.AddDays(-7); break;
            case "thismonth": parsedFrom = now.AddDays(-30); parsedTo = now; break;
            case "lastmonth": parsedFrom = now.AddDays(-60); parsedTo = now.AddDays(-30); break;
        }

        var explicitFrom = !string.IsNullOrWhiteSpace(request.FromUtc) ? request.FromUtc.Trim() : string.Empty;
        var explicitTo = !string.IsNullOrWhiteSpace(request.ToUtc) ? request.ToUtc.Trim() : string.Empty;
        var fromUtc = explicitFrom.Length > 0 ? explicitFrom : parsedFrom?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;
        var toUtc = explicitTo.Length > 0 ? explicitTo : parsedTo?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;
        var explicitGame = (request.Game ?? string.Empty).Trim().ToLowerInvariant();
        var explicitResult = (request.Result ?? string.Empty).Trim().ToLowerInvariant();
        if (explicitResult != "win" && explicitResult != "loss") explicitResult = string.Empty;
        var gameFilter = explicitGame.Length > 0 ? explicitGame : parsedGame ?? string.Empty;
        var resultFilter = explicitResult.Length > 0 ? explicitResult : parsedResult;
        var favorite = request.Favorite || parsedFavorite;
        var linkedOnly = request.LinkedOnly || parsedLinked;
        var hasClips = request.HasClips || parsedClipIntent;
        var clipsOnly = request.ClipsOnly || parsedExplicitClipsOnly
            || (parsedClipIntent && !parsedClipEntity && resultFilter.Length == 0);

        var remaining = tokens.Where(t => !t.Used).Select(t => t.Text).ToList();
        if (anyNatural && parsedClipIntent)
            remaining = remaining.Where(t => t != "with" && t != "has" && t != "only").ToList();
        var literalQuery = anyNatural ? string.Join(" ", remaining) : raw;

        var interpreted = new List<string>();
        if (gameFilter.Length > 0) interpreted.Add(NaturalGameLabel(gameFilter));
        if (resultFilter.Length > 0) interpreted.Add(resultFilter == "win" ? "Wins" : "Losses");
        if (clipsOnly) interpreted.Add("Clips only");
        else if (hasClips) interpreted.Add("With clips");
        if (linkedOnly) interpreted.Add("Linked clips");
        if (favorite) interpreted.Add("Favorites");
        if (parsedDate.Length > 0)
        {
            var dateLabel = parsedDate switch
            {
                "today" => "Today",
                "yesterday" => "Yesterday",
                "thisweek" => "This week",
                "lastweek" => "Last week",
                "thismonth" => "This month",
                "lastmonth" => "Last month",
                _ => string.Empty
            };
            if (dateLabel.Length > 0 && explicitFrom.Length == 0 && explicitTo.Length == 0) interpreted.Add(dateLabel);
        }
        if (literalQuery.Length > 0) interpreted.Add($"Text: {literalQuery}");

        return new NaturalSearchParse
        {
            Filters = new SearchRequest
            {
                Query = literalQuery,
                Game = gameFilter,
                FromUtc = fromUtc,
                ToUtc = toUtc,
                Result = resultFilter,
                Favorite = favorite,
                HasClips = hasClips,
                ClipsOnly = clipsOnly,
                LinkedOnly = linkedOnly,
                Tag = (request.Tag ?? string.Empty).Trim().ToLowerInvariant(),
                Limit = request.Limit,
                SearchClipText = request.SearchClipText
            },
            Interpreted = interpreted
        };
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

