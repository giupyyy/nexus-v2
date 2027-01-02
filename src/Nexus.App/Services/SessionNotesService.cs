using System.Globalization;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class SessionNoteView
{
    public string Id { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public int OffsetSeconds { get; set; }
    public string? NearestMatchId { get; set; }
    public string? NearestMatchLabel { get; set; }
    public string? NearestClipId { get; set; }
    public string? NearestClipLabel { get; set; }
}

/// <summary>Live session notes with a time offset and the nearest match or linked clip.</summary>
public sealed class SessionNotesService
{
    private const int MaxNoteLength = 500;
    private readonly DatabaseService _db;

    public SessionNotesService(DatabaseService db)
    {
        _db = db;
    }

    public List<SessionNoteView> GetNotes(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return new List<SessionNoteView>();
        var session = _db.GetSessionById(sessionId);
        if (session == null) throw new InvalidOperationException("Session was not found.");
        return Enrich(session, _db.GetSessionNotes(sessionId));
    }

    public SessionNoteView AddNote(string sessionId, string? text)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) throw new InvalidOperationException("Session was not found.");
        var session = _db.GetSessionById(sessionId);
        if (session == null) throw new InvalidOperationException("Session was not found.");
        var clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0) throw new InvalidOperationException("Write a note first.");
        if (clean.Length > MaxNoteLength) clean = clean[..MaxNoteLength].TrimEnd();
        var row = _db.InsertSessionNote(sessionId, clean);
        return Enrich(session, new List<SessionNoteRow> { row }).First();
    }

    public object DeleteNote(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Note was not found.");
        if (!_db.DeleteSessionNote(id)) throw new InvalidOperationException("Note was not found.");
        return new { ok = true, id };
    }

    private List<SessionNoteView> Enrich(SessionRecord session, List<SessionNoteRow> rows)
    {
        var notes = rows.OrderBy(r => r.CreatedAtUtc, StringComparer.Ordinal).ToList();
        var matches = _db.GetMatches(session.Id, null);
        var matchIds = new HashSet<string>(matches.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        var clips = ClipCollectionHelper.CollapseDuplicates(_db.GetClips())
            .Where(c => string.Equals(c.SessionId, session.Id, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(c.MatchId) && matchIds.Contains(c.MatchId!)))
            .ToList();
        var matchTimes = matches
            .Select(m => (Match: m, Time: ParseUtc(m.RecordedAtUtc)))
            .Where(x => x.Time.HasValue)
            .ToList();
        var clipTimes = clips
            .Select(c => (Clip: c, Time: ParseUtc(c.ModifiedAtUtc) ?? ParseUtc(c.CreatedAtUtc)))
            .Where(x => x.Time.HasValue)
            .ToList();
        var sessionStart = ParseUtc(session.StartedAtUtc);

        var result = new List<SessionNoteView>(notes.Count);
        foreach (var note in notes)
        {
            var noteTime = ParseUtc(note.CreatedAtUtc);
            var view = new SessionNoteView
            {
                Id = note.Id,
                SessionId = note.SessionId,
                Text = note.Text,
                CreatedAtUtc = note.CreatedAtUtc,
                OffsetSeconds = noteTime.HasValue && sessionStart.HasValue
                    ? Math.Max(0, (int)Math.Round((noteTime.Value - sessionStart.Value).TotalSeconds))
                    : 0
            };
            if (noteTime.HasValue && matchTimes.Count > 0)
            {
                var nearestMatch = matchTimes
                    .OrderBy(x => Math.Abs((x.Time!.Value - noteTime.Value).TotalSeconds))
                    .First();
                view.NearestMatchId = nearestMatch.Match.Id;
                view.NearestMatchLabel = nearestMatch.Match.Label;
            }
            if (noteTime.HasValue && clipTimes.Count > 0)
            {
                var nearestClip = clipTimes
                    .OrderBy(x => Math.Abs((x.Time!.Value - noteTime.Value).TotalSeconds))
                    .First();
                view.NearestClipId = nearestClip.Clip.Id;
                view.NearestClipLabel = nearestClip.Clip.FileName;
            }
            result.Add(view);
        }
        return result;
    }

    private static DateTime? ParseUtc(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
            return dt;
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return dto.UtcDateTime;
        return null;
    }
}
