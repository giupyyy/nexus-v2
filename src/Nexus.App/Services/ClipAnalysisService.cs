using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Nexus.App.Models;

namespace Nexus.App.Services;

public sealed class ClipAnalysisResult
{
    public bool Ok { get; set; }
    public double HighlightScore { get; set; }
    public double? PeakSeconds { get; set; }
    public double MotionScore { get; set; }
    public double LoudnessScore { get; set; }
    public List<string> Reasons { get; set; } = new();
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// Local-only highlight analysis: uses ffmpeg to measure audio loudness and scene/motion changes.
/// Nothing is sent over the network and input files are only read.
/// </summary>
public static class ClipAnalysisService
{
    private static readonly Regex PtsTimeRegex = new(@"pts_time:([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RmsRegex = new(@"RMS_level=(-?[0-9]+(?:\.[0-9]+)?|-inf|nan)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex DurationRegex = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VideoStreamRegex = new(@"Stream #\d+:\d+[^\r\n]*Video:", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AudioStreamRegex = new(@"Stream #\d+:\d+[^\r\n]*Audio:", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsFfmpegAvailable() => !string.IsNullOrWhiteSpace(ClipStudioService.FindFfmpeg());

    public static async Task<ClipAnalysisResult> AnalyzeAsync(string clipPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clipPath) || !File.Exists(clipPath))
            return Fail("Clip file not found.");
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg))
            return Fail("FFmpeg is not available. Local highlight analysis needs FFmpeg.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var audioRun = await RunFfmpegAsync(ffmpeg, new[]
            {
                "-hide_banner", "-nostats", "-i", clipPath, "-vn",
                "-af", "astats=metadata=1:reset=1,ametadata=print:key=lavfi.astats.Overall.RMS_level",
                "-f", "null", "-"
            }, timeout.Token).ConfigureAwait(false);

            var motionRun = await RunFfmpegAsync(ffmpeg, new[]
            {
                "-hide_banner", "-nostats", "-i", clipPath, "-an",
                "-vf", "select='gt(scene,0.2)',showinfo",
                "-f", "null", "-"
            }, timeout.Token).ConfigureAwait(false);

            if (timeout.IsCancellationRequested)
                return Fail(ct.IsCancellationRequested ? "Analysis cancelled." : "Analysis timed out.");

            var combinedError = audioRun.StdErr + "\n" + motionRun.StdErr;
            var hasAudio = AudioStreamRegex.IsMatch(combinedError);
            var hasVideo = VideoStreamRegex.IsMatch(combinedError);
            if (!hasAudio && !hasVideo)
                return Fail("Could not read the clip. It may be damaged or in an unsupported format.");

            double duration = ParseDuration(combinedError);
            if (duration <= 0)
            {
                // Duration can be missing in the header; use the last showinfo timestamp as a fallback.
                var pts = ParseSceneTimes(motionRun.StdErr);
                if (pts.Count > 0) duration = pts[^1];
            }

            double meanDb = -90, maxDb = -90;
            double? audioPeak = null;
            if (hasAudio)
                (meanDb, maxDb, audioPeak) = ParseAudioStats(audioRun.StdErr);

            var sceneTimes = ParseSceneTimes(motionRun.StdErr);
            var scenePeak = sceneTimes.Count > 0 ? sceneTimes[0] : (double?)null;

            return ComputeScores(hasAudio, meanDb, maxDb, audioPeak, sceneTimes.Count, scenePeak, duration);
        }
        catch (OperationCanceledException)
        {
            return Fail(ct.IsCancellationRequested ? "Analysis cancelled." : "Analysis timed out.");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Analyzes one clip and saves the result in the database when successful.</summary>
    public static async Task<ClipAnalysisResult> AnalyzeAndSaveAsync(DatabaseService db, ClipRecord clip, CancellationToken ct = default)
    {
        var result = await AnalyzeAsync(clip.FilePath, ct).ConfigureAwait(false);
        if (result.Ok)
        {
            db.SaveClipAnalysis(
                clip.Id,
                result.MotionScore,
                result.LoudnessScore,
                result.HighlightScore,
                result.PeakSeconds,
                result.Reasons);
        }
        return result;
    }

    /// <summary>
    /// Pure scoring helper. Loudness and motion are each mapped to 0..100 and combined into one
    /// highlight score. PeakSeconds is where the highlight is most likely to be.
    /// </summary>
    public static ClipAnalysisResult ComputeScores(
        bool hasAudio,
        double meanVolumeDb,
        double maxVolumeDb,
        double? audioPeakSeconds,
        int sceneChanges,
        double? scenePeakSeconds,
        double durationSeconds)
    {
        var duration = durationSeconds > 0 && double.IsFinite(durationSeconds) ? durationSeconds : 0;
        double loudness = 0;
        if (hasAudio)
        {
            var meanPart = Normalize(meanVolumeDb, -45, -8);
            var maxPart = Normalize(maxVolumeDb, -25, -1);
            loudness = Math.Clamp(0.6 * meanPart + 0.4 * maxPart, 0, 100);
        }

        var changes = Math.Max(0, sceneChanges);
        var motion = duration > 0
            ? Math.Clamp(changes / duration * 140.0, 0, 100)
            : Math.Clamp(changes * 25.0, 0, 100);

        var score = hasAudio
            ? Math.Clamp(0.55 * loudness + 0.45 * motion, 0, 100)
            : Math.Clamp(motion, 0, 100);

        double? peak = null;
        if (hasAudio && audioPeakSeconds.HasValue && double.IsFinite(audioPeakSeconds.Value))
            peak = Math.Max(0, audioPeakSeconds.Value);
        else if (scenePeakSeconds.HasValue && double.IsFinite(scenePeakSeconds.Value))
            peak = Math.Max(0, scenePeakSeconds.Value);
        else if (duration > 0)
            peak = duration / 2.0;
        if (peak.HasValue && duration > 0) peak = Math.Min(peak.Value, duration);

        var reasons = new List<string>();
        if (hasAudio)
        {
            if (loudness >= 70) reasons.Add("Loud moment");
            else if (loudness >= 40) reasons.Add("Audio peak");
        }
        if (motion >= 65) reasons.Add("Fast motion");
        else if (motion >= 25) reasons.Add("Scene changes");
        if (reasons.Count == 0) reasons.Add(hasAudio ? "Steady clip" : "Motion only");

        return new ClipAnalysisResult
        {
            Ok = true,
            HighlightScore = Math.Round(score, 2),
            PeakSeconds = peak.HasValue ? Math.Round(peak.Value, 2) : null,
            MotionScore = Math.Round(motion, 2),
            LoudnessScore = Math.Round(loudness, 2),
            Reasons = reasons,
            Message = "Analysis complete."
        };
    }

    private static double Normalize(double value, double min, double max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return 0;
        if (max <= min) return 0;
        return Math.Clamp((value - min) / (max - min) * 100.0, 0, 100);
    }

    private static (double MeanDb, double MaxDb, double? PeakSeconds) ParseAudioStats(string stderr)
    {
        double sum = 0;
        int count = 0;
        double max = -90;
        double? maxTime = null;
        double? currentTime = null;
        foreach (var rawLine in stderr.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var ptsMatch = PtsTimeRegex.Match(line);
            if (ptsMatch.Success)
            {
                if (double.TryParse(ptsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pts))
                    currentTime = pts;
            }
            var rmsMatch = RmsRegex.Match(line);
            if (!rmsMatch.Success) continue;
            double db;
            var value = rmsMatch.Groups[1].Value;
            if (value.Equals("-inf", StringComparison.OrdinalIgnoreCase) || value.Equals("nan", StringComparison.OrdinalIgnoreCase))
                db = -90;
            else if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out db))
                continue;
            // The first astats frame reports a startup artifact; clamp very low values.
            db = Math.Clamp(db, -90, 0);
            sum += db;
            count++;
            if (db > max)
            {
                max = db;
                maxTime = currentTime;
            }
        }
        if (count == 0) return (-90, -90, null);
        return (sum / count, max, maxTime);
    }

    private static List<double> ParseSceneTimes(string stderr)
    {
        var times = new List<double>();
        foreach (var rawLine in stderr.Split('\n'))
        {
            if (rawLine.IndexOf("Parsed_showinfo", StringComparison.OrdinalIgnoreCase) < 0) continue;
            var match = PtsTimeRegex.Match(rawLine);
            if (!match.Success) continue;
            if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && double.IsFinite(t) && t >= 0)
                times.Add(t);
        }
        times.Sort();
        return times;
    }

    private static double ParseDuration(string stderr)
    {
        var match = DurationRegex.Match(stderr);
        if (!match.Success) return 0;
        if (!int.TryParse(match.Groups[1].Value, out var h)) return 0;
        if (!int.TryParse(match.Groups[2].Value, out var m)) return 0;
        if (!double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) return 0;
        return h * 3600 + m * 60 + s;
    }

    private static async Task<(int ExitCode, string StdErr)> RunFfmpegAsync(
        string ffmpeg, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start FFmpeg.");
        var errTask = process.StandardError.ReadToEndAsync();
        var outTask = process.StandardOutput.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            throw;
        }
        var stderr = await CompleteReadAsync(errTask).ConfigureAwait(false);
        _ = await CompleteReadAsync(outTask).ConfigureAwait(false);
        return (process.ExitCode, stderr);
    }

    private static async Task<string> CompleteReadAsync(Task<string> task)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static ClipAnalysisResult Fail(string message) => new()
    {
        Ok = false,
        Message = message,
        Reasons = new List<string>()
    };
}
