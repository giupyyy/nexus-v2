using System.Text.Json.Nodes;
using Nexus.App.Services;

namespace Nexus.App.Bridge;

public sealed partial class NexusBridge
{
    private SessionNotesService? _sessionNotesService;
    private SessionOrganizerService? _sessionOrganizerService;

    private SessionNotesService SessionNotes => _sessionNotesService ??= new SessionNotesService(_db);
    private SessionOrganizerService SessionOrganizer => _sessionOrganizerService ??= new SessionOrganizerService(_db);

    // Routes: notes:list, notes:add, notes:delete
    private object NotesListAction(JsonObject? p) =>
        new { notes = SessionNotes.GetNotes(GetString(p, "sessionId")) };

    private object NoteAddAction(JsonObject? p)
    {
        var note = SessionNotes.AddNote(GetString(p, "sessionId"), GetString(p, "text"));
        return new { ok = true, note };
    }

    private object NoteDeleteAction(JsonObject? p) => SessionNotes.DeleteNote(GetString(p, "id"));

    // Routes: sessions:merge, sessions:moveItems, sessions:split, sessions:undoOrganize
    private object SessionsMergeAction(JsonObject? p)
    {
        var result = SessionOrganizer.Merge(GetString(p, "sourceId"), GetString(p, "targetId"));
        RecheckClipLinksAfterTimingChange();
        NotifySessionsChanged();
        return result;
    }

    private object SessionsMoveItemsAction(JsonObject? p)
    {
        var result = SessionOrganizer.MoveItems(
            GetString(p, "sourceId"),
            GetStringOrNull(p, "targetId"),
            GetStringOrNull(p, "newSessionName"),
            SessionToolsStringList(p, "matchIds"),
            SessionToolsStringList(p, "trackedIds"));
        RecheckClipLinksAfterTimingChange();
        NotifySessionsChanged();
        return result;
    }

    private object SessionsSplitAction(JsonObject? p)
    {
        var result = SessionOrganizer.Split(
            GetString(p, "sessionId"),
            GetStringOrNull(p, "newName"),
            SessionToolsStringList(p, "matchIds"),
            SessionToolsStringList(p, "trackedIds"));
        RecheckClipLinksAfterTimingChange();
        NotifySessionsChanged();
        return result;
    }

    private object SessionsUndoOrganizeAction(JsonObject? p)
    {
        var result = SessionOrganizer.Undo(GetString(p, "undoId"));
        RecheckClipLinksAfterTimingChange();
        NotifySessionsChanged();
        return result;
    }

    private void NotifySessionsChanged()
    {
        try { _tracking.OnSessionChanged(); } catch { }
        Emit("sessions:changed", new { });
    }

    private static List<string> SessionToolsStringList(JsonObject? p, string key)
    {
        var list = new List<string>();
        if (p == null || !p.ContainsKey(key) || p[key] == null) return list;
        try
        {
            if (p[key] is JsonArray arr)
            {
                foreach (var node in arr)
                {
                    var value = node?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
                }
            }
            else
            {
                var single = p[key]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(single)) list.Add(single);
            }
        }
        catch
        {
            // Ignore malformed item lists; the organizer service validates empty input.
        }
        return list;
    }
}
