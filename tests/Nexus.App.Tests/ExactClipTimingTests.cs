using System.Buffers.Binary;
using System.IO;
using System.Text;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ExactClipTimingTests : IDisposable
{
    private readonly string _dir;
    private readonly string _clipsDir;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService _clips;

    public ExactClipTimingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-exact-clips-" + Guid.NewGuid().ToString("N"));
        _clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(_clipsDir);
        _db = new DatabaseService(Path.Combine(_dir, "data"));
        _settings = new SettingsService(_db);
        _settings.Current.ClipFolders = new List<string> { _clipsDir };
        _settings.Current.ClipAutoLink = true;
        _settings.Current.ClipAutoMatchWindowMinutes = 15; // must have no effect on linking
        _settings.Save(_settings.Current);
        _clips = new ClipLibraryService(_db, _settings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord NewSession(string id, string startedUtc, string endedUtc) => new()
    {
        Id = id,
        Name = "Exact Session",
        Mode = "Ranked",
        StartedAtUtc = startedUtc,
        EndedAtUtc = endedUtc,
        Status = "completed",
        ArchivePath = "",
        Notes = "",
        Game = "fortnite",
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string recordedUtc, int? durationSeconds) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = "Game 1",
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\missing\replay.replay",
        ArchivedFilePath = "",
        FileHash = "hash-" + id,
        FileSizeBytes = 0,
        RecordedAtUtc = recordedUtc,
        CreatedAtUtc = recordedUtc,
        DurationSeconds = durationSeconds,
        Mode = "Ranked"
    };

    private ClipRecord WriteClip(string name, string modifiedUtc, byte[]? bytes = null)
    {
        var path = Path.Combine(_clipsDir, name);
        var when = DateTime.Parse(modifiedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
        // Default test clips carry exact video time equal to their file time and a unique payload.
        File.WriteAllBytes(path, bytes ?? (Mp4WithMetadata(when, 60).Concat(Box("free", Encoding.UTF8.GetBytes(name))).ToArray()));
        File.SetLastWriteTimeUtc(path, when);
        var listed = _clips.ScanAndRefresh(autoLink: false);
        return listed.Single(c => string.Equals(c.FileName, name, StringComparison.OrdinalIgnoreCase));
    }

    private static void WriteReplayHeader(string path, DateTime recordedUtc, uint lengthMs)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.UTF8);
        bw.Write(0x1CA2E27Fu);   // replay magic
        bw.Write(4u);            // file version (no custom versions, no encrypted flag)
        bw.Write(lengthMs);
        bw.Write(0u);            // network version
        bw.Write(0u);            // changelist
        var name = Encoding.UTF8.GetBytes("TestReplay\0");
        bw.Write(name.Length);
        bw.Write(name);
        bw.Write(0u);            // not live
        bw.Write(recordedUtc.ToBinary());
        bw.Write(0u);            // not compressed
    }

    private static byte[] Box(string type, byte[] payload)
    {
        var output = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), (uint)output.Length);
        Encoding.ASCII.GetBytes(type, output.AsSpan(4, 4));
        payload.CopyTo(output.AsSpan(8));
        return output;
    }

    private static byte[] Mp4WithMetadata(DateTime? recordedUtc, double durationSeconds)
    {
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isom"));
        uint created = 0;
        if (recordedUtc.HasValue)
        {
            var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            created = (uint)Math.Max(0, (recordedUtc.Value.ToUniversalTime() - epoch).TotalSeconds);
        }
        var payload = new byte[100];
        payload[0] = 0; // version 0
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), created);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), created);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), 1000); // timescale
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), (uint)Math.Round(durationSeconds * 1000));
        var mvhd = Box("mvhd", payload);
        return ftyp.Concat(Box("moov", mvhd)).ToArray();
    }

    [Fact]
    public void Clip_Outside_Actual_Replay_Time_Is_Not_Linked_Even_When_Close()
    {
        _db.InsertSession(NewSession("s1", "2027-01-10T10:00:00.0000000Z", "2027-01-10T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m1", "s1", "2027-01-10T10:30:00.0000000Z", 600)); // exact replay: 10:30-10:40

        var before = WriteClip("before.mp4", "2027-01-10T10:25:00.0000000Z"); // 5 min before start (old window would link)
        var atStart = WriteClip("at-start.mp4", "2027-01-10T10:30:00.0000000Z");
        var inside = WriteClip("inside.mp4", "2027-01-10T10:39:00.0000000Z");
        var atEnd = WriteClip("at-end.mp4", "2027-01-10T10:40:00.0000000Z");
        var after = WriteClip("after.mp4", "2027-01-10T10:50:00.0000000Z"); // 10 min after end (old window would link)

        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().ToDictionary(c => c.Id);

        Assert.Null(saved[before.Id].MatchId);
        Assert.Null(saved[after.Id].MatchId);
        Assert.Null(saved[atEnd.Id].MatchId);
        Assert.Equal("m1", saved[atStart.Id].MatchId);
        Assert.Equal("m1", saved[inside.Id].MatchId);
    }

    [Fact]
    public void Replay_Header_Start_And_Length_Override_Stored_Estimate_And_Refresh_The_Match()
    {
        var replayDir = Path.Combine(_dir, "replays");
        Directory.CreateDirectory(replayDir);
        var replayPath = Path.Combine(replayDir, "Game 01.replay");
        var headerStart = new DateTime(2027, 1, 11, 12, 0, 0, DateTimeKind.Utc);
        WriteReplayHeader(replayPath, headerStart, 600_000); // exact replay: 12:00-12:10

        _db.InsertSession(NewSession("s2", "2027-01-11T12:00:00.0000000Z", "2027-01-11T13:00:00.0000000Z"));
        var match = NewMatch("m2", "s2", "2027-01-11T12:20:00.0000000Z", 1500); // wrong estimate stored earlier
        match.ArchivedFilePath = replayPath;
        match.OriginalFilePath = replayPath;
        _db.InsertMatch(match);

        var parsedHeader = ReplayHeaderParser.Parse(replayPath);
        Assert.True(parsedHeader.IsValid);
        Assert.Equal(headerStart, parsedHeader.RecordedAtUtc);
        Assert.Equal(600_000u, parsedHeader.LengthInMs);

        var exact = WriteClip("exact.mp4", "2027-01-11T12:05:00.0000000Z");
        var oldEstimateOnly = WriteClip("old-estimate.mp4", "2027-01-11T12:25:00.0000000Z");

        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().ToDictionary(c => c.Id);

        Assert.Equal("m2", saved[exact.Id].MatchId);
        Assert.Null(saved[oldEstimateOnly.Id].MatchId);

        var refreshed = _db.GetMatchById("m2")!;
        Assert.Equal(headerStart, DateTime.Parse(refreshed.RecordedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime());
        Assert.Equal(600, refreshed.DurationSeconds);
    }

    [Fact]
    public void Clip_Video_Recorded_Time_And_Length_Are_Used_Instead_Of_File_Time()
    {
        _db.InsertSession(NewSession("s3", "2027-01-12T10:00:00.0000000Z", "2027-01-12T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m3", "s3", "2027-01-12T10:00:00.0000000Z", 600)); // exact replay: 10:00-10:10

        // Video recorded at 09:59 for 2 minutes: 09:59-10:01 overlaps the replay. File time is far away.
        var overlapping = WriteClip("overlap.mp4", "2027-01-12T20:00:00.0000000Z",
            Mp4WithMetadata(new DateTime(2027, 1, 12, 9, 59, 0, DateTimeKind.Utc), 120));
        // Video recorded at 09:40 for 1 minute: no overlap, even though the file time is inside the replay.
        var early = WriteClip("early.mp4", "2027-01-12T10:05:00.0000000Z",
            Mp4WithMetadata(new DateTime(2027, 1, 12, 9, 40, 0, DateTimeKind.Utc), 60));

        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().ToDictionary(c => c.Id);

        Assert.Equal("m3", saved[overlapping.Id].MatchId);
        Assert.Null(saved[early.Id].MatchId);
        Assert.Equal(120, saved[overlapping.Id].DurationSeconds);
        Assert.Equal(
            new DateTime(2027, 1, 12, 9, 59, 0, DateTimeKind.Utc),
            DateTime.Parse(saved[overlapping.Id].RecordedAtUtc!, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime());
    }

    [Fact]
    public void Missing_Replay_Duration_Is_Not_Estimated_And_Does_Not_Link_The_Match()
    {
        _db.InsertSession(NewSession("s4", "2027-01-13T10:00:00.0000000Z", "2027-01-13T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m4", "s4", "2027-01-13T10:30:00.0000000Z", null));

        var clip = WriteClip("no-duration.mp4", "2027-01-13T10:32:00.0000000Z");
        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().Single(c => c.Id == clip.Id);

        Assert.Null(saved.MatchId);
    }

    [Fact]
    public void Session_Only_Link_Needs_The_Clip_Inside_The_Real_Session_Time()
    {
        _db.InsertSession(NewSession("s5", "2027-01-14T08:00:00.0000000Z", "2027-01-14T09:00:00.0000000Z"));
        var before = WriteClip("before-session.mp4", "2027-01-14T07:55:00.0000000Z");
        var inside = WriteClip("inside-session.mp4", "2027-01-14T08:25:00.0000000Z");
        var after = WriteClip("after-session.mp4", "2027-01-14T09:05:00.0000000Z");

        var linked = _clips.GetSessionClips("s5", autoLink: true);
        Assert.Contains(linked, c => c.Id == inside.Id);
        Assert.DoesNotContain(linked, c => c.Id == before.Id);
        Assert.DoesNotContain(linked, c => c.Id == after.Id);
    }
}
