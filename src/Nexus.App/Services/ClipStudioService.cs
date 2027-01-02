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
}

/// <summary>
/// Local clip studio exports: montage, trim and recap video. All media work runs
/// in ffmpeg; input clips are only read and output goes to the chosen path.
/// </summary>
public static class ClipStudioService
{
    private const int Width = 1280;
    private const int Height = 720;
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

    public static async Task<StudioExportResult> ExportMontageAsync(
        IReadOnlyList<string> clipPaths,
        string outputPath,
        string title = "",
        bool addTitleCard = true,
        CancellationToken ct = default)
    {
        var ffmpeg = FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return MissingFfmpeg();
        if (clipPaths == null || clipPaths.Count == 0) return Fail("Choose at least one clip for the montage.");
        if (string.IsNullOrWhiteSpace(outputPath)) return Fail("Choose where to save the montage.");
        foreach (var raw in clipPaths)
        {
            var path = NormalizeInput(raw);
            if (path.Length == 0 || !File.Exists(path))
                return Fail($"Clip not found: {SafeName(raw)}");
        }
        return await ExportMontageInternalAsync(ffmpeg, clipPaths, outputPath.Trim(), title, null, addTitleCard, 1.6, ct).ConfigureAwait(false);
    }

    public static async Task<StudioExportResult> ExportRecapAsync(
        string outputPath,
        string title,
        IReadOnlyList<string> lines,
        IReadOnlyList<string> clipPaths,
        CancellationToken ct = default)
    {
        var ffmpeg = FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return MissingFfmpeg();
        if (string.IsNullOrWhiteSpace(outputPath)) return Fail("Choose where to save the recap video.");
        var clips = new List<string>();
        if (clipPaths != null)
        {
            foreach (var raw in clipPaths)
            {
                var path = NormalizeInput(raw);
                if (path.Length == 0 || !File.Exists(path))
                    return Fail($"Clip not found: {SafeName(raw)}");
                clips.Add(path);
            }
        }
        return await ExportMontageInternalAsync(ffmpeg, clips, outputPath.Trim(), string.IsNullOrWhiteSpace(title) ? "NEXUS Recap" : title, lines ?? Array.Empty<string>(), addTitleCard: true, 2.6, ct).ConfigureAwait(false);
    }

    public static async Task<StudioExportResult> ExportTrimAsync(
        string inputPath,
        string outputPath,
        double startSeconds,
        double? endSeconds,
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
        args.AddRange(new[]
        {
            "-map", "0:v:0", "-map", "0:a:0?",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-ac", "2",
            "-avoid_negative_ts", "make_zero",
            "-movflags", "+faststart",
            output
        });

        var run = await RunFfmpegAsync(ffmpeg, args, ExportTimeout, ct).ConfigureAwait(false);
        if (run.ExitCode != 0 || !IsUsableOutput(output))
        {
            TryDelete(output);
            var reason = string.IsNullOrWhiteSpace(run.Stderr) ? "ffmpeg could not trim this clip." : run.Stderr;
            if (startSeconds > 0 && run.ExitCode == 0)
                reason = "The trim range starts after the end of the clip.";
            return Fail(reason);
        }
        return new StudioExportResult
        {
            Ok = true,
            Path = output,
            Message = $"Trimmed clip saved: {System.IO.Path.GetFileName(output)}"
        };
    }

    // ---------- Pipeline ----------

    private static async Task<StudioExportResult> ExportMontageInternalAsync(
        string ffmpeg,
        IReadOnlyList<string> clipPaths,
        string outputPath,
        string title,
        IReadOnlyList<string>? titleLines,
        bool addTitleCard,
        double titleSeconds,
        CancellationToken ct)
    {
        var workDir = Path.Combine(Path.GetTempPath(), "NEXUS-ClipStudio", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            var outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);

            var normalized = new List<string>();
            if (addTitleCard)
            {
                var cardPng = Path.Combine(workDir, "title.png");
                CreateTitleCard(cardPng, title, titleLines);
                var cardVideo = Path.Combine(workDir, "segment-000.mp4");
                var cardRes = await NormalizeTitleCardAsync(ffmpeg, cardPng, cardVideo, titleSeconds, ct).ConfigureAwait(false);
                if (cardRes != null) return Fail(cardRes);
                normalized.Add(cardVideo);
            }

            var index = addTitleCard ? 1 : 0;
            foreach (var raw in clipPaths)
            {
                var input = NormalizeInput(raw);
                var seg = Path.Combine(workDir, $"segment-{index++:000}.mp4");
                var error = await NormalizeClipAsync(ffmpeg, input, seg, ct).ConfigureAwait(false);
                if (error != null)
                {
                    var name = SafeName(raw);
                    return Fail(string.IsNullOrWhiteSpace(name) ? error : $"{name}: {error}");
                }
                normalized.Add(seg);
            }

            if (normalized.Count == 0) return Fail("There are no clips to export.");

            var concatFile = Path.Combine(workDir, "concat.txt");
            var sb = new StringBuilder();
            foreach (var segment in normalized)
                sb.Append("file '").Append(segment.Replace('\\', '/').Replace("'", "'\\''")).AppendLine("'");
            await File.WriteAllTextAsync(concatFile, sb.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

            // Normalized segments share codecs, size, frame rate and audio format, so stream copy is fast and safe.
            var concatArgs = new List<string>
            {
                "-y", "-nostdin", "-f", "concat", "-safe", "0", "-i", concatFile,
                "-c", "copy", "-movflags", "+faststart", outputPath
            };
            var copyRun = await RunFfmpegAsync(ffmpeg, concatArgs, ExportTimeout, ct).ConfigureAwait(false);
            if (copyRun.ExitCode != 0 || !IsUsableOutput(outputPath))
            {
                TryDelete(outputPath);
                var reencodeArgs = new List<string>
                {
                    "-y", "-nostdin", "-f", "concat", "-safe", "0", "-i", concatFile,
                    "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2",
                    "-movflags", "+faststart", outputPath
                };
                var encodeRun = await RunFfmpegAsync(ffmpeg, reencodeArgs, ExportTimeout, ct).ConfigureAwait(false);
                if (encodeRun.ExitCode != 0 || !IsUsableOutput(outputPath))
                {
                    TryDelete(outputPath);
                    return Fail(string.IsNullOrWhiteSpace(encodeRun.Stderr) ? (copyRun.Stderr ?? "ffmpeg could not join the clips.") : encodeRun.Stderr);
                }
            }

            return new StudioExportResult
            {
                Ok = true,
                Path = outputPath,
                Message = $"Video saved: {Path.GetFileName(outputPath)}"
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

    private static async Task<string?> NormalizeClipAsync(string ffmpeg, string input, string output, CancellationToken ct)
    {
        var hasAudio = await HasAudioStreamAsync(ffmpeg, input, ct).ConfigureAwait(false);
        var args = new List<string> { "-y", "-nostdin", "-i", input };
        if (!hasAudio)
        {
            args.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000" });
        }
        args.Add("-map");
        args.Add("0:v:0");
        args.Add("-map");
        args.Add(hasAudio ? "0:a:0" : "1:a:0");
        args.AddRange(new[]
        {
            "-vf", $"scale={Width}:{Height}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2:color=0x090b0e,setsar=1,fps={Fps}",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2"
        });
        if (!hasAudio) args.Add("-shortest");
        args.AddRange(new[] { "-movflags", "+faststart", output });

        var run = await RunFfmpegAsync(ffmpeg, args, ExportTimeout, ct).ConfigureAwait(false);
        if (run.ExitCode != 0 || !IsUsableOutput(output))
            return string.IsNullOrWhiteSpace(run.Stderr) ? "ffmpeg could not read this clip." : run.Stderr;
        return null;
    }

    private static async Task<string?> NormalizeTitleCardAsync(string ffmpeg, string pngPath, string output, double seconds, CancellationToken ct)
    {
        var dur = Seconds(Math.Max(0.5, seconds));
        var args = new List<string>
        {
            "-y", "-nostdin", "-loop", "1", "-framerate", Fps.ToString(CultureInfo.InvariantCulture), "-t", dur, "-i", pngPath,
            "-f", "lavfi", "-t", dur, "-i", "anullsrc=channel_layout=stereo:sample_rate=48000",
            "-map", "0:v:0", "-map", "1:a:0",
            "-vf", $"scale={Width}:{Height},setsar=1,fps={Fps},format=yuv420p",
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
        var args = new List<string> { "-hide_banner", "-nostdin", "-i", input };
        var run = await RunProcessAsync(ffmpeg, args, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return Regex.IsMatch(run.Stderr, @"Stream\s+#\d+:\d+[^\r\n]*:\s*Audio:", RegexOptions.IgnoreCase);
    }

    // ---------- Title card rendering ----------

    private static void CreateTitleCard(string path, string title, IReadOnlyList<string>? lines)
    {
        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Color.FromArgb(9, 11, 14), Color.FromArgb(20, 27, 38), 35f))
            g.FillRectangle(bg, 0, 0, Width, Height);
        using (var glow = new SolidBrush(Color.FromArgb(38, 200, 241, 53)))
            g.FillEllipse(glow, Width - 360, -160, 520, 520);
        using (var glow2 = new SolidBrush(Color.FromArgb(30, 34, 211, 238)))
            g.FillEllipse(glow2, -140, Height - 260, 460, 460);

        using (var accent = new SolidBrush(Color.FromArgb(200, 241, 53)))
            g.FillRectangle(accent, 84, 210, 8, 280);
        using (var lime = new SolidBrush(Color.FromArgb(200, 241, 53)))
            g.FillRectangle(lime, 120, 168, 44, 5);
        using (var kickerFont = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var kickerBrush = new SolidBrush(Color.FromArgb(170, 180, 195)))
            g.DrawString("NEXUS CLIP STUDIO", kickerFont, kickerBrush, 120, 132);

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? "NEXUS Montage" : title.Trim();
        using var titleFont = new Font("Segoe UI", lines != null && lines.Count > 0 ? 48f : 58f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var titleBrush = new SolidBrush(Color.FromArgb(245, 247, 250));
        var titleRect = new RectangleF(120, 215, Width - 240, lines != null && lines.Count > 0 ? 190 : 250);
        var titleLines = WrapLines(g, cleanTitle, titleFont, titleRect.Width, 3);
        var titleY = titleRect.Y;
        using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            foreach (var line in titleLines)
            {
                g.DrawString(line, titleFont, titleBrush, new RectangleF(titleRect.X, titleY, titleRect.Width, titleFont.GetHeight(g) + 6), format);
                titleY += titleFont.GetHeight(g) + 6;
            }
        }

        if (lines != null && lines.Count > 0)
        {
            using var bodyFont = new Font("Segoe UI", 23f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var bodyBrush = new SolidBrush(Color.FromArgb(184, 194, 208));
            var y = Math.Min(Height - 140, titleY + 26);
            foreach (var raw in lines.Where(l => !string.IsNullOrWhiteSpace(l)).Take(5))
            {
                if (y > Height - 70) break;
                using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(raw.Trim(), bodyFont, bodyBrush, new RectangleF(120, y, Width - 240, bodyFont.GetHeight(g) + 4), format);
                y += bodyFont.GetHeight(g) + 8;
            }
        }

        using (var footerFont = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var footerBrush = new SolidBrush(Color.FromArgb(120, 132, 148)))
            g.DrawString(DateTime.Now.ToString("MMM d, yyyy", CultureInfo.InvariantCulture), footerFont, footerBrush, 120, Height - 74);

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

    // ---------- Process helpers ----------

    private sealed class ProcessResult
    {
        public int ExitCode { get; set; }
        public string Stderr { get; set; } = string.Empty;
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
                return result;
            }
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            result.ExitCode = process.ExitCode;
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
