using System.Diagnostics;
using System.IO;
using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class ClipStudioTests : IDisposable
{
    private readonly string _dir;

    public ClipStudioTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "nexus-clipstudio-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void FindFfmpeg_Does_Not_Throw()
    {
        var path = ClipStudioService.FindFfmpeg();
        Assert.NotNull(path);
        if (path.Length > 0) Assert.True(File.Exists(path));
        Assert.Equal(path.Length > 0, ClipStudioService.IsFfmpegAvailable());
    }

    [Fact]
    public async Task Missing_Input_Returns_Friendly_Error()
    {
        var output = Path.Combine(_dir, "out.mp4");
        var result = await ClipStudioService.ExportTrimAsync(Path.Combine(_dir, "missing.mp4"), output, 0, 1);
        Assert.False(result.Ok);
        Assert.Contains("not found", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Invalid_Trim_Times_Are_Rejected()
    {
        var input = Path.Combine(_dir, "dummy.mp4");
        File.WriteAllBytes(input, new byte[64]);

        var negative = await ClipStudioService.ExportTrimAsync(input, Path.Combine(_dir, "a.mp4"), -1, 2);
        Assert.False(negative.Ok);

        var zeroLength = await ClipStudioService.ExportTrimAsync(input, Path.Combine(_dir, "b.mp4"), 2, 2);
        Assert.False(zeroLength.Ok);

        var backwards = await ClipStudioService.ExportTrimAsync(input, Path.Combine(_dir, "c.mp4"), 2, 1);
        Assert.False(backwards.Ok);
        Assert.False(File.Exists(Path.Combine(_dir, "a.mp4")));
        Assert.False(File.Exists(Path.Combine(_dir, "b.mp4")));
        Assert.False(File.Exists(Path.Combine(_dir, "c.mp4")));
    }

    [Fact]
    public async Task Empty_Montage_Is_Rejected()
    {
        var result = await ClipStudioService.ExportMontageAsync(Array.Empty<string>(), Path.Combine(_dir, "m.mp4"), "Test");
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task Trim_Montage_And_Recap_Work_When_Ffmpeg_Is_Available()
    {
        var ffmpeg = ClipStudioService.FindFfmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg)) return; // optional integration check

        var clipA = Path.Combine(_dir, "a.mp4");
        var clipB = Path.Combine(_dir, "b.mp4");
        Assert.True(await MakeClip(ffmpeg, clipA, "red"), "ffmpeg test clip A failed");
        Assert.True(await MakeClip(ffmpeg, clipB, "blue"), "ffmpeg test clip B failed");

        var trimmed = Path.Combine(_dir, "trimmed.mp4");
        var trim = await ClipStudioService.ExportTrimAsync(clipA, trimmed, 0.1, 0.7);
        Assert.True(trim.Ok, trim.Message);
        Assert.True(File.Exists(trimmed));
        Assert.True(new FileInfo(trimmed).Length > 1024);
        Assert.True(new FileInfo(clipA).Length > 0);

        var montage = Path.Combine(_dir, "montage.mp4");
        var montageResult = await ClipStudioService.ExportMontageAsync(new[] { clipA, clipB }, montage, "Test Montage", addTitleCard: true);
        Assert.True(montageResult.Ok, montageResult.Message);
        Assert.True(File.Exists(montage));
        Assert.True(new FileInfo(montage).Length > 4096);

        var recap = Path.Combine(_dir, "recap.mp4");
        var recapResult = await ClipStudioService.ExportRecapAsync(recap, "Smoke Session", new[] { "Fortnite · 2 wins", "Best match: Game 2" }, new[] { clipA });
        Assert.True(recapResult.Ok, recapResult.Message);
        Assert.True(File.Exists(recap));
        Assert.True(new FileInfo(recap).Length > 4096);
    }

    private static async Task<bool> MakeClip(string ffmpeg, string output, string color)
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
            "-f", "lavfi", "-i", $"color=c={color}:s=160x90:d=1:r=30",
            "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-t", "1", output
        }) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi);
        if (proc == null) return false;
        _ = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return proc.ExitCode == 0 && File.Exists(output);
    }
}
