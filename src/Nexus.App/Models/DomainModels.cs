using System.Text.Json.Serialization;

namespace Nexus.App.Models;

public sealed class AppSettings
{
    public string ReplaySourceFolder { get; set; } = string.Empty;
    public string ArchiveFolder { get; set; } = string.Empty;
    // Empty = default folder inside the NEXUS data directory (backups).
    public string BackupFolder { get; set; } = string.Empty;
    // Automatically copy new finished replays from the replay folder into NEXUS.
    public bool AutoImportReplays { get; set; }
    // Separate folder for replay copies. Empty = Documents\Nexus Replays.
    public string ReplayMirrorFolder { get; set; } = string.Empty;
    public bool ReplayMirrorAutoSync { get; set; } = true;
    // Quiet background check that warns when archived replay files disappear.
    public bool ArchiveGuardEnabled { get; set; } = true;
    public List<string> ClipFolders { get; set; } = new();
    // Chosen cover clip per clip folder name (folder name -> clip id). Empty = newest clip.
    public Dictionary<string, string> ClipFolderCovers { get; set; } = new();
    public bool ClipsEnabled { get; set; }
    public bool ClipAutoLink { get; set; } = true;
    // Watch clip folders and index new files automatically.
    public bool ClipFolderWatchEnabled { get; set; } = true;
    // Local sound/motion analysis for Auto Highlights. Files never leave this PC.
    public bool ClipLocalAnalysisEnabled { get; set; } = false;
    // Search words from clip transcripts and sidecar text files. Local-only and opt-in.
    public bool ClipTextSearchEnabled { get; set; } = false;
    public int ClipAutoMatchWindowMinutes { get; set; } = 15;
    public bool MinimizeToTray { get; set; }
    public bool CloseToTray { get; set; } = true;
    // Last normal window position and size (0 = use the default centered 1440x900 window).
    public double WindowLeft { get; set; }
    public double WindowTop { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    // Show the themed "Minimize to tray / Quit NEXUS" dialog when the window is closed.
    public bool ClosePromptEnabled { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool NotifyOnMatchSaved { get; set; } = true;
    public bool ConfirmStopSession { get; set; } = true;
    public string DefaultGameMode { get; set; } = "Standard";
    // When true, enabled games are detected and recorded without a session (NEXUS starts/ends sessions by itself).
    // When false (default), NEXUS records only while a session is open.
    public bool TrackAllGamesWhenEnabled { get; set; }
    // True after the first-run tour has been completed or dismissed once.
    public bool TourCompleted { get; set; }
    // Check GitHub for a newer version when NEXUS opens and show the update window.
    public bool AutoUpdateCheck { get; set; } = true;
    // Release version the user chose to skip in the update window (empty = none).
    public string SkippedUpdateVersion { get; set; } = string.Empty;
    // One-time exact recheck of links made by older versions. False = not run yet.
    public bool ClipExactLinkRecheckDone { get; set; }
}

public sealed class ProfileInfo
{
    // Simple profile: a name and a picture. Older saved profiles still load because unknown JSON fields are ignored.
    public string DisplayName { get; set; } = string.Empty;
    // Small embedded picture (data URL). Keeps the profile portable and safe for exports.
    public string AvatarDataUrl { get; set; } = string.Empty;

    public static ProfileInfo CreateDefault() => new();
}

public sealed class WidgetLayout
{
    public string Id { get; set; } = string.Empty;
    public bool Visible { get; set; } = true;
    public int Span { get; set; } = 1; // 1 = half, 2 = full
    public int Order { get; set; }
}

public sealed class CustomizationSettings
{
    public string Preset { get; set; } = "obsidian";
    public string AccentColor { get; set; } = "#C8F135";
    public string Accent2Color { get; set; } = "#22D3EE";
    public string BackgroundColor { get; set; } = "#090B0E";
    public string CardColor { get; set; } = "#12171F";
    public string FontPairing { get; set; } = "modern"; // modern | tactical | technical
    public string BackgroundPattern { get; set; } = "aurora"; // aurora | none | grid | dots | diagonal
    public bool Glow { get; set; }
    public double FontScale { get; set; } = 1.0;
    public string Density { get; set; } = "comfortable"; // compact | comfortable | spacious
    public int CornerRadius { get; set; } = 11;
    public int Transparency { get; set; } = 0; // 0..35 percent card translucency
    public bool Animations { get; set; } = true;
    // Per-effect animation toggles. All default on; master Animations still disables everything.
    public bool AnimTransitions { get; set; } = true;
    public bool AnimHover { get; set; } = true;
    public bool AnimPulse { get; set; } = true;
    public bool AnimBackground { get; set; } = true;
    public bool PauseWhenUnfocused { get; set; } = true;
    // Version 3 = multi-game dashboard defaults with the Career widget. Older layouts reset once to the new defaults.
    public int DashboardVersion { get; set; } = 3;
    public string BackgroundImagePath { get; set; } = string.Empty;
    public int BackgroundDim { get; set; } = 55; // 0..90 percent
    public int BackgroundBlur { get; set; } = 0; // 0..24 px
    public bool AdaptiveBackground { get; set; } = true; // accent + surface colors follow the background image
    public List<WidgetLayout> DashboardWidgets { get; set; } = new();
    [JsonIgnore]
    public string BackgroundImageUrl { get; set; } = string.Empty;

    // Default dashboard: multi-game tracker first. Extra widgets (sessions, tournaments,
    // archive insights, clips) stay available in Customization but are hidden by default.
    public static readonly (string Id, int Span, bool Visible)[] DefaultWidgets =
    {
        ("hero", 2, true),
        ("games", 2, true),
        ("career", 2, true),
        ("recentMatches", 2, true),
        ("telemetry", 1, true),
        ("trackingStatus", 1, true),
        ("recentSessions", 1, false),
        ("tournaments", 1, false),
        ("insights", 2, false),
        ("recentClips", 1, false)
    };

    public static CustomizationSettings CreateDefault()
    {
        return new CustomizationSettings
        {
            Preset = "obsidian",
            AccentColor = "#C8F135",
            Accent2Color = "#22D3EE",
            BackgroundColor = "#090B0E",
            CardColor = "#12171F",
            FontPairing = "modern",
            BackgroundPattern = "aurora",
            Glow = false,
            FontScale = 1.0,
            Density = "comfortable",
            CornerRadius = 11,
            Transparency = 0,
            Animations = true,
            BackgroundImagePath = string.Empty,
            BackgroundDim = 55,
            BackgroundBlur = 0,
            AdaptiveBackground = true,
            DashboardWidgets = DefaultWidgets.Select((w, i) => new WidgetLayout
            {
                Id = w.Id,
                Span = w.Span,
                Visible = w.Visible,
                Order = i
            }).ToList()
        };
    }
}

public sealed class ReplayHeaderInfo
{
    public bool IsValid { get; set; }
    public uint FileVersion { get; set; }
    public uint LengthInMs { get; set; }
    public uint NetworkVersion { get; set; }
    public uint Changelist { get; set; }
    public string FriendlyName { get; set; } = string.Empty;
    public bool IsLive { get; set; }
    public DateTime? RecordedAtUtc { get; set; }
    public bool IsCompressed { get; set; }
    public bool IsEncrypted { get; set; }
    public string? Error { get; set; }
}

public sealed class SessionRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string? TournamentId { get; set; }
    public string? TournamentName { get; set; }
    public string StartedAtUtc { get; set; } = string.Empty;
    public string? EndedAtUtc { get; set; }
    public string Status { get; set; } = "active"; // active | completed
    public string ArchivePath { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string Game { get; set; } = string.Empty;
    public string Source { get; set; } = "manual"; // manual | auto
    public int MatchCount { get; set; }
    public int TotalElims { get; set; }
    public int Wins { get; set; }
    public double TotalPoints { get; set; }
    // Filled after archive cleanup; not stored in the database.
    public int RenamedReplayCount { get; set; }
}

public sealed class MatchRecord
{
    public string Id { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string? SessionName { get; set; }
    public string? TournamentId { get; set; }
    public string? TournamentName { get; set; }
    public int GameNumber { get; set; }
    public string Label { get; set; } = string.Empty; // Game 1, Game 2, ...
    public string OriginalFileName { get; set; } = string.Empty;
    public string OriginalFilePath { get; set; } = string.Empty;
    public string ArchivedFilePath { get; set; } = string.Empty;
    public string FileHash { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string RecordedAtUtc { get; set; } = string.Empty;
    public int? DurationSeconds { get; set; }
    public uint? Changelist { get; set; }
    public bool IsEncrypted { get; set; }
    public bool StatsComplete { get; set; }
    public string Mode { get; set; } = string.Empty;
    public int? Placement { get; set; }
    public int? Eliminations { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public int? DamageDealt { get; set; }
    public int? DamageTaken { get; set; }
    public string DropSpot { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public double ComputedPoints { get; set; }
    public int ClipCount { get; set; }
    public int? TimingMismatchSeconds { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
}

public sealed class ClipLinkCandidate
{
    public string TargetId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty; // match | tracked
    public string Label { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string SessionName { get; set; } = string.Empty;
    public string StartUtc { get; set; } = string.Empty;
    public string EndUtc { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public int OverlapSeconds { get; set; }
    public int? GapSeconds { get; set; }
    public string Relation { get; set; } = string.Empty; // overlaps | before | after | no-time
    public bool IsCurrent { get; set; }
}

public sealed class MatchTimingRow
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public string SessionName { get; set; } = string.Empty;
    public string ArchivedFilePath { get; set; } = string.Empty;
    public string OriginalFilePath { get; set; } = string.Empty;
    public string RecordedAtUtc { get; set; } = string.Empty;
    public int? DurationSeconds { get; set; }
    public int? TimingMismatchSeconds { get; set; }
}

public sealed class ClipRecord
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FolderGroup { get; set; } = string.Empty;
    public string SourceRoot { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string ModifiedAtUtc { get; set; } = string.Empty;
    // Real clip start and length read from the video container when available. Null means unknown.
    public string? RecordedAtUtc { get; set; }
    public int? DurationSeconds { get; set; }
    // Time source: video, manual, or file (no time in the video and no manual override).
    public string TimeSource { get; set; } = "file";
    public string? RecordedTimeSource { get; set; }
    // Content hash used to group the same video in multiple folders.
    public string? ContentHash { get; set; }
    public string? InspectedUtc { get; set; }
    // Link origin: auto, manual, or legacy (an older link with no stored source).
    public string? LinkSource { get; set; }
    public bool NeedsReview { get; set; }
    public string? ReviewReason { get; set; }
    public string? DuplicateOfClipId { get; set; }
    public int DuplicateCount { get; set; }
    public string? MatchId { get; set; }
    public string? MatchLabel { get; set; }
    public string? SessionId { get; set; }
    public string? SessionName { get; set; }
    public string? TrackedMatchId { get; set; }
    public string? TrackedMatchLabel { get; set; }
    public string? SuggestedMatchId { get; set; }
    public string? SuggestedMatchLabel { get; set; }
    public string? SuggestedTrackedMatchId { get; set; }
    public string? SuggestedSessionId { get; set; }
    public string? SuggestedSessionName { get; set; }
    public bool LinkExcluded { get; set; }
    public bool IsFavorite { get; set; }
    public string Tags { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    // User title or automatic smart title from the linked match.
    public string Title { get; set; } = string.Empty;
    public string SuggestedTitle { get; set; } = string.Empty;
    public string SuggestedTags { get; set; } = string.Empty;
    // Local sound/motion highlight analysis (0..100).
    public double HighlightScore { get; set; }
    public double? HighlightPeakSeconds { get; set; }
    public List<string> HighlightReasons { get; set; } = new();
    public bool HasTranscript { get; set; }
    public string MediaUrl { get; set; } = string.Empty;
}

public sealed class ClipDuplicateGroup
{
    public string ContentHash { get; set; } = string.Empty;
    public string PrimaryClipId { get; set; } = string.Empty;
    public List<ClipRecord> Copies { get; set; } = new();
}

public sealed class PlacementPointRule
{
    public int Placement { get; set; }
    public double Points { get; set; }
}

public sealed class TournamentScoringConfig
{
    public double PointsPerElimination { get; set; } = 2.0;
    public double? MaxEliminationPoints { get; set; }
    public int MaxGames { get; set; } = 10;
    public List<PlacementPointRule> PlacementThresholds { get; set; } = new();
}

public sealed class TournamentRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Format { get; set; } = "Custom";
    public string Region { get; set; } = string.Empty;
    public string EventDate { get; set; } = string.Empty;
    public string Status { get; set; } = "upcoming"; // upcoming | active | completed
    public string Notes { get; set; } = string.Empty;
    public TournamentScoringConfig Scoring { get; set; } = new();
    public string CreatedAtUtc { get; set; } = string.Empty;
    public int SessionCount { get; set; }
    public int MatchCount { get; set; }
    public double TotalPoints { get; set; }
    public int TotalElims { get; set; }
    public int Wins { get; set; }
    public double? AvgPlacement { get; set; }
    public double? AvgPoints { get; set; }
}

public sealed class DiskDriveSnapshot
{
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public double UsedPercent { get; set; }
}

public sealed class SystemHardwareInfo
{
    public string CpuName { get; set; } = "Unknown CPU";
    public int CpuCores { get; set; }
    public int CpuThreads { get; set; }
    public string GpuName { get; set; } = "Unknown GPU";
    public long? GpuVramBytes { get; set; }
    public long TotalRamBytes { get; set; }
    public string OsVersion { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
}

public sealed class SystemSnapshot
{
    public string TimestampUtc { get; set; } = string.Empty;
    public double? CpuPercent { get; set; }
    public double RamPercent { get; set; }
    public long RamUsedBytes { get; set; }
    public long RamTotalBytes { get; set; }
    public double? GpuPercent { get; set; }
    public double? CpuTempC { get; set; }
    public double? GpuTempC { get; set; }
    public double NetDownKbps { get; set; }
    public double NetUpKbps { get; set; }
    public double? DiskReadKbps { get; set; }
    public double? DiskWriteKbps { get; set; }
    public long UptimeSeconds { get; set; }
    public List<DiskDriveSnapshot> Drives { get; set; } = new();
    public SystemHardwareInfo Hardware { get; set; } = new();
    // NEXUS's own memory use (main process + its WebView2 child processes).
    public long NexusWorkingSetBytes { get; set; }
    public long NexusPrivateBytes { get; set; }
    public long NexusWebViewBytes { get; set; }
    public int NexusWebViewProcessCount { get; set; }
    public long NexusTotalBytes { get; set; }
}

public sealed class CandidateReplayFile
{
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string RecordedAtUtc { get; set; } = string.Empty;
    public int? DurationSeconds { get; set; }
    public bool IsEncrypted { get; set; }
    public bool IsLive { get; set; }
    public uint? Changelist { get; set; }
    public string FriendlyName { get; set; } = string.Empty;
    public bool AlreadyArchived { get; set; }
}

public sealed class WatcherStatus
{
    public bool IsWatching { get; set; }
    public string SourceFolder { get; set; } = string.Empty;
    public bool SourceFolderExists { get; set; }
    public int SourceReplayCount { get; set; }
    public string? LastArchivedLabel { get; set; }
    public string? LastArchivedAtUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class DashboardSummary
{
    public SessionRecord? ActiveSession { get; set; }
    public WatcherStatus Watcher { get; set; } = new();
    public int TotalSessions { get; set; }
    public int TotalMatches { get; set; }
    public int TotalClips { get; set; }
    public int TotalTournaments { get; set; }
    public int MatchesMissingStats { get; set; }
    public List<SessionRecord> RecentSessions { get; set; } = new();
    public List<MatchRecord> RecentMatches { get; set; } = new();
    public List<ClipRecord> RecentClips { get; set; } = new();
    public TournamentRecord? ActiveTournament { get; set; }
    public bool ClipsEnabled { get; set; }
    public bool DemosFolderFound { get; set; }
    public bool ClipsFolderFound { get; set; }
    public TrackingOverview? Tracking { get; set; }
}
