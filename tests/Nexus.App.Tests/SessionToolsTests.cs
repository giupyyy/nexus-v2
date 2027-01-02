using Microsoft.Data.Sqlite;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class SessionToolsTests : IDisposable
{
    private readonly string _dir;
    private readonly DatabaseService _db;
    private const string T0 = "2027-01-02T10:00:00.0000000Z";

    public SessionToolsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-session-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _db = new DatabaseService(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string At(int minutes) =>
        DateTime.Parse(T0, null, System.Globalization.DateTimeStyles.RoundtripKind).AddMinutes(minutes).ToString("O");

    private static SessionRecord NewSession(string id, string name, string startedAt = T0, string status = "completed", string game = "fortnite") => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked Solo",
        StartedAtUtc = startedAt,
        EndedAtUtc = status == "completed" ? At(60) : null,
        Status = status,
        ArchivePath = "",
        Notes = "",
        Game = game,
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, int number, string label, string recordedAt) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = number,
        Label = label,
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\demos\replay.replay",
        ArchivedFilePath = Path.Combine(Path.GetTempPath(), "nexus-session-tools-fake", $"{id}.replay"),
        FileHash = "hash-" + id,
        FileSizeBytes = 10,
        RecordedAtUtc = recordedAt,
        DurationSeconds = 600,
        Mode = "Ranked Solo",
        CreatedAtUtc = recordedAt
    };

    private void Exec(string sql)
    {
        using var conn = new SqliteConnection($"Data Source={_db.DatabasePath};Pooling=False");
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA busy_timeout=5000;";
            pragma.ExecuteNonQuery();
        }
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private void SeedTracked(string id, string sessionId, string startedAt)
    {
        Exec($"""
            INSERT INTO tracked_matches
              (id, game, external_id, session_id, mode, map, agent, kills, deaths, assists, damage,
               placement, score, win, duration_seconds, started_at_utc, ended_at_utc, source, label,
               notes, corrected, created_at_utc, extra_json, is_favorite)
            VALUES
              ('{id}', 'fortnite', 'ext-{id}', '{sessionId}', 'Ranked Solo', 'Tilted', '', 5, 1, 2, 900,
               3, 100, 0, 600, '{startedAt}', '{startedAt}', 'auto', 'Tracked {id}', '', 0, '{startedAt}', '', 0)
            """);
    }

    private void SeedClip(string id, string matchId, string fileName, string modifiedAt)
    {
        Exec($"""
            INSERT INTO clips
              (id, file_name, file_path, folder_group, source_root, file_size_bytes, created_at_utc,
               modified_at_utc, match_id, is_favorite, tags, notes)
            VALUES
              ('{id}', '{fileName}', 'C:\\clips\\{fileName}', 'Clips', 'C:\\clips', 100, '{modifiedAt}',
               '{modifiedAt}', '{matchId}', 0, '', '')
            """);
    }

    private void SeedBasics()
    {
        _db.InsertSession(NewSession("s1", "Alpha Session"));
        _db.InsertSession(NewSession("s2", "Beta Session"));
        _db.InsertMatch(NewMatch("m1", "s1", 1, "Game 1", At(10)));
        _db.InsertMatch(NewMatch("m2", "s1", 2, "Game 2", At(30)));
        SeedTracked("tm1", "s1", At(20));
        SeedClip("c1", "m1", "clutch.mp4", At(11));
        SeedClip("c2", "m2", "final.mp4", At(29));
    }

    private SessionNoteRow InsertNoteAt(string id, string sessionId, string text, string createdAtUtc)
    {
        var row = _db.InsertSessionNote(sessionId, text);
        Exec($"UPDATE session_notes SET id = '{id}', created_at_utc = '{createdAtUtc}' WHERE id = '{row.Id}'");
        return new SessionNoteRow { Id = id, SessionId = sessionId, Text = text, CreatedAtUtc = createdAtUtc };
    }

    // ---------- Session notes ----------

    [Fact]
    public void Notes_Add_Trims_And_Limits_Length_And_Rejects_Empty()
    {
        SeedBasics();
        var notes = new SessionNotesService(_db);

        Assert.Throws<InvalidOperationException>(() => notes.AddNote("s1", "   "));
        Assert.Throws<InvalidOperationException>(() => notes.AddNote("missing", "hello"));

        var added = notes.AddNote("s1", "  good rotation  ");
        Assert.Equal("good rotation", added.Text);
        Assert.StartsWith("note-", added.Id);

        var longNote = notes.AddNote("s1", new string('x', 650));
        Assert.Equal(500, longNote.Text.Length);
        Assert.Equal(2, _db.GetSessionNotes("s1").Count);
    }

    [Fact]
    public void Notes_List_Shows_Time_Offset_And_Nearest_Match_And_Clip()
    {
        SeedBasics();
        InsertNoteAt("n1", "s1", "early note", At(10));
        InsertNoteAt("n2", "s1", "late note", At(29));
        var notes = new SessionNotesService(_db);

        var list = notes.GetNotes("s1");

        Assert.Equal(2, list.Count);
        Assert.Equal(600, list[0].OffsetSeconds);
        Assert.Equal("m1", list[0].NearestMatchId);
        Assert.Equal("Game 1", list[0].NearestMatchLabel);
        Assert.Equal("c1", list[0].NearestClipId);
        Assert.Equal("clutch.mp4", list[0].NearestClipLabel);

        Assert.Equal(1740, list[1].OffsetSeconds);
        Assert.Equal("m2", list[1].NearestMatchId);
        Assert.Equal("Game 2", list[1].NearestMatchLabel);
        Assert.Equal("c2", list[1].NearestClipId);
        Assert.Equal("final.mp4", list[1].NearestClipLabel);
        Assert.Throws<InvalidOperationException>(() => notes.GetNotes("missing"));
    }

    [Fact]
    public void Notes_Delete_Removes_Note_And_Unknown_Id_Throws()
    {
        SeedBasics();
        var notes = new SessionNotesService(_db);
        var added = notes.AddNote("s1", "remove me");

        notes.DeleteNote(added.Id);

        Assert.Empty(notes.GetNotes("s1"));
        Assert.Throws<InvalidOperationException>(() => notes.DeleteNote(added.Id));
        Assert.Throws<InvalidOperationException>(() => notes.DeleteNote(""));
    }

    // ---------- Session organizer ----------

    [Fact]
    public void Merge_Moves_Everything_And_Undo_Restores_Source()
    {
        SeedBasics();
        InsertNoteAt("n1", "s1", "keep this note", At(12));
        var organizer = new SessionOrganizerService(_db);

        var result = organizer.Merge("s1", "s2");

        Assert.True(result.Ok);
        Assert.Equal("s2", result.TargetSessionId);
        Assert.Equal(2, result.MovedMatches);
        Assert.Equal(1, result.MovedTracked);
        Assert.Equal(1, result.MovedNotes);
        Assert.Null(_db.GetSessionById("s1"));
        Assert.NotNull(_db.GetSessionById("s2"));
        Assert.Equal("s2", _db.GetMatchById("m1")!.SessionId);
        Assert.Equal("s2", _db.GetMatchById("m2")!.SessionId);
        Assert.Empty(_db.GetSessionNotes("s1"));
        Assert.Single(_db.GetSessionNotes("s2"));

        var undo = organizer.Undo(result.UndoId);

        Assert.True(undo.Ok);
        var restored = _db.GetSessionById("s1");
        Assert.NotNull(restored);
        Assert.Equal("Alpha Session", restored!.Name);
        Assert.Equal("fortnite", restored.Game);
        Assert.Equal("s1", _db.GetMatchById("m1")!.SessionId);
        Assert.Equal("s1", _db.GetMatchById("m2")!.SessionId);
        Assert.Single(_db.GetSessionNotes("s1"));
        Assert.Empty(_db.GetSessionNotes("s2"));
        Assert.NotNull(_db.GetSessionById("s2"));
        Assert.Throws<InvalidOperationException>(() => organizer.Undo(result.UndoId));
    }

    [Fact]
    public void MoveItems_To_Existing_Session_Moves_Selected_Only_And_Undo_Works()
    {
        SeedBasics();
        var organizer = new SessionOrganizerService(_db);

        var result = organizer.MoveItems("s1", "s2", null, new[] { "m1" }, new[] { "tm1" });

        Assert.Equal("s2", result.TargetSessionId);
        Assert.Equal(1, result.MovedMatches);
        Assert.Equal(1, result.MovedTracked);
        Assert.Equal("s2", _db.GetMatchById("m1")!.SessionId);
        Assert.Equal("s1", _db.GetMatchById("m2")!.SessionId);
        Assert.Equal("s2", _db.GetTrackedMatchesForScoring().Single(x => x.Id == "tm1").SessionId);

        organizer.Undo(result.UndoId);

        Assert.Equal("s1", _db.GetMatchById("m1")!.SessionId);
        Assert.Equal("s1", _db.GetMatchById("m2")!.SessionId);
        Assert.Equal("s1", _db.GetTrackedMatchesForScoring().Single(x => x.Id == "tm1").SessionId);
    }

    [Fact]
    public void MoveItems_To_New_Session_Clones_Metadata_And_Undo_Removes_New_Session()
    {
        SeedBasics();
        var organizer = new SessionOrganizerService(_db);

        var result = organizer.MoveItems("s1", null, "  Late Games  ", new[] { "m2" }, null);

        Assert.NotNull(result.NewSessionId);
        var created = _db.GetSessionById(result.NewSessionId!);
        Assert.NotNull(created);
        Assert.Equal("Late Games", created!.Name);
        Assert.Equal("completed", created.Status);
        Assert.Equal("fortnite", created.Game);
        Assert.Equal("Ranked Solo", created.Mode);
        Assert.Equal("", created.ArchivePath);
        Assert.Equal(result.NewSessionId, _db.GetMatchById("m2")!.SessionId);
        Assert.Equal("s1", _db.GetMatchById("m1")!.SessionId);

        organizer.Undo(result.UndoId);

        Assert.Null(_db.GetSessionById(result.NewSessionId!));
        Assert.Equal("s1", _db.GetMatchById("m2")!.SessionId);
    }

    [Fact]
    public void Split_Creates_Named_Session_And_Undo_Puts_Items_Back()
    {
        SeedBasics();
        var organizer = new SessionOrganizerService(_db);

        var result = organizer.Split("s1", "Late Games", new[] { "m2" }, new[] { "tm1" });

        Assert.NotNull(result.NewSessionId);
        Assert.Equal("Late Games", _db.GetSessionById(result.NewSessionId!)!.Name);
        Assert.Equal(result.NewSessionId, _db.GetMatchById("m2")!.SessionId);
        Assert.Equal("s1", _db.GetMatchById("m1")!.SessionId);
        Assert.Equal(result.NewSessionId, _db.GetTrackedMatchesForScoring().Single(x => x.Id == "tm1").SessionId);

        organizer.Undo(result.UndoId);

        Assert.Null(_db.GetSessionById(result.NewSessionId!));
        Assert.Equal("s1", _db.GetMatchById("m2")!.SessionId);
        Assert.Equal("s1", _db.GetTrackedMatchesForScoring().Single(x => x.Id == "tm1").SessionId);
    }

    [Fact]
    public void Organizer_Validates_Active_Sessions_Selection_And_Names()
    {
        SeedBasics();
        _db.InsertSession(NewSession("sActive", "Live Session", T0, "active"));
        var organizer = new SessionOrganizerService(_db);

        Assert.Throws<InvalidOperationException>(() => organizer.Merge("s1", "s1"));
        Assert.Throws<InvalidOperationException>(() => organizer.Merge("sActive", "s2"));
        Assert.Throws<InvalidOperationException>(() => organizer.Merge("s1", "sActive"));
        Assert.Throws<InvalidOperationException>(() => organizer.MoveItems("s1", "s2", null, Array.Empty<string>(), Array.Empty<string>()));
        Assert.Throws<InvalidOperationException>(() => organizer.MoveItems("s1", "s2", null, new[] { "not-in-session" }, null));
        Assert.Throws<InvalidOperationException>(() => organizer.MoveItems("s1", null, null, new[] { "m1" }, null));
        Assert.Throws<InvalidOperationException>(() => organizer.Split("s1", "  ", new[] { "m1" }, null));
        Assert.Throws<InvalidOperationException>(() => organizer.Split("s1", "New", null, null));
    }

    [Fact]
    public void Moving_To_Another_Session_Works_And_Unknown_Undo_Throws()
    {
        SeedBasics();
        var organizer = new SessionOrganizerService(_db);
        var result = organizer.MoveItems("s1", "s2", null, new[] { "m2" }, null);
        Assert.Equal("s2", _db.GetMatchById("m2")!.SessionId);
        organizer.Undo(result.UndoId);
        Assert.Equal("s1", _db.GetMatchById("m2")!.SessionId);

        var ex = Assert.Throws<InvalidOperationException>(() => organizer.Undo("missing-undo"));
        Assert.Contains("no longer available", ex.Message.ToLowerInvariant());
        Assert.Throws<InvalidOperationException>(() => organizer.Undo(""));
    }
}
