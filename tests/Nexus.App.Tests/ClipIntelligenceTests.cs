using System.Diagnostics;
using System.IO;
using Nexus.App.Models;
using Nexus.App.Services;
using Nexus.App.Services.Tracking;
using Xunit;

namespace Nexus.App.Tests;

public class ClipIntelligenceTests : IDisposable
{
    private readonly string _dir;
    private readonly string _clipsDir;
    private readonly DatabaseService _db;
    private readonly SettingsService _settings;
    private readonly ClipLibraryService _clips;

    public ClipIntelligenceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clip-intel-" + Guid.NewGuid().ToString("N"));
        _clipsDir = Path.Combine(_dir, "clips");
        Directory.CreateDirectory(_clipsDir);
        _db = new DatabaseService(Path.Combine(_dir, "data"));
        _settings = new SettingsService(_db);
        _settings.Current.ClipFolders = new List<string> { _clipsDir };
        _settings.Save(_settings.Current);
        _clips = new ClipLibraryService(_db, _settings);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static SessionRecord Session(string id, string game) => new()
    {
        Id = id,
        Name = id + " session",
        Mode = "Ranked",
        StartedAtUtc = "2027-01-01T10:00:00.0000000Z",
        EndedAtUtc = "2027-01-01T11:00:00.0000000Z",
        Status = "completed",
        ArchivePath = string.Empty,
        Notes = string.Empty,
        Game = game,
        Source = "manual"
    };

    private static MatchRecord Match(string id, string sessionId, int? placement, int? elims, int? deaths, int? assists) => new()
    {
        Id = id,
        SessionId = sessionId,
        GameNumber = 1,
        Label = "Game 1",
        OriginalFileName = "replay.replay",
        OriginalFilePath = @"C:\missing\replay.replay",
        ArchivedFilePath = string.Empty,
        FileHash = "hash-" + id,
        FileSizeBytes = 100,
        RecordedAtUtc = "2027-01-01T10:15:00.0000000Z",
        DurationSeconds = 600,
        Mode = "Ranked",
        Placement = placement,
        Eliminations = elims,
        Deaths = deaths,
        Assists = assists,
        CreatedAtUtc = "2027-01-01T10:15:00.0000000Z"
    };

    private ClipRecord AddClip(string id, string fileName, string? matchId = null, string? trackedId = null)
    {
        var path = Path.Combine(_clipsDir, fileName);
        if (!File.Exists(path)) File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
        var clip = new ClipRecord
        {
            Id = id,
            FileName = fileName,
            FilePath = path,
            FolderGroup = "clips",
            SourceRoot = _clipsDir,
            FileSizeBytes = 4,
            CreatedAtUtc = "2027-01-01T10:20:00.0000000Z",
            ModifiedAtUtc = "2027-01-01T10:20:00.0000000Z",
            MatchId = matchId,
            TrackedMatchId = trackedId
        };
        _db.UpsertClip(clip);
        return clip;
    }

    [Fact]
    public void Smart_Title_And_Tags_Fill_From_Linked_Match_And_Do_Not_Overwrite_User_Data()
    {
        _db.InsertSession(Session("sFort", "fortnite"));
        _db.InsertMatch(Match("mWin", "sFort", placement: 1, elims: 14, deaths: null, assists: null));

        var archivedClip = AddClip("c1", "win.mp4");
        _clips.UpdateClip(archivedClip.Id, "mWin", false, string.Empty, string.Empty);

        var stored = _db.GetClips().Single(c => c.Id == archivedClip.Id);
        Assert.Equal("Fortnite · Win · 14 elims", stored.Title);
        Assert.Equal("fortnite, win, 14-elims", stored.Tags);

        var listed = _clips.GetAllWithSuggestions().Single(c => c.Id == archivedClip.Id);
        Assert.Equal("Fortnite · Win · 14 elims", listed.SuggestedTitle);
        Assert.Equal("fortnite, win, 14-elims", listed.SuggestedTags);

        // The smart title is shown and searchable in the normal clip search.
        var titleSearch = new GlobalSearchService(_db).Query(new SearchRequest { Query = "14 elims" });
        var searchHit = Assert.Single(titleSearch.Clips, c => c.Id == archivedClip.Id);
        Assert.Equal("Fortnite · Win · 14 elims", searchHit.Title);

        // User edits must never be replaced by smart metadata.
        _clips.SetClipTitle(archivedClip.Id, "My best play");
        _clips.UpdateClip(archivedClip.Id, "mWin", true, "clutch", "keep this note");
        stored = _db.GetClips().Single(c => c.Id == archivedClip.Id);
        Assert.Equal("My best play", stored.Title);
        Assert.Equal("clutch", stored.Tags);
        Assert.True(stored.IsFavorite);
        Assert.Equal("keep this note", stored.Notes);
        Assert.Equal(0, _clips.RefreshSmartTitles());

        // Tracked match (Valorant K/D/A).
        _db.InsertSession(Session("sVal", "valorant"));
        var repo = new TrackingRepository(_db);
        repo.InsertTrackedMatch(new TrackedMatch
        {
            Id = "tmVal",
            Game = "valorant",
            ExternalId = "ext-val-1",
            SessionId = "sVal",
            Mode = "Competitive",
            Map = "Ascent",
            Kills = 18,
            Deaths = 12,
            Assists = 4,
            Win = true,
            StartedAtUtc = "2027-01-01T10:05:00.0000000Z",
            Label = "Valorant Win",
            CreatedAtUtc = "2027-01-01T10:05:00.0000000Z"
        });
        var trackedClip = AddClip("c2", "val.mp4");
        _clips.UpdateClip(trackedClip.Id, "tmVal", false, string.Empty, string.Empty);
        var trackedStored = _db.GetClips().Single(c => c.Id == trackedClip.Id);
        Assert.Equal("Valorant · Win · 18/12/4", trackedStored.Title);
        Assert.Equal("valorant, win, 18-12-4", trackedStored.Tags);
    }

    [Fact]
    public async Task Sidecar_Text_Is_Indexed_Searched_And_Manual_Transcript_Works()
    {
        var clip = AddClip("ctext", "clutch-play.mp4");
        File.WriteAllText(Path.Combine(_clipsDir, "clutch-play.srt"), """
            1
            00:00:01,000 --> 00:00:03,000
            <i>That was a clutch double kill.</i>

            2
            00:00:04,000 --> 00:00:06,000
            Rotate to the next zone.
            """);

        var rebuild = await ClipTextIndexService.RebuildAsync(_db, _db.GetClips(), includeWhisper: false, force: true);
        Assert.True(rebuild.Ok);
        Assert.Equal(1, rebuild.Indexed);
        Assert.False(rebuild.WhisperAvailable);

        var entries = _db.GetClipTextEntries(clip.Id);
        var sidecar = entries.Single(e => e.Source == "sidecar");
        Assert.Contains("clutch double kill", sidecar.Text);
        Assert.DoesNotContain("-->", sidecar.Text);
        Assert.DoesNotContain("00:00", sidecar.Text);

        var matches = ClipTextIndexService.SearchText(_db, "clutch", 10);
        var hit = Assert.Single(matches);
        Assert.Equal(clip.Id, hit.ClipId);
        Assert.Equal("clutch-play.mp4", hit.FileName);
        Assert.Equal("sidecar", hit.Source);
        Assert.Contains("clutch", hit.Snippet);

        var search = new GlobalSearchService(_db);
        var withoutText = search.Query(new SearchRequest { Query = "clutch", SearchClipText = false });
        Assert.Empty(withoutText.ClipTextMatches);
        Assert.Equal(0, withoutText.Counts.ClipText);

        var withText = search.Query(new SearchRequest { Query = "clutch", SearchClipText = true });
        var textHit = Assert.Single(withText.ClipTextMatches);
        Assert.Equal(clip.Id, textHit.ClipId);
        Assert.Equal(1, withText.Counts.ClipText);
        Assert.Contains("clutch", textHit.Snippet);
        Assert.True(withText.Filters.SearchClipText);

        // Manual transcript adds another searchable source and is returned by GetTranscript.
        ClipTextIndexService.SetManualTranscript(_db, clip.Id, "manual note about a dragon rush");
        Assert.True(_db.GetClips().Single(c => c.Id == clip.Id).HasTranscript);
        var transcript = ClipTextIndexService.GetTranscript(_db, clip.Id);
        Assert.Contains("clutch double kill", transcript);
        Assert.Contains("dragon rush", transcript);
        var manualMatches = ClipTextIndexService.SearchText(_db, "dragon", 10);
        var manualHit = Assert.Single(manualMatches);
        Assert.Equal("manual", manualHit.Source);
        Assert.Contains("dragon", manualHit.Snippet);

        ClipTextIndexService.SetManualTranscript(_db, clip.Id, string.Empty);
        Assert.Empty(ClipTextIndexService.SearchText(_db, "dragon", 10));
        Assert.DoesNotContain("dragon", ClipTextIndexService.GetTranscript(_db, clip.Id));
    }

    [Fact]
    public void Subtitle_Parser_Handles_Vtt_Headers_And_Tags()
    {
        var text = ClipTextIndexService.StripSidecar("""
            WEBVTT

            00:00.000 --> 00:02.000
            <v Player>Nice shot</v>
            """, ".vtt");
        Assert.Equal("Nice shot", text);
    }

    [Fact]
    public void ComputeScores_Stays_In_Bounds_And_Picks_Highlight_Peak()
    {
        var loud = ClipAnalysisService.ComputeScores(true, -8, -1, 7.5, 3, 7.2, 12);
        Assert.True(loud.Ok);
        Assert.InRange(loud.HighlightScore, 0, 100);
        Assert.True(loud.HighlightScore > 50);
        Assert.Equal(7.5, loud.PeakSeconds);
        Assert.InRange(loud.MotionScore, 0, 100);
        Assert.InRange(loud.LoudnessScore, 0, 100);
        Assert.Contains(loud.Reasons, r => r.Contains("Loud"));

        var quiet = ClipAnalysisService.ComputeScores(true, -85, -85, null, 0, null, 30);
        Assert.InRange(quiet.HighlightScore, 0, 100);
        Assert.True(loud.HighlightScore > quiet.HighlightScore);

        var motionOnly = ClipAnalysisService.ComputeScores(false, 0, 0, null, 4, 2.0, 4);
        Assert.True(motionOnly.Ok);
        Assert.Equal(0, motionOnly.LoudnessScore);
        Assert.True(motionOnly.MotionScore > 0);
        Assert.Equal(2.0, motionOnly.PeakSeconds);
        Assert.Contains("Fast motion", motionOnly.Reasons);
    }

    [Fact]
    public async Task AnalyzeAsync_With_Ffmpeg_Returns_Highlight_And_Saves_To_Database()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clipPath = Path.Combine(_clipsDir, "analysis-sample.mp4");
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", "color=c=red:s=160x90:d=2",
            "-f", "lavfi", "-i", "color=c=blue:s=160x90:d=2",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
            "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]",
            "-map", "[v]", "-map", "2:a", "-shortest",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-y", clipPath
        }) psi.ArgumentList.Add(arg);
        using (var process = Process.Start(psi))
        {
            Assert.NotNull(process);
            process!.WaitForExit(30000);
            Assert.Equal(0, process.ExitCode);
        }

        var clip = AddClip("canalyze", "analysis-sample.mp4");
        var result = await ClipAnalysisService.AnalyzeAsync(clipPath);
        Assert.True(result.Ok, result.Message);
        Assert.InRange(result.HighlightScore, 0, 100);
        Assert.True(result.HighlightScore > 0);
        Assert.InRange(result.MotionScore, 0, 100);
        Assert.InRange(result.LoudnessScore, 0, 100);
        Assert.NotNull(result.PeakSeconds);
        Assert.InRange(result.PeakSeconds!.Value, 0, 5);
        Assert.NotEmpty(result.Reasons);

        var saved = _clips.AnalyzeClip(clip.Id);
        Assert.True(saved.Ok, saved.Message);
        var listed = _clips.GetClipById(clip.Id);
        Assert.NotNull(listed);
        Assert.Equal(saved.HighlightScore, listed!.HighlightScore, 2);
        Assert.Equal(saved.HighlightPeakSecondsForTest(), listed.HighlightPeakSeconds ?? 0, 2);
        Assert.NotEmpty(listed.HighlightReasons);
    }
}

internal static class ClipAnalysisResultTestExtensions
{
    public static double HighlightPeakSecondsForTest(this ClipAnalysisResult result) => result.PeakSeconds ?? 0;
}
