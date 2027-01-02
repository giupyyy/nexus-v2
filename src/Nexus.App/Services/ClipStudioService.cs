using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.App.Services;

public sealed class StudioExportResult
{
    public bool Ok { get; set; }
    public string Path { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool HasVideo { get; set; }
    public bool HasAudio { get; set; }
    public double DurationSeconds { get; set; }
}

/// <summary>One clip in a montage/recap, optionally trimmed to a short range.</summary>
public sealed class MontageClipSpec
{
    public string FilePath { get; set; } = string.Empty;
    public double? StartSeconds { get; set; }
    public double? EndSeconds { get; set; }
}

/// <summary>Output options for social-ready exports.</summary>
public sealed class StudioVideoOptions
{
    public string Aspect { get; set; } = "landscape";
    public string Resolution { get; set; } = "720p";
    public double? TargetSizeMb { get; set; }
    public bool HideMetadata { get; set; }
    public bool BurnTitle { get; set; }
    public string Title { get; set; } = string.Empty;
}

/// <summary>
/// Local clip studio exports: montage, trim and recap video. All media work runs
/// in ffmpeg; input clips are only read and output goes to the chosen path.
/// </summary>
public static class ClipStudioService
{
    private const int Fps = 30;
    private static readonly TimeSpan ExportTimeout = TimeSpan.FromMinutes(30);

    public static bool IsFfmpegAvailable() => !string.IsNullOrWhiteSpace(FindFfmpeg());

    public static string FindFfmpeg()
    {
        try
        {
            var fromEnv = (Environment.GetEnvironmentVariable("NEXUS_FFMPEG") ?? string.Empty).Trim().Trim('"');
            if (IsExecutable(fromEnv)) return Path.GetFullPath(fromEnv);

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
                Path.Combine(profile, "scoop", "shims", "ffmpeg.exe"),
                Path.Combine("C:\\ProgramData", "chocolatey", "bin", "ffmpeg.exe")
            };
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                candidates.Add(Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe"));
                candidates.Add(Path.Combine(programFiles, "ffmpeg", "ffmpeg.exe"));
            }
            if (!string.IsNullOrWhiteSpace(programFilesX86))
                candidates.Add(Path.Combine(programFilesX86, "ffmpeg", "bin", "ffmpeg.exe"));

            foreach (var candidate in candidates)
                if (IsExecutable(candidate)) return Path.GetFullPath(candidate);

            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var rawDir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    var exe = Path.Combine(dir, "ffmpeg.exe");
                    if (IsExecutable(exe)) return Path.GetFullPath(exe);
                }
                catch { }
            }
        }
        catch { }
        return string.Empty;
    }

    private static bool IsExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return File.Exists(path); } catch { return false; }
    }

    // ---------- Public exports ----------

    public static Task<StudioExportResult> ExportMontageAsync(
        IReadOnlyList<string> clipPaths,
        string outputPath,
        string title = "",
        bool addTitleCard = true,
        CancellationToken ct = default)
    {
        var specs = clipPaths?.Select(p => new MontageClipSpec { FilePath = p }).ToList() ?? new List<MontageClipSpec>();
        return ExportMontageAsync(specs, outputPath, title, addTitleCard, options: null, lines: null, progress: null, ct);
    }

    public static async Task<StudioExportResult> ExportMontageAsync(
        IReadOnlyList<MontageClipSpec> clips,
        string outputPath,
        string title = "",
        bool addTitleCard = true,
        StudioVideoOptions? options = null,
        IReadOnlyList<string>? lines = null,
        Action<int, string>? progress = null,
        CancellationToken ct = default)
    {
        var ffmpeg = FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return MissingFfmpeg();
        if (clips == null || clips.Count == 0) return Fail("Choose at least one clip for the montage.");
        if (string.IsNullOrWhiteSpace(outputPath)) return Fail("Choose where to save the montage.");
        foreach (var spec in clips)
        {
            var path = NormalizeInput(spec?.FilePath);
            if (path.Length == 0 || !File.Exists(path))
                return Fail($"Clip not found: {SafeName(spec?.FilePath)}");
            var rangeError = ValidateRange(spec!.StartSeconds, spec.EndSeconds);
            if (rangeError != null) return Fail(rangeError);
            spec.FilePath = path;
        }
        return await ExportMontageInternalAsync(
            ffmpeg, clips, outputPath.Trim(), title, lines, addTitleCard, 1.6, options, progress, ct).ConfigureAwait(false);
    }

    public static Task<StudioExportResult> ExportRecapAsync(
        string outputPath,
        string title,
        IReadOnlyList<string> lines,
        IReadOnlyList<string> clipPaths,
        CancellationToken ct = default)
    {
        var specs = clipPaths?.Select(p => new MontageClipSpec { FilePath = p }).ToList() ?? new List<MontageClipSpec>();
        return ExportRecapAsync(outputPath, title, lines, specs, options: null, progress: null, ct);
    }

    public static async Task<StudioExportResult> ExportRecapAsync(
        string outputPath,
        string title,
        IReadOnlyList<string> lines,
        IReadOnlyList<MontageClipSpec> clips,
        StudioVideoOptions? options = null,
        Action<int, string>? progress = null,
        CancellationToken ct = default)
    {
        var ffmpeg = FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return MissingFfmpeg();
        if (string.IsNullOrWhiteSpace(outputPath)) return Fail("Choose where to save the recap video.");
        var specs = new List<MontageClipSpec>();
        if (clips != null)
        {
            foreach (var spec in clips)
            {
                var path = NormalizeInput(spec?.FilePath);
                if (path.Length == 0 || !File.Exists(path))
                    return Fail($"Clip not found: {SafeName(spec?.FilePath)}");
                var rangeError = ValidateRange(spec!.StartSeconds, spec.EndSeconds);
                if (rangeError != null) return Fail(rangeError);
                specs.Add(new MontageClipSpec { FilePath = path, StartSeconds = spec.StartSeconds, EndSeconds = spec.EndSeconds });
            }
        }
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? "NEXUS Recap" : title.Trim();
        return await ExportMontageInternalAsync(
            ffmpeg, specs, outputPath.Trim(), cleanTitle, lines ?? Array.Empty<string>(), addTitleCard: true, 2.6, options, progress, ct).ConfigureAwait(false);
    }

    public static Task<StudioExportResult> ExportTrimAsync(
        string inputPath,
        string outputPath,
        double startSeconds,
        double? endSeconds,
        CancellationToken ct = default)
        => ExportTrimAsync(inputPath, outputPath, startSeconds, endSeconds, options: null, progress: null, ct);

    public static async Task<StudioExportResult> ExportTrimAsync(
        string inputPath,
        string outputPath,
        double startSeconds,
        double? endSeconds,
        StudioVideoOptions? options,
        Action<int, string>? progress = null,
        CancellationToken ct = default)
    {
        if (!double.IsFinite(startSeconds) || startSeconds < 0)
            return Fail("Start time must be 0 seconds or more.");
        if (endSeconds.HasValue && (!double.IsFinite(endSeconds.Value) || endSeconds.Value <= startSeconds))
            return Fail("End time must be longer than the start time.");
        if (string.IsNullOrWhiteSpace(outputPath)) return Fail("Choose where to save the trimmed clip.");

        var input = NormalizeInput(inputPath);
        if (input.Length == 0 || !File.Exists(input)) return Fail("Clip file not found.");

        var ffmpeg = FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return MissingFfmpeg();

        var output = outputPath.Trim();
        var outDir = Path.GetDirectoryName(output);
        if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);
        if (PathsEqual(input, output)) return Fail("Choose a new file name so the original clip stays untouched.");

        var legacy = options == null;
        var opt = NormalizeOptions(options, "NEXUS Clip");
        var (width, height) = TargetSize(opt);
        var workDir = Path.Combine(Path.GetTempPath(), "NEXUS-ClipStudio", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            progress?.Invoke(5, "Preparing clip…");
            var probe = await ProbeMediaAsync(ffmpeg, input, ct).ConfigureAwait(false);
            var duration = endSeconds.HasValue
                ? endSeconds.Value - startSeconds
                : (probe.DurationSeconds > 0.05 ? Math.Max(0.05, probe.DurationSeconds - startSeconds) : 0);

            List<string>? extraFilters = null;
            var burn = !legacy && opt.BurnTitle && !string.IsNullOrWhiteSpace(opt.Title);
            string? draw = null;
            if (burn)
            {
                draw = BuildDrawTextFilter(opt.Title, width, height, workDir);
                extraFilters = new List<string>();
                if (draw != null) extraFilters.Add(draw);
            }

            List<string> BuildArgs(bool includeBurn)
            {
                var args = new List<string> { "-y", "-nostdin" };
                if (startSeconds > 0)
                {
                    args.Add("-ss");
                    args.Add(Seconds(startSeconds));
                }
                args.Add("-i");
                args.Add(input);
                if (endSeconds.HasValue)
                {
                    args.Add("-t");
                    args.Add(Seconds(endSeconds.Value - startSeconds));
                }
                args.Add("-map");
                args.Add("0:v:0");
                args.Add("-map");
                args.Add("0:a:0?");
                if (legacy)
                {
                    args.AddRange(new[]
                    {
                        "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                        "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-ac", "2",
                        "-avoid_negative_ts", "make_zero",
                        "-movflags", "+faststart",
                        output
                    });
                    return args;
                }

                var filters = new List<string> { ScalePadFilter(width, height) };
                if (includeBurn && draw != null) filters.Add(draw);
                args.Add("-vf");
                args.Add(string.Join(",", filters));
                args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast" });
                if (opt.TargetSizeMb.HasValue && opt.TargetSizeMb.Value > 0)
                {
                    var (videoKbps, _) = ComputeBitrates(opt.TargetSizeMb.Value, duration, probe.HasAudio);
                    args.AddRange(new[]
                    {
                        "-b:v", $"{videoKbps}k",
                        "-maxrate", $"{Math.Min(20000, (int)Math.Round(videoKbps * 1.3))}k",
                        "-bufsize", $"{Math.Min(40000, (int)Math.Round(videoKbps * 2.0))}k"
                    });
                }
                else
                {
                    args.Add("-crf");
                    args.Add("20");
                }
                args.AddRange(new[] { "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-ac", "2" });
                if (opt.HideMetadata) args.AddRange(new[] { "-map_metadata", "-1" });
                args.AddRange(new[] { "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", output });
                return args;
            }

            progress?.Invoke(20, "Trimming clip…");
            var args = BuildArgs(includeBurn: true);
            var run = await RunFfmpegAsync(ffmpeg, args, ExportTimeout, ct).ConfigureAwait(false);
            if ((run.ExitCode != 0 || !IsUsableOutput(output)) && !legacy && (draw != null || extraFilters != null))
            {
                // Drawing text can fail when no usable font is present. Keep the export usable without it.
                TryDelete(output);
                run = await RunFfmpegAsync(ffmpeg, BuildArgs(includeBurn: false), ExportTimeout, ct).ConfigureAwait(false);
            }
            if (run.ExitCode != 0 || !IsUsableOutput(output))
            {
                TryDelete(output);
                var reason = string.IsNullOrWhiteSpace(run.Stderr) ? "ffmpeg could not trim this clip." : run.Stderr;
                if (startSeconds > 0 && run.ExitCode == 0)
                    reason = "The trim range starts after the end of the clip.";
                return Fail(reason);
            }

            progress?.Invoke(90, "Checking output…");
            var validation = await ValidateOutputAsync(ffmpeg, output, ct).ConfigureAwait(false);
            if (!validation.Ok)
            {
                TryDelete(output);
                return Fail(validation.Message);
            }
            progress?.Invoke(100, "Trim complete");
            return new StudioExportResult
            {
                Ok = true,
                Path = output,
                Message = $"Trimmed clip saved: {System.IO.Path.GetFileName(output)}",
                HasVideo = validation.HasVideo,
                HasAudio = validation.HasAudio,
                DurationSeconds = validation.DurationSeconds
            };
        }
        catch (OperationCanceledException)
        {
            TryDelete(output);
            return Fail("The export was cancelled.");
        }
        catch (Exception ex)
        {
            TryDelete(output);
            return Fail($"Could not export the clip: {ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    // ---------- Pipeline ----------

    private static async Task<StudioExportResult> ExportMontageInternalAsync(
        string ffmpeg,
        IReadOnlyList<MontageClipSpec> clips,
        string outputPath,
        string title,
        IReadOnlyList<string>? titleLines,
        bool addTitleCard,
        double titleSeconds,
        StudioVideoOptions? rawOptions,
        Action<int, string>? progress,
        CancellationToken ct)
    {
        var opt = NormalizeOptions(rawOptions, title);
        var (width, height) = TargetSize(opt);
        var workDir = Path.Combine(Path.GetTempPath(), "NEXUS-ClipStudio", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            var outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);

            progress?.Invoke(4, "Preparing export…");
            var normalized = new List<string>();
            var totalDuration = 0.0;
            var totalSegments = clips.Count + (addTitleCard ? 1 : 0);

            if (addTitleCard)
            {
                var cardPng = Path.Combine(workDir, "title.png");
                CreateTitleCard(cardPng, title, titleLines, width, height);
                var cardVideo = Path.Combine(workDir, "segment-000.mp4");
                var cardRes = await NormalizeTitleCardAsync(ffmpeg, cardPng, cardVideo, titleSeconds, width, height, ct).ConfigureAwait(false);
                if (cardRes != null) return Fail(cardRes);
                var cardInfo = await ProbeMediaAsync(ffmpeg, cardVideo, ct).ConfigureAwait(false);
                totalDuration += cardInfo.DurationSeconds > 0 ? cardInfo.DurationSeconds : titleSeconds;
                normalized.Add(cardVideo);
            }

            var index = addTitleCard ? 1 : 0;
            var prepared = 0;
            foreach (var spec in clips)
            {
                ct.ThrowIfCancellationRequested();
                var input = NormalizeInput(spec.FilePath);
                var seg = Path.Combine(workDir, $"segment-{index++:000}.mp4");
                var error = await NormalizeClipAsync(ffmpeg, input, seg, spec, opt, title, workDir, ct).ConfigureAwait(false);
                if (error != null)
                {
                    var name = SafeName(spec.FilePath);
                    return Fail(string.IsNullOrWhiteSpace(name) ? error : $"{name}: {error}");
                }
                var info = await ProbeMediaAsync(ffmpeg, seg, ct).ConfigureAwait(false);
                if (!info.HasVideo)
                    return Fail($"{SafeName(spec.FilePath)}: ffmpeg did not produce a video stream.");
                totalDuration += info.DurationSeconds;
                normalized.Add(seg);
                prepared++;
                var pct = 6 + (int)(prepared * 62.0 / Math.Max(1, totalSegments));
                progress?.Invoke(pct, $"Prepared clip {prepared} of {totalSegments}…");
            }

            if (normalized.Count == 0) return Fail("There are no clips to export.");

            var concatFile = Path.Combine(workDir, "concat.txt");
            var sb = new StringBuilder();
            foreach (var segment in normalized)
                sb.Append("file '").Append(segment.Replace('\\', '/').Replace("'", "'\\''")).AppendLine("'");
            await File.WriteAllTextAsync(concatFile, sb.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

            var needEncode = opt.TargetSizeMb.HasValue && opt.TargetSizeMb.Value > 0;
            MediaValidation? validation = null;
            string? lastError = null;

            if (!needEncode)
            {
                progress?.Invoke(74, "Joining clips…");
                var concatArgs = new List<string>
                {
                    "-y", "-nostdin", "-f", "concat", "-safe", "0", "-i", concatFile,
                    "-c", "copy"
                };
                if (opt.HideMetadata) concatArgs.AddRange(new[] { "-map_metadata", "-1" });
                concatArgs.AddRange(new[] { "-movflags", "+faststart", outputPath });
                var copyRun = await RunFfmpegAsync(ffmpeg, concatArgs, ExportTimeout, ct).ConfigureAwait(false);
                if (copyRun.ExitCode == 0 && IsUsableOutput(outputPath))
                {
                    validation = await ValidateOutputAsync(ffmpeg, outputPath, ct).ConfigureAwait(false);
                    if (validation.Ok) lastError = null;
                    else { lastError = validation.Message; TryDelete(outputPath); validation = null; }
                }
                else
                {
                    lastError = string.IsNullOrWhiteSpace(copyRun.Stderr) ? null : copyRun.Stderr;
                    TryDelete(outputPath);
                }
            }

            if (validation == null || !validation.Ok)
            {
                progress?.Invoke(82, "Encoding final video…");
                var encodeArgs = new List<string>
                {
                    "-y", "-nostdin", "-f", "concat", "-safe", "0", "-i", concatFile,
                    "-c:v", "libx264", "-preset", "veryfast"
                };
                if (opt.TargetSizeMb.HasValue && opt.TargetSizeMb.Value > 0)
                {
                    var (videoKbps, _) = ComputeBitrates(opt.TargetSizeMb.Value, totalDuration, includeAudio: true);
                    encodeArgs.AddRange(new[]
                    {
                        "-b:v", $"{videoKbps}k",
                        "-maxrate", $"{Math.Min(20000, (int)Math.Round(videoKbps * 1.3))}k",
                        "-bufsize", $"{Math.Min(40000, (int)Math.Round(videoKbps * 2.0))}k"
                    });
                }
                else
                {
                    encodeArgs.AddRange(new[] { "-crf", "22" });
                }
                encodeArgs.AddRange(new[]
                {
                    "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2"
                });
                if (opt.HideMetadata) encodeArgs.AddRange(new[] { "-map_metadata", "-1" });
                encodeArgs.AddRange(new[] { "-movflags", "+faststart", outputPath });
                var encodeRun = await RunFfmpegAsync(ffmpeg, encodeArgs, ExportTimeout, ct).ConfigureAwait(false);
                if (encodeRun.ExitCode != 0 || !IsUsableOutput(outputPath))
                {
                    TryDelete(outputPath);
                    var reason = !string.IsNullOrWhiteSpace(encodeRun.Stderr)
                        ? encodeRun.Stderr
                        : (lastError ?? "ffmpeg could not join the clips.");
                    return Fail(reason);
                }
                validation = await ValidateOutputAsync(ffmpeg, outputPath, ct).ConfigureAwait(false);
                if (!validation.Ok)
                {
                    var reason = validation.Message;
                    TryDelete(outputPath);
                    return Fail(reason);
                }
            }

            if (validation == null || !validation.HasVideo)
            {
                TryDelete(outputPath);
                return Fail("The export did not contain a video stream.");
            }

            progress?.Invoke(96, "Checking output…");
            progress?.Invoke(100, "Export complete");
            return new StudioExportResult
            {
                Ok = true,
                Path = outputPath,
                Message = $"Video saved: {Path.GetFileName(outputPath)}",
                HasVideo = validation.HasVideo,
                HasAudio = validation.HasAudio,
                DurationSeconds = validation.DurationSeconds
            };
        }
        catch (OperationCanceledException)
        {
            TryDelete(outputPath);
            return Fail("The export was cancelled.");
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return Fail($"Could not export the video: {ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private static async Task<string?> NormalizeClipAsync(
        string ffmpeg,
        string input,
        string output,
        MontageClipSpec spec,
        StudioVideoOptions opt,
        string montageTitle,
        string workDir,
        CancellationToken ct)
    {
        var hasAudio = await HasAudioStreamAsync(ffmpeg, input, ct).ConfigureAwait(false);
        var (width, height) = TargetSize(opt);
        var start = spec.StartSeconds ?? 0;
        var end = spec.EndSeconds;
        var burnText = opt.BurnTitle ? (string.IsNullOrWhiteSpace(opt.Title) ? montageTitle : opt.Title) : string.Empty;
        var draw = !string.IsNullOrWhiteSpace(burnText) ? BuildDrawTextFilter(burnText, width, height, workDir) : null;

        string? lastError = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var includeBurn = attempt == 0 && draw != null;
            var args = new List<string> { "-y", "-nostdin" };
            if (start > 0)
            {
                args.Add("-ss");
                args.Add(Seconds(start));
            }
            args.Add("-i");
            args.Add(input);
            if (!hasAudio)
                args.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000" });
            if (end.HasValue)
            {
                args.Add("-t");
                args.Add(Seconds(Math.Max(0.05, end.Value - start)));
            }
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add(hasAudio ? "0:a:0" : "1:a:0");
            var filters = new List<string> { ScalePadFilter(width, height) };
            if (includeBurn) filters.Add(draw!);
            args.AddRange(new[]
            {
                "-vf", string.Join(",", filters),
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2"
            });
            if (!hasAudio) args.Add("-shortest");
            args.AddRange(new[] { "-movflags", "+faststart", output });
            var run = await RunFfmpegAsync(ffmpeg, args, ExportTimeout, ct).ConfigureAwait(false);
            if (run.ExitCode == 0 && IsUsableOutput(output)) return null;
            lastError = string.IsNullOrWhiteSpace(run.Stderr) ? "ffmpeg could not read this clip." : run.Stderr;
            TryDelete(output);
            if (attempt == 0 && draw != null) continue; // retry once without burned title when drawtext fails
            break;
        }
        return lastError ?? "ffmpeg could not read this clip.";
    }

    private static async Task<string?> NormalizeTitleCardAsync(
        string ffmpeg, string pngPath, string output, double seconds, int width, int height, CancellationToken ct)
    {
        var dur = Seconds(Math.Max(0.5, seconds));
        var args = new List<string>
        {
            "-y", "-nostdin", "-loop", "1", "-framerate", Fps.ToString(CultureInfo.InvariantCulture), "-t", dur, "-i", pngPath,
            "-f", "lavfi", "-t", dur, "-i", "anullsrc=channel_layout=stereo:sample_rate=48000",
            "-map", "0:v:0", "-map", "1:a:0",
            "-vf", $"scale={width}:{height},setsar=1,fps={Fps},format=yuv420p",
            "-c:v", "libx264", "-preset", "veryfast", "-tune", "stillimage", "-crf", "22", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2",
            "-shortest", "-movflags", "+faststart", output
        };
        var run = await RunFfmpegAsync(ffmpeg, args, ExportTimeout, ct).ConfigureAwait(false);
        if (run.ExitCode != 0 || !IsUsableOutput(output))
            return string.IsNullOrWhiteSpace(run.Stderr) ? "ffmpeg could not build the title card." : run.Stderr;
        return null;
    }

    private static async Task<bool> HasAudioStreamAsync(string ffmpeg, string input, CancellationToken ct)
    {
        var info = await ProbeMediaAsync(ffmpeg, input, ct).ConfigureAwait(false);
        return info.HasAudio;
    }

    // ---------- Output validation ----------

    private sealed class MediaInfo
    {
        public bool HasVideo { get; set; }
        public bool HasAudio { get; set; }
        public double DurationSeconds { get; set; }
    }

    private sealed class MediaValidation
    {
        public bool Ok { get; set; }
        public bool HasVideo { get; set; }
        public bool HasAudio { get; set; }
        public double DurationSeconds { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    private static async Task<MediaInfo> ProbeMediaAsync(string ffmpeg, string path, CancellationToken ct)
    {
        var info = new MediaInfo();
        var args = new List<string> { "-hide_banner", "-nostdin", "-i", path };
        var run = await RunProcessAsync(ffmpeg, args, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        var text = run.RawStderr ?? string.Empty;
        info.HasVideo = Regex.IsMatch(text, @"Stream\s+#\d+:\d+[^\r\n]*:\s*Video:", RegexOptions.IgnoreCase);
        info.HasAudio = Regex.IsMatch(text, @"Stream\s+#\d+:\d+[^\r\n]*:\s*Audio:", RegexOptions.IgnoreCase);
        var durationMatch = Regex.Match(text, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
        if (durationMatch.Success &&
            int.TryParse(durationMatch.Groups[1].Value, out var hours) &&
            int.TryParse(durationMatch.Groups[2].Value, out var minutes) &&
            double.TryParse(durationMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            info.DurationSeconds = hours * 3600 + minutes * 60 + seconds;
        }
        return info;
    }

    private static async Task<MediaValidation> ValidateOutputAsync(string ffmpeg, string path, CancellationToken ct)
    {
        var result = new MediaValidation();
        if (!File.Exists(path))
        {
            result.Message = "The export did not create an output file.";
            return result;
        }
        if (!IsUsableOutput(path))
        {
            result.Message = "The export produced an empty video file.";
            return result;
        }
        var info = await ProbeMediaAsync(ffmpeg, path, ct).ConfigureAwait(false);
        result.HasVideo = info.HasVideo;
        result.HasAudio = info.HasAudio;
        result.DurationSeconds = info.DurationSeconds;
        if (!info.HasVideo)
        {
            result.Message = "The export did not contain a video stream.";
            return result;
        }
        result.Ok = true;
        return result;
    }

    // ---------- Title card rendering ----------

    private static void CreateTitleCard(string path, string title, IReadOnlyList<string>? lines, int width, int height)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, width, height), Color.FromArgb(9, 11, 14), Color.FromArgb(20, 27, 38), 35f))
            g.FillRectangle(bg, 0, 0, width, height);

        var minSide = Math.Min(width, height);
        var glow = minSide * 0.72f;
        using (var glowBrush = new SolidBrush(Color.FromArgb(38, 200, 241, 53)))
            g.FillEllipse(glowBrush, width - glow * 0.70f, -glow * 0.45f, glow, glow);
        using (var glow2Brush = new SolidBrush(Color.FromArgb(30, 34, 211, 238)))
            g.FillEllipse(glow2Brush, -glow * 0.35f, height - glow * 0.65f, glow * 0.9f, glow * 0.9f);

        var left = width * 0.094f;
        var contentWidth = width - left * 2;
        var cleanLines = lines?.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList() ?? new List<string>();
        var hasLines = cleanLines.Count > 0;

        var accentTop = height * (hasLines ? 0.30f : 0.29f);
        var accentHeight = height * (hasLines ? 0.32f : 0.38f);
        using (var accent = new SolidBrush(Color.FromArgb(200, 241, 53)))
            g.FillRectangle(accent, left - Math.Max(18f, width * 0.028f), accentTop, Math.Max(4f, width * 0.0065f), accentHeight);
        using (var lime = new SolidBrush(Color.FromArgb(200, 241, 53)))
            g.FillRectangle(lime, left, height * 0.235f, Math.Max(24f, width * 0.034f), Math.Max(3f, height * 0.007f));

        using (var kickerFont = new Font("Segoe UI", Math.Max(10f, width * 0.0117f), FontStyle.Bold, GraphicsUnit.Pixel))
        using (var kickerBrush = new SolidBrush(Color.FromArgb(170, 180, 195)))
            g.DrawString("NEXUS CLIP STUDIO", kickerFont, kickerBrush, left, height * 0.185f);

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? "NEXUS Montage" : title.Trim();
        var titleFontSize = Math.Clamp(width * (hasLines ? 0.0395f : 0.0475f), 22f, 78f);
        using var titleFont = new Font("Segoe UI", titleFontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var titleBrush = new SolidBrush(Color.FromArgb(245, 247, 250));
        var titleRect = new RectangleF(left, accentTop, contentWidth, height * (hasLines ? 0.32f : 0.40f));
        var titleLines = WrapLines(g, cleanTitle, titleFont, titleRect.Width, 3);
        var titleY = titleRect.Y;
        using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            var lineHeight = titleFont.GetHeight(g) + Math.Max(4f, height * 0.008f);
            foreach (var line in titleLines)
            {
                g.DrawString(line, titleFont, titleBrush, new RectangleF(titleRect.X, titleY, titleRect.Width, lineHeight), format);
                titleY += lineHeight;
            }
        }

        if (hasLines)
        {
            using var bodyFont = new Font("Segoe UI", Math.Max(13f, Math.Min(width * 0.019f, height * 0.036f)), FontStyle.Regular, GraphicsUnit.Pixel);
            using var bodyBrush = new SolidBrush(Color.FromArgb(184, 194, 208));
            var y = Math.Min(height - height * 0.20f, titleY + height * 0.035f);
            foreach (var raw in cleanLines.Take(5))
            {
                if (y > height - height * 0.13f) break;
                using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(raw, bodyFont, bodyBrush, new RectangleF(left, y, contentWidth, bodyFont.GetHeight(g) + 4), format);
                y += bodyFont.GetHeight(g) + Math.Max(5f, height * 0.011f);
            }
        }

        using (var footerFont = new Font("Segoe UI", Math.Max(9f, width * 0.0102f), FontStyle.Regular, GraphicsUnit.Pixel))
        using (var footerBrush = new SolidBrush(Color.FromArgb(120, 132, 148)))
            g.DrawString(DateTime.Now.ToString("MMM d, yyyy", CultureInfo.InvariantCulture), footerFont, footerBrush, left, height - height * 0.105f);

        bitmap.Save(path, ImageFormat.Png);
    }

    private static List<string> WrapLines(Graphics g, string text, Font font, float maxWidth, int maxLines)
    {
        var result = new List<string>();
        var words = text.Replace("\r", " ").Replace("\n", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new StringBuilder();
        foreach (var word in words)
        {
            var test = current.Length == 0 ? word : current + " " + word;
            if (g.MeasureString(test, font).Width <= maxWidth || current.Length == 0)
            {
                current.Clear().Append(test);
                if (g.MeasureString(current.ToString(), font).Width > maxWidth)
                {
                    // A single very long word: trim it to fit.
                    var value = current.ToString();
                    while (value.Length > 1 && g.MeasureString(value + "…", font).Width > maxWidth) value = value[..^1];
                    current.Clear().Append(value + "…");
                }
                continue;
            }
            result.Add(current.ToString());
            current.Clear().Append(word);
            if (result.Count >= maxLines) break;
        }
        if (current.Length > 0 && result.Count < maxLines) result.Add(current.ToString());
        return result.Count == 0 ? new List<string> { "" } : result;
    }

    // ---------- Options and filters ----------

    private static StudioVideoOptions NormalizeOptions(StudioVideoOptions? options, string fallbackTitle)
    {
        var source = options ?? new StudioVideoOptions();
        var target = source.TargetSizeMb;
        if (target.HasValue && (!double.IsFinite(target.Value) || target.Value <= 0)) target = null;
        return new StudioVideoOptions
        {
            Aspect = (source.Aspect ?? "landscape").Trim().ToLowerInvariant(),
            Resolution = (source.Resolution ?? "720p").Trim().ToLowerInvariant(),
            TargetSizeMb = target,
            HideMetadata = source.HideMetadata,
            BurnTitle = source.BurnTitle,
            Title = string.IsNullOrWhiteSpace(source.Title) ? fallbackTitle : source.Title.Trim()
        };
    }

    private static (int Width, int Height) TargetSize(StudioVideoOptions options)
    {
        var resolution = (options.Resolution ?? "720p").Trim().ToLowerInvariant();
        var hd = resolution == "1080p" || resolution == "1080";
        var aspect = (options.Aspect ?? "landscape").Trim().ToLowerInvariant();
        if (aspect is "portrait" or "vertical" or "9:16" or "tall")
            return hd ? (1080, 1920) : (720, 1280);
        if (aspect is "square" or "1:1")
            return hd ? (1080, 1080) : (720, 720);
        return hd ? (1920, 1080) : (1280, 720);
    }

    private static string ScalePadFilter(int width, int height) =>
        $"scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=0x090b0e,setsar=1,fps={Fps}";

    private static string? BuildDrawTextFilter(string? title, int width, int height, string workDir)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var clean = title.Replace("\r", " ").Replace("\n", " ").Trim();
        if (clean.Length == 0) return null;
        if (clean.Length > 90) clean = clean[..90];
        try
        {
            var textFile = Path.Combine(workDir, $"burn-{Guid.NewGuid():N}.txt");
            File.WriteAllText(textFile, clean, new UTF8Encoding(false));
            var escapedText = EscapeFilterValue(textFile);
            var fontFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            var fontPart = File.Exists(fontFile) ? $"fontfile='{EscapeFilterValue(fontFile)}':" : string.Empty;
            var fontSize = Math.Max(18, Math.Min(width, height) / 22);
            var margin = Math.Max(24, height / 18);
            return $"drawtext={fontPart}textfile='{escapedText}':expansion=none:fontcolor=white:fontsize={fontSize}:box=1:boxcolor=black@0.55:boxborderw=12:x=(w-text_w)/2:y=h-th-{margin}";
        }
        catch
        {
            return null;
        }
    }

    private static string EscapeFilterValue(string path) =>
        path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'");

    private static (int VideoKbps, int AudioKbps) ComputeBitrates(double targetMb, double durationSeconds, bool includeAudio)
    {
        if (!double.IsFinite(targetMb) || targetMb <= 0) return (0, 0);
        var dur = double.IsFinite(durationSeconds) && durationSeconds > 0.2 ? durationSeconds : 30.0;
        var totalKbps = targetMb * 8192.0 / dur;
        var audioKbps = includeAudio ? 128 : 0;
        var videoKbps = (int)Math.Round(totalKbps - audioKbps);
        videoKbps = Math.Clamp(videoKbps, 160, 20000);
        return (videoKbps, audioKbps);
    }

    private static string? ValidateRange(double? startSeconds, double? endSeconds)
    {
        var start = startSeconds ?? 0;
        if (!double.IsFinite(start) || start < 0) return "Start time must be 0 seconds or more.";
        if (endSeconds.HasValue && (!double.IsFinite(endSeconds.Value) || endSeconds.Value <= start))
            return "End time must be longer than the start time.";
        return null;
    }

    // ---------- Process helpers ----------

    private sealed class ProcessResult
    {
        public int ExitCode { get; set; }
        public string Stderr { get; set; } = string.Empty;
        public string RawStderr { get; set; } = string.Empty;
    }

    private static Task<ProcessResult> RunFfmpegAsync(string ffmpeg, List<string> args, TimeSpan timeout, CancellationToken ct)
    {
        // Always keep ffmpeg non-interactive and quiet unless there is an error.
        var full = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
        full.AddRange(args.Where(a => a != "-nostdin"));
        return RunProcessAsync(ffmpeg, full, timeout, ct);
    }

    private static async Task<ProcessResult> RunProcessAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var result = new ProcessResult { ExitCode = -1 };
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var process = new Process { StartInfo = psi };
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(1200)).ConfigureAwait(false);
                if (ct.IsCancellationRequested) throw;
                result.ExitCode = -1;
                result.Stderr = "The export took too long and was stopped.";
                result.RawStderr = result.Stderr;
                return result;
            }
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            result.ExitCode = process.ExitCode;
            result.RawStderr = stderr;
            result.Stderr = BuildErrorText(stderr, stdout);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.ExitCode = -1;
            result.Stderr = ex.Message;
            result.RawStderr = ex.Message;
            return result;
        }
    }

    private static string BuildErrorText(string stderr, string stdout)
    {
        var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .TakeLast(3)
            .ToList();
        var joined = string.Join(" ", lines);
        return joined.Length > 280 ? joined[..280] + "…" : joined;
    }

    // ---------- Small utilities ----------

    private static string NormalizeInput(string? path)
    {
        var value = (path ?? string.Empty).Trim().Trim('"');
        if (value.Length == 0) return string.Empty;
        try { return Path.GetFullPath(value); } catch { return value; }
    }

    private static string SafeName(string? path)
    {
        try { return Path.GetFileName((path ?? string.Empty).Trim().Trim('"')); }
        catch { return string.Empty; }
    }

    private static bool PathsEqual(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool IsUsableOutput(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 1024; } catch { return false; }
    }

    private static StudioExportResult MissingFfmpeg() => Fail("ffmpeg is needed for video exports. Install ffmpeg and add it to PATH, or set NEXUS_FFMPEG to ffmpeg.exe.");

    private static StudioExportResult Fail(string message) => new() { Ok = false, Message = message };

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(120);
            }
        }
    }
}
