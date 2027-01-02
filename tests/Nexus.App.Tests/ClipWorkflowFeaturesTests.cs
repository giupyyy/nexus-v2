using System.Buffers.Binary;
using System.IO;
using System.Text;
using Nexus.App.Models;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ClipWorkflowFeaturesTests : IDisposable
{
    private readonly string _dir;
    private readonly string _clipsDir;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService _clips;

    public ClipWorkflowFeaturesTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clip-features-" + Guid.NewGuid().ToString("N"));
        _clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(_clipsDir);
        _db = new DatabaseService(Path.Combine(_dir, "data"));
        _settings = new SettingsService(_db);
        _settings.Current.ClipFolders = new List<string> { _clipsDir };
        _settings.Current.ClipAutoLink = true;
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
        Name = "Feature Session",
        Mode = "Ranked",
        StartedAtUtc = startedUtc,
        EndedAtUtc = endedUtc,
        Status = "completed",
        ArchivePath = "",
        Notes = "",
        Game = "fortnite",
        Source = "manual"
    };

    private static MatchRecord NewMatch(string id, string sessionId, string label, string recordedUtc, int? durationSeconds) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = label,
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

    private static byte[] Box(string type, byte[] payload)
    {
        var output = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), (uint)output.Length);
        Encoding.ASCII.GetBytes(type, output.AsSpan(4, 4));
        payload.CopyTo(output.AsSpan(8));
        return output;
    }

    private static byte[] Mp4WithMetadata(DateTime recordedUtc, double durationSeconds, string uniqueText)
    {
        var epoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        uint created = (uint)Math.Max(0, (recordedUtc.ToUniversalTime() - epoch).TotalSeconds);
        var payload = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), created);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8, 4), created);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12, 4), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16, 4), (uint)Math.Round(durationSeconds * 1000));
        var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isom"));
        return ftyp.Concat(Box("moov", Box("mvhd", payload)))
            .Concat(Box("free", Encoding.UTF8.GetBytes(uniqueText))).ToArray();
    }

    private static void WriteReplayHeader(string path, DateTime recordedUtc, uint lengthMs)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.UTF8);
        bw.Write(0x1CA2E27Fu);
        bw.Write(4u);
        bw.Write(lengthMs);
        bw.Write(0u);
        bw.Write(0u);
        var name = Encoding.UTF8.GetBytes("TestReplay\0");
        bw.Write(name.Length);
        bw.Write(name);
        bw.Write(0u);
        bw.Write(recordedUtc.ToBinary());
        bw.Write(0u);
    }

    private static DateTime ParseUtc(string value) =>
        DateTime.Parse(value, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();

    private ClipRecord WriteClipFile(string name, string modifiedUtc, byte[]? bytes = null, string? subfolder = null)
    {
        var folder = string.IsNullOrWhiteSpace(subfolder) ? _clipsDir : Path.Combine(_clipsDir, subfolder);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        var when = ParseUtc(modifiedUtc);
        var content = bytes ?? Mp4WithMetadata(when, 60, name);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, when);
        _clips.ScanAndRefresh(autoLink: false);
        return _db.GetClips().Single(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Recheck_Cleans_Legacy_Auto_Link_But_Keeps_Exact_Auto_And_Manual_Links()
    {
        _db.InsertSession(NewSession("s1", "2027-02-01T10:00:00.0000000Z", "2027-02-01T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m1", "s1", "Game 1", "2027-02-01T10:30:00.0000000Z", 600));

        var autoClip = WriteClipFile("auto.mp4", "2027-02-01T10:32:00.0000000Z");
        var legacyClip = WriteClipFile("legacy.mp4", "2027-02-01T10:50:00.0000000Z");
        var manualClip = WriteClipFile("manual.mp4", "2027-02-01T10:12:00.0000000Z");

        _clips.ScanAndRefresh(autoLink: true);
        var linkedAuto = _clips.GetAllWithSuggestions().Single(c => c.Id == autoClip.Id);
        Assert.Equal("m1", linkedAuto.MatchId);
        Assert.Equal("auto", linkedAuto.LinkSource);

        // Simulate a v0.17 automatic link with no source stored.
        _db.UpdateClipLink(legacyClip.Id, "m1", "s1", null, false, null);
        // A manual link that does not overlap must survive the recheck.
        _clips.UpdateClip(manualClip.Id, "m1", false, "", "");
        var manual = _clips.GetAllWithSuggestions().Single(c => c.Id == manualClip.Id);
        Assert.Equal("manual", manual.LinkSource);

        var result = _clips.RecheckAutomaticLinks(includeLegacy: true);
        var saved = _clips.GetAllWithSuggestions().ToDictionary(c => c.Id);

        Assert.Equal("m1", saved[autoClip.Id].MatchId);
        Assert.Equal("auto", saved[autoClip.Id].LinkSource);
        Assert.False(saved[autoClip.Id].NeedsReview);

        Assert.Equal("m1", saved[manualClip.Id].MatchId);
        Assert.Equal("manual", saved[manualClip.Id].LinkSource);
        Assert.False(saved[manualClip.Id].NeedsReview);

        Assert.Null(saved[legacyClip.Id].MatchId);
        Assert.Null(saved[legacyClip.Id].SessionId);
        Assert.True(saved[legacyClip.Id].NeedsReview);
        Assert.False(string.IsNullOrWhiteSpace(saved[legacyClip.Id].ReviewReason));

        Assert.Equal(1, result.Kept);
        Assert.Equal(1, result.FlaggedForReview);
        Assert.Equal(1, result.ManualSkipped);
    }

    [Fact]
    public void File_Time_Clip_Waits_In_Review_And_Manual_Time_Enables_Exact_Link()
    {
        _db.InsertSession(NewSession("s2", "2027-02-02T10:00:00.0000000Z", "2027-02-02T11:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m2", "s2", "Game 1", "2027-02-02T10:30:00.0000000Z", 600));

        // No time in the video: only the file time is available.
        var weak = WriteClipFile("weak.mp4", "2027-02-02T10:35:00.0000000Z", Encoding.UTF8.GetBytes("not a video file"));

        _clips.ScanAndRefresh(autoLink: true);
        var saved = _clips.GetAllWithSuggestions().Single(c => c.Id == weak.Id);
        Assert.Equal("file", saved.TimeSource);
        Assert.Null(saved.MatchId);
        Assert.Null(saved.LinkSource);
        Assert.Equal("m2", saved.SuggestedMatchId);
        Assert.True(saved.NeedsReview);
        Assert.Contains("file time", saved.ReviewReason, StringComparison.OrdinalIgnoreCase);

        // The user sets the real clip time by hand. The clip now links by exact overlap.
        _clips.UpdateClipTime(weak.Id, "2027-02-02T10:35:00.0000000Z");
        saved = _clips.GetAllWithSuggestions().Single(c => c.Id == weak.Id);
        Assert.Equal("manual", saved.TimeSource);
        Assert.Equal("m2", saved.MatchId);
        Assert.Equal("auto", saved.LinkSource);
        Assert.False(saved.NeedsReview);

        // Clearing the manual override returns to file time and moves the automatic link to review.
        _clips.UpdateClipTime(weak.Id, null);
        saved = _clips.GetAllWithSuggestions().Single(c => c.Id == weak.Id);
        Assert.Equal("file", saved.TimeSource);
        Assert.Null(saved.MatchId);
        Assert.True(saved.NeedsReview);
    }

    [Fact]
    public void Replay_Timing_Check_Reports_Mismatch_And_Missing_Length_And_Header_Time_Can_Be_Applied()
    {
        var replayDir = Path.Combine(_dir, "replays");
        Directory.CreateDirectory(replayDir);

        // Mismatch: stored match time is 20 minutes later than the real replay header.
        var replay1 = Path.Combine(replayDir, "Game 01.replay");
        WriteReplayHeader(replay1, new DateTime(2027, 2, 3, 12, 0, 0, DateTimeKind.Utc), 600_000);
        _db.InsertSession(NewSession("s3", "2027-02-03T12:00:00.0000000Z", "2027-02-03T13:00:00.0000000Z"));
        var match1 = NewMatch("m3", "s3", "Game 1", "2027-02-03T12:20:00.0000000Z", 1500);
        match1.ArchivedFilePath = replay1;
        match1.OriginalFilePath = replay1;
        _db.InsertMatch(match1);

        // Missing length plus a time far outside the session.
        var replay2 = Path.Combine(replayDir, "Game 02.replay");
        WriteReplayHeader(replay2, new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc), 0);
        var match2 = NewMatch("m3b", "s3", "Game 2", "2026-01-01T08:00:00.0000000Z", null);
        match2.GameNumber = 2;
        match2.ArchivedFilePath = replay2;
        match2.OriginalFilePath = replay2;
        _db.InsertMatch(match2);

        // Trigger exact replay header refresh.
        _clips.GetAllWithSuggestions();

        var refreshed = _db.GetMatchById("m3")!;
        Assert.Equal(new DateTime(2027, 2, 3, 12, 0, 0, DateTimeKind.Utc), ParseUtc(refreshed.RecordedAtUtc));
        Assert.Equal(600, refreshed.DurationSeconds);
        Assert.True(refreshed.TimingMismatchSeconds is >= 1200);

        var timing = new ReplayTimingService(_db);
        var report = timing.Scan();
        Assert.Contains(report.Issues, i => i.Kind == "time_mismatch" && i.MatchId == "m3" && i.CanApplyHeader);
        Assert.Contains(report.Issues, i => i.Kind == "missing_length" && i.MatchId == "m3b");
        Assert.Contains(report.Issues, i => i.Kind == "far_from_session" && i.MatchId == "m3b");
        var row = report.Replays.Single(r => r.MatchId == "m3");
        Assert.Equal(600, row.HeaderDurationSeconds);
        Assert.False(string.IsNullOrWhiteSpace(row.HeaderStartUtc));

        Assert.True(timing.ApplyHeaderTiming("m3"));
        Assert.Null(_db.GetMatchById("m3")!.TimingMismatchSeconds);

        _db.SetMatchTimingMismatch("m3", 1800);
        Assert.True(timing.DismissWarning("m3"));
        Assert.Null(_db.GetMatchById("m3")!.TimingMismatchSeconds);
    }

    [Fact]
    public void Scan_Skips_Unchanged_Files_And_Reports_Progress()
    {
        var clip = WriteClipFile("scan-progress.mp4", "2027-02-04T10:00:00.0000000Z");
        var first = _clips.GetScanProgress();
        Assert.Equal("done", first.State);
        Assert.False(first.Running);
        Assert.Equal(1, first.Total);
        Assert.Equal(1, first.Done);
        Assert.Equal(1, first.Changed);
        Assert.Equal(0, first.Skipped);

        _clips.ScanAndRefresh(autoLink: false);
        var second = _clips.GetScanProgress();
        Assert.Equal(0, second.Changed);
        Assert.Equal(1, second.Skipped);
        Assert.Equal(0, second.Failed);

        // Touch the file so it is inspected again.
        var path = Path.Combine(_clipsDir, "scan-progress.mp4");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("changed content"));
        File.SetLastWriteTimeUtc(path, ParseUtc("2027-02-04T10:05:00.0000000Z"));
        var scanned = _clips.ScanAndRefresh(autoLink: false);
        var third = _clips.GetScanProgress();
        Assert.Equal(1, third.Changed);
        Assert.Equal(0, third.Skipped);
        Assert.Single(scanned);
        Assert.Equal(clip.Id, scanned[0].Id); // same path keeps the same ID

        var started = _clips.StartScanInBackground(false);
        Assert.True(started.Running);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_clips.GetScanProgress().Running && DateTime.UtcNow < deadline) Thread.Sleep(25);
        var finished = _clips.GetScanProgress();
        Assert.False(finished.Running);
        Assert.Equal("done", finished.State);
    }

    [Fact]
    public void Manual_Link_Candidates_Show_Overlap_And_Gap_With_Real_Replay_Times()
    {
        _db.InsertSession(NewSession("s5", "2027-02-05T10:00:00.0000000Z", "2027-02-05T12:00:00.0000000Z"));
        _db.InsertMatch(NewMatch("m5a", "s5", "Game 1", "2027-02-05T10:30:00.0000000Z", 600));
        _db.InsertMatch(NewMatch("m5b", "s5", "Game 2", "2027-02-05T11:00:00.0000000Z", 600));

        var when = new DateTime(2027, 2, 5, 10, 25, 0, DateTimeKind.Utc);
        var clip = WriteClipFile("candidate.mp4", when.ToString("O"),
            Mp4WithMetadata(when, 600, "candidate"));

        var candidates = _clips.GetClipLinkCandidates(clip.Id);
        Assert.Equal(2, candidates.Count);
        var first = candidates[0];
        Assert.Equal("m5a", first.TargetId);
        Assert.Equal("overlaps", first.Relation);
        Assert.True(first.OverlapSeconds >= 299 && first.OverlapSeconds <= 301);
        Assert.Null(first.GapSeconds);
        Assert.Equal(600, first.DurationSeconds);
        Assert.Equal("2027-02-05T10:30:00.0000000Z", first.StartUtc);
        Assert.Equal("2027-02-05T10:40:00.0000000Z", first.EndUtc);

        var second = candidates[1];
        Assert.Equal("m5b", second.TargetId);
        Assert.Equal("before", second.Relation);
        Assert.InRange(second.GapSeconds ?? -1, 1499, 1501);
    }

    [Fact]
    public void Duplicate_Video_Copies_Are_Grouped_And_Counted_Once()
    {
        var when = new DateTime(2027, 2, 6, 10, 30, 0, DateTimeKind.Utc);
        var bytes = Mp4WithMetadata(when, 60, "same-video");
        var a = WriteClipFile("copy-a.mp4", when.ToString("O"), bytes, "FolderA");
        var b = WriteClipFile("copy-b.mp4", when.ToString("O"), bytes, "FolderB");

        var raw = _db.GetClips();
        Assert.Equal(2, raw.Count);
        Assert.All(raw, c => Assert.False(string.IsNullOrWhiteSpace(c.ContentHash)));
        Assert.Equal(raw[0].ContentHash, raw[1].ContentHash);

        var visible = _clips.GetAllWithSuggestions();
        Assert.Single(visible);
        var primary = visible[0];
        Assert.Equal(1, primary.DuplicateCount);
        Assert.True(primary.Id == a.Id || primary.Id == b.Id);
        Assert.Null(primary.DuplicateOfClipId);

        var collapsed = ClipCollectionHelper.CollapseDuplicates(raw);
        Assert.Single(collapsed);
        Assert.Equal(1, collapsed[0].DuplicateCount);
    }
}
