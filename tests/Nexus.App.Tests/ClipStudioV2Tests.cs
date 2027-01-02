using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ClipStudioV2Tests : IDisposable
{
    private readonly string _dir;

    public ClipStudioV2Tests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clipstudio-v2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public async Task Montage_Portrait_And_Square_Output_Dimensions()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clip = Path.Combine(_dir, "source.mp4");
        Assert.True(await MakeClip(ffmpeg, clip, 2), "ffmpeg test clip failed");

        var portrait = Path.Combine(_dir, "portrait.mp4");
        var portraitResult = await ClipStudioService.ExportMontageAsync(
            new[] { new MontageClipSpec { FilePath = clip } },
            portrait,
            "Portrait Test",
            addTitleCard: false,
            options: new StudioVideoOptions { Aspect = "portrait", Resolution = "720p" });
        Assert.True(portraitResult.Ok, portraitResult.Message);
        Assert.True(portraitResult.HasVideo);
        Assert.True(portraitResult.HasAudio);
        var portraitProbe = await Probe(ffmpeg, portrait);
        Assert.Contains("720x1280", portraitProbe);

        var square = Path.Combine(_dir, "square.mp4");
        var squareResult = await ClipStudioService.ExportMontageAsync(
            new[] { new MontageClipSpec { FilePath = clip } },
            square,
            "Square Test",
            addTitleCard: false,
            options: new StudioVideoOptions { Aspect = "square", Resolution = "720p" });
        Assert.True(squareResult.Ok, squareResult.Message);
        Assert.True(squareResult.HasVideo);
        var squareProbe = await Probe(ffmpeg, square);
        Assert.Contains("720x720", squareProbe);
    }

    [Fact]
    public async Task Target_Size_Export_Stays_Valid()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clip = Path.Combine(_dir, "source-target.mp4");
        Assert.True(await MakeClip(ffmpeg, clip, 2), "ffmpeg test clip failed");

        var output = Path.Combine(_dir, "target.mp4");
        var result = await ClipStudioService.ExportMontageAsync(
            new[] { new MontageClipSpec { FilePath = clip } },
            output,
            "Target Size",
            addTitleCard: false,
            options: new StudioVideoOptions { TargetSizeMb = 1.0 });
        Assert.True(result.Ok, result.Message);
        Assert.True(result.HasVideo);
        Assert.True(result.HasAudio);
        var size = new FileInfo(output).Length;
        Assert.True(size > 1024, $"Output too small: {size}");
        Assert.True(size < 3 * 1024 * 1024, $"Output larger than expected for a 1 MB target: {size}");
    }

    [Fact]
    public async Task Clip_Cuts_And_Title_Lines_Work()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clip = Path.Combine(_dir, "source-cut.mp4");
        Assert.True(await MakeClip(ffmpeg, clip, 2), "ffmpeg test clip failed");

        var cut = Path.Combine(_dir, "cut.mp4");
        var cutResult = await ClipStudioService.ExportMontageAsync(
            new[] { new MontageClipSpec { FilePath = clip, StartSeconds = 0.2, EndSeconds = 0.8 } },
            cut,
            "Cut Test",
            addTitleCard: false);
        Assert.True(cutResult.Ok, cutResult.Message);
        Assert.True(cutResult.DurationSeconds > 0.2 && cutResult.DurationSeconds < 1.4,
            $"Unexpected trimmed duration: {cutResult.DurationSeconds}");

        var recap = Path.Combine(_dir, "recap-lines.mp4");
        var recapResult = await ClipStudioService.ExportMontageAsync(
            new[] { new MontageClipSpec { FilePath = clip } },
            recap,
            "Recap Lines",
            addTitleCard: true,
            options: null,
            lines: new[] { "Line one", "Line two" });
        Assert.True(recapResult.Ok, recapResult.Message);
        Assert.True(recapResult.HasVideo);
        Assert.True(recapResult.DurationSeconds > 2.5, $"Recap too short: {recapResult.DurationSeconds}");
    }

    [Fact]
    public async Task Hide_Metadata_And_Burn_Title_Export_Succeeds()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clip = Path.Combine(_dir, "source-burn.mp4");
        Assert.True(await MakeClip(ffmpeg, clip, 1), "ffmpeg test clip failed");

        var output = Path.Combine(_dir, "burn.mp4");
        var result = await ClipStudioService.ExportMontageAsync(
            new[] { new MontageClipSpec { FilePath = clip } },
            output,
            "NEXUS TEST",
            addTitleCard: false,
            options: new StudioVideoOptions { HideMetadata = true, BurnTitle = true, Title = "NEXUS TEST" });
        Assert.True(result.Ok, result.Message);
        Assert.True(result.HasVideo);
        Assert.True(result.HasAudio);
        Assert.True(new FileInfo(output).Length > 1024);
    }

    [Fact]
    public async Task Trim_Social_Options_And_Validation()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clip = Path.Combine(_dir, "source-trim.mp4");
        Assert.True(await MakeClip(ffmpeg, clip, 2), "ffmpeg test clip failed");

        var output = Path.Combine(_dir, "trim-portrait.mp4");
        var result = await ClipStudioService.ExportTrimAsync(
            clip,
            output,
            0.1,
            0.9,
            new StudioVideoOptions { Aspect = "portrait", Resolution = "720p", HideMetadata = true, BurnTitle = true, Title = "Trim Title" });
        Assert.True(result.Ok, result.Message);
        Assert.True(result.HasVideo);
        Assert.True(result.HasAudio);
        Assert.True(result.DurationSeconds > 0.3 && result.DurationSeconds < 1.4, $"Unexpected duration: {result.DurationSeconds}");
        var probe = await Probe(ffmpeg, output);
        Assert.Contains("720x1280", probe);
    }

    [Fact]
    public async Task Queue_Runs_Cancels_And_Retries_Jobs()
    {
        var queue = new ClipExportQueueService();
        var changed = new List<string>();
        queue.Changed = job => { lock (changed) changed.Add($"{job.Status}:{job.Progress}"); };

        // Successful job.
        var doneJob = queue.Enqueue("montage", "Success job", Path.Combine(_dir, "success.mp4"),
            (ct, progress) =>
            {
                progress(50, "Halfway");
                return Task.FromResult(new StudioExportResult { Ok = true, Path = Path.Combine(_dir, "success.mp4"), Message = "Saved" });
            });
        var finished = await WaitForStatus(queue, doneJob.Id, "done");
        Assert.NotNull(finished);
        Assert.Equal(100, finished!.Progress);
        Assert.Equal("Saved", finished.Message);

        // Cancel a running job.
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelJob = queue.Enqueue("trim", "Cancel job", Path.Combine(_dir, "cancel.mp4"),
            async (ct, progress) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
                return new StudioExportResult { Ok = true };
            });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(queue.Cancel(cancelJob.Id, out _));
        var cancelled = await WaitForStatus(queue, cancelJob.Id, "cancelled");
        Assert.NotNull(cancelled);
        Assert.False(cancelled!.CanCancel);

        // Retry a failed job.
        var attempts = 0;
        var retryJob = queue.Enqueue("recap", "Retry job", Path.Combine(_dir, "retry.mp4"),
            (ct, progress) =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                if (attempt == 1) return Task.FromResult(new StudioExportResult { Ok = false, Message = "First attempt failed" });
                return Task.FromResult(new StudioExportResult { Ok = true, Path = Path.Combine(_dir, "retry.mp4"), Message = "Retry saved" });
            });
        var failed = await WaitForStatus(queue, retryJob.Id, "failed");
        Assert.NotNull(failed);
        Assert.Equal("First attempt failed", failed!.Error);
        Assert.True(failed.CanRetry);

        var requeued = queue.Retry(retryJob.Id, out var retryMessage);
        Assert.NotNull(requeued);
        Assert.True(retryMessage.Length > 0);
        var retried = await WaitForStatus(queue, retryJob.Id, "done");
        Assert.NotNull(retried);
        Assert.Equal(2, attempts);
        Assert.Equal(100, retried!.Progress);

        lock (changed)
        {
            Assert.Contains(changed, c => c.StartsWith("done:100"));
            Assert.Contains(changed, c => c.StartsWith("cancelled:"));
        }
    }

    [Fact]
    public async Task Queue_Real_Export_Completes()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return;

        var clip = Path.Combine(_dir, "source-queue.mp4");
        Assert.True(await MakeClip(ffmpeg, clip, 1), "ffmpeg test clip failed");
        var output = Path.Combine(_dir, "queue-out.mp4");
        var queue = new ClipExportQueueService();
        var job = queue.Enqueue("trim", "Queue trim", output,
            (ct, progress) => ClipStudioService.ExportTrimAsync(clip, output, 0, 0.5, options: null, progress: progress, ct: ct));

        var finished = await WaitForStatus(queue, job.Id, "done");
        Assert.NotNull(finished);
        Assert.Equal(100, finished!.Progress);
        Assert.True(File.Exists(output));
        Assert.True(new FileInfo(output).Length > 1024);
    }

    private static async Task<ClipExportJob?> WaitForStatus(ClipExportQueueService queue, string id, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var job = queue.Find(id);
            if (job != null && job.Status == status) return job;
            await Task.Delay(50);
        }
        return queue.Find(id);
    }

    private static async Task<bool> MakeClip(string ffmpeg, string output, int seconds)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[]
        {
            "-y", "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", $"color=c=red:s=320x180:d={seconds}:r=30",
            "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:duration={seconds}",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-t", seconds.ToString(CultureInfo.InvariantCulture), output
        }) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi);
        if (proc == null) return false;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        await Task.WhenAll(stdoutTask, stderrTask);
        return proc.ExitCode == 0 && File.Exists(output);
    }

    private static async Task<string> Probe(string ffmpeg, string path)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-hide_banner", "-nostdin", "-i", path }) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi);
        if (proc == null) return string.Empty;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        var stderr = await stderrTask;
        _ = await stdoutTask;
        return stderr;
    }
}
