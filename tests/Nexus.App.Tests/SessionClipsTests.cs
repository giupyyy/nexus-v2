using System.Buffers.Binary;
using System.IO;
using System.Text;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class SessionClipsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _clipsDir;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService _clips;

    public SessionClipsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-session-clips-" + Guid.NewGuid().ToString("N"));
        _clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(_clipsDir);
        _db = new DatabaseService(Path.Combine(_dir, "data"));
        _settings = new SettingsService(_db);
        _settings.Current.ClipFolders = new List<string> { _clipsDir };
        _settings.Current.ClipAutoMatchWindowMinutes = 15;
        _settings.Current.ClipAutoLink = true;
        _settings.Save(_settings.Current);
        _clips = new ClipLibraryService(_db, _settings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string name, string game, string startedUtc, string endedUtc) => new()
    {
        Id = id,
        Name = name,
        Mode = "Ranked",
        StartedAtUtc = startedUtc,
        EndedAtUtc = endedUtc,
        Status = "completed",
        ArchivePath = "",
        Notes = "",
        Game = game,
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label, string recordedUtc, int durationSeconds) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = label,
        OriginalFileName = "replay.replay",
        OriginalFilePath = "C:\\demos\\replay.replay",
        ArchivedFilePath = "",
        FileHash = "hash-" + id,
        FileSizeBytes = 0,
        RecordedAtUtc = recordedUtc,
        CreatedAtUtc = recordedUtc,
        DurationSeconds = durationSeconds,
        Mode = "Ranked"
    };

    private static byte[] Box(string type, byte[] payload)
    {
        var output = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), (uint)output.Length);
        Encoding.ASCII.GetBytes(type, output.AsSpan(4, 4));
        payload.CopyTo(output.AsSpan(8));
        return output;
    }

    private static byte[] Mp4At(DateTime recordedUtc, double durationSeconds, string uniqueText)
    {
        var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        uint created = (uint)Math.Max(0, (recordedUtc.ToUniversalTime() - epoch).TotalSeconds);
        var payload = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), created);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), created);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), (uint)Math.Round(durationSeconds * 1000));
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isom"));
        var mp4 = ftyp.Concat(Box("moov", Box("mvhd", payload))).ToArray();
        // A unique free box keeps content hashes distinct when test clips have the same timing.
        return mp4.Concat(Box("free", Encoding.UTF8.GetBytes(uniqueText))).ToArray();
    }

    private ClipRecord WriteClip(string name, string modifiedUtc)
    {
        var path = Path.Combine(_clipsDir, name);
        var when = DateTime.Parse(modifiedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
        File.WriteAllBytes(path, Mp4At(when, 60, name));
        File.SetLastWriteTimeUtc(path, when);
        var listed = _clips.ScanAndRefresh(autoLink: false);
        return listed.Single(c => string.Equals(c.FileName, name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Archived_Match_Clip_Within_Window_Auto_Links_With_Session_And_Ignore_Far_Clip()
    {
        _db.InsertSession(NewSession("s1", "Fortnite Night", "fortnite", "2027-01-02T10:00:00.0000000Z", "2027-01-02T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m1", "s1", "Game 1", "2027-01-02T10:30:00.0000000Z", 600));

        var near = WriteClip("near.mp4", "2027-01-02T10:35:00.0000000Z");
        var far = WriteClip("far.mp4", "2027-01-02T13:30:00.0000000Z");

        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions();
        var nearClip = saved.Single(c => c.Id == near.Id);
        var farClip = saved.Single(c => c.Id == far.Id);

        Assert.Equal("m1", nearClip.MatchId);
        Assert.Equal("s1", nearClip.SessionId);
        Assert.Null(nearClip.TrackedMatchId);
        Assert.Null(farClip.MatchId);
        Assert.Null(farClip.SessionId);

        var sessionClips = _clips.GetSessionClips("s1");
        Assert.Single(sessionClips);
        Assert.Equal(near.Id, sessionClips[0].Id);
        Assert.NotEmpty(sessionClips[0].MediaUrl);
    }

    [Fact]
    public void Tracked_Match_Clip_Links_Tracked_Match_And_Session_Without_Archived_Row()
    {
        _db.InsertSession(NewSession("s2", "Valorant Ranked", "valorant", "2027-01-03T12:00:00.0000000Z", "2027-01-03T13:00:00.0000000Z"));
        var repo = new TrackingRepository(_db);
        Assert.True(repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tm1",
            Game = "valorant",
            ExternalId = "val-ext-1",
            SessionId = "s2",
            Mode = "Competitive",
            Map = "Ascent",
            Agent = "Jett",
            Kills = 20,
            Deaths = 11,
            Assists = 4,
            Win = true,
            DurationSeconds = 1800,
            StartedAtUtc = "2027-01-03T12:10:00.0000000Z",
            EndedAtUtc = "2027-01-03T12:40:00.0000000Z",
            CreatedAtUtc = "2027-01-03T12:40:00.0000000Z"
        }));

        var clip = WriteClip("ace.mp4", "2027-01-03T12:25:00.0000000Z");
        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().Single(c => c.Id == clip.Id);

        Assert.Null(saved.MatchId);
        Assert.Equal("tm1", saved.TrackedMatchId);
        Assert.Equal("s2", saved.SessionId);
        Assert.Contains("Ascent", saved.TrackedMatchLabel ?? saved.MatchLabel ?? "");

        var sessionClips = _clips.GetSessionClips("s2");
        Assert.Single(sessionClips);
        Assert.Equal("tm1", sessionClips[0].TrackedMatchId);
        Assert.Equal("s2", sessionClips[0].SessionId);
    }

    [Fact]
    public void Clip_Inside_Session_Time_Links_Directly_When_Session_Clips_Are_Loaded()
    {
        _db.InsertSession(NewSession("s3", "Apex Session", "apex", "2027-01-04T08:00:00.0000000Z", "2027-01-04T09:00:00.0000000Z"));
        var inside = WriteClip("inside.mp4", "2027-01-04T08:25:00.0000000Z");
        var outside = WriteClip("outside.mp4", "2027-01-04T10:30:00.0000000Z");

        // No matches yet: GetAllWithSuggestions cannot assign a match.
        var before = _clips.GetAllWithSuggestions().Single(c => c.Id == inside.Id);
        Assert.Null(before.SessionId);

        var sessionClips = _clips.GetSessionClips("s3", autoLink: true);
        Assert.Single(sessionClips);
        Assert.Equal(inside.Id, sessionClips[0].Id);
        Assert.Equal("s3", sessionClips[0].SessionId);
        Assert.Null(sessionClips[0].MatchId);
        Assert.Null(sessionClips[0].TrackedMatchId);
        Assert.DoesNotContain(_clips.GetAllWithSuggestions(), c => c.Id == outside.Id && c.SessionId != null);
    }

    [Fact]
    public void Manual_Unlink_Is_Remembered_And_Not_Auto_Relinked()
    {
        _db.InsertSession(NewSession("s4", "Fortnite Session", "fortnite", "2027-01-05T10:00:00.0000000Z", "2027-01-05T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m4", "s4", "Game 1", "2027-01-05T10:20:00.0000000Z", 600));
        var clip = WriteClip("clutch.mp4", "2027-01-05T10:22:00.0000000Z");
        _clips.ScanAndRefresh(autoLink: true);
        Assert.Equal("m4", _clips.GetAllWithSuggestions().Single(c => c.Id == clip.Id).MatchId);

        _clips.UpdateClip(clip.Id, null, true, "clutch", "keep this note");
        var unlinked = _clips.GetAllWithSuggestions().Single(c => c.Id == clip.Id);
        Assert.Null(unlinked.MatchId);
        Assert.Null(unlinked.TrackedMatchId);
        Assert.Null(unlinked.SessionId);
        Assert.True(unlinked.LinkExcluded);
        Assert.True(unlinked.IsFavorite);
        Assert.Equal("keep this note", unlinked.Notes);

        _clips.AutoLinkSuggestedClips();
        _clips.GetSessionClips("s4", autoLink: true);
        var after = _clips.GetAllWithSuggestions().Single(c => c.Id == clip.Id);
        Assert.Null(after.MatchId);
        Assert.Null(after.SessionId);
        Assert.True(after.LinkExcluded);
        Assert.Empty(_clips.GetSessionClips("s4", autoLink: false));
    }

    [Fact]
    public void Session_Clips_Are_Not_Duplicated_When_Tracked_Row_Mirrors_Archived_Replay()
    {
        _db.InsertSession(NewSession("s5", "Fortnite Duplicate", "fortnite", "2027-01-06T10:00:00.0000000Z", "2027-01-06T11:00:00.0000000Z"));
        var match = NewMatch("m5", "s5", "Game 1", "2027-01-06T10:20:00.0000000Z", 600);
        match.FileHash = "same-hash";
        _db.InsertMatch(match);
        var repo = new TrackingRepository(_db);
        repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tm5",
            Game = "fortnite",
            ExternalId = "same-hash",
            SessionId = "s5",
            Win = true,
            StartedAtUtc = "2027-01-06T10:20:00.0000000Z",
            EndedAtUtc = "2027-01-06T10:30:00.0000000Z",
            CreatedAtUtc = "2027-01-06T10:30:00.0000000Z"
        });
        var clip = WriteClip("one.mp4", "2027-01-06T10:21:00.0000000Z");

        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().Single(c => c.Id == clip.Id);
        Assert.Equal("m5", saved.MatchId);
        Assert.Null(saved.TrackedMatchId);

        var sessionClips = _clips.GetSessionClips("s5");
        Assert.Single(sessionClips);
    }
}
