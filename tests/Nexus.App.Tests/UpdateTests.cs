using Nexus.App.Services;
using Xunit;

namespace Nexus.App.Tests;

public class UpdateTests
{
    private const string ReleaseJson = """
    {
      "tag_name": "v0.5.0",
      "name": "NEXUS v0.5.0",
      "html_url": "https://github.com/giupyyy/nexus-v2/releases/tag/v0.5.0",
      "published_at": "2027-01-02T10:00:00Z",
      "body": "### What changed\n- Auto update window\n- Faster dashboard",
      "assets": [
        {
          "name": "NEXUS-win-x64.zip",
          "size": 79000000,
          "browser_download_url": "https://github.com/giupyyy/nexus-v2/releases/download/v0.5.0/NEXUS-win-x64.zip",
          "digest": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
        },
        {
          "name": "NEXUS-Setup-0.5.0.exe",
          "size": 56000000,
          "browser_download_url": "https://github.com/giupyyy/nexus-v2/releases/download/v0.5.0/NEXUS-Setup-0.5.0.exe",
          "digest": "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
        }
      ]
    }
    """;

    [Fact]
    public void Version_Comparison_Handles_Different_Number_Widths()
    {
        Assert.True(UpdateService.IsNewerVersion("0.4.1", "0.5.0"));
        Assert.True(UpdateService.IsNewerVersion("0.9.9", "0.10.0"));
        Assert.False(UpdateService.IsNewerVersion("0.5.0", "0.5.0"));
        Assert.False(UpdateService.IsNewerVersion("0.5.1", "0.5.0"));
        Assert.False(UpdateService.IsNewerVersion("0.5.0", "not-a-version"));
    }

    [Fact]
    public void Release_Parse_Detects_Update_And_Picks_Assets()
    {
        var r = UpdateService.ParseReleaseJson(ReleaseJson, "0.4.1");

        Assert.True(r.Ok);
        Assert.True(r.HasUpdate);
        Assert.Equal("0.5.0", r.LatestVersion);
        Assert.Equal("0.4.1", r.CurrentVersion);
        Assert.Contains("Auto update window", r.Notes);
        Assert.Equal("https://github.com/giupyyy/nexus-v2/releases/tag/v0.5.0", r.ReleaseUrl);

        Assert.NotNull(r.Installer);
        Assert.Equal("NEXUS-Setup-0.5.0.exe", r.Installer!.Name);
        Assert.Equal(56000000, r.Installer.Size);
        Assert.Equal(new string('b', 64), r.Installer.Sha256);

        Assert.NotNull(r.Portable);
        Assert.Equal("NEXUS-win-x64.zip", r.Portable!.Name);
        Assert.Equal(79000000, r.Portable.Size);
        Assert.Equal(new string('a', 64), r.Portable.Sha256);
    }

    [Fact]
    public void Release_Parse_Reports_No_Update_For_Same_Version()
    {
        var r = UpdateService.ParseReleaseJson(ReleaseJson, "0.5.0");
        Assert.True(r.Ok);
        Assert.False(r.HasUpdate);
        Assert.Equal("You are up to date.", r.Message);
    }

    [Fact]
    public void Release_Parse_Rejects_Unsafe_Download_Links_And_Keeps_Missing_Digest_Empty()
    {
        var json = """
        {
          "tag_name": "v0.5.0",
          "html_url": "https://github.com/giupyyy/nexus-v2/releases/tag/v0.5.0",
          "assets": [
            {
              "name": "NEXUS-Setup-0.5.0.exe",
              "size": 10,
              "browser_download_url": "http://evil.example/NEXUS-Setup-0.5.0.exe"
            },
            {
              "name": "NEXUS-win-x64.zip",
              "size": 20,
              "browser_download_url": "https://github.com/giupyyy/nexus-v2/releases/download/v0.5.0/NEXUS-win-x64.zip"
            }
          ]
        }
        """;
        var r = UpdateService.ParseReleaseJson(json, "0.4.1");
        Assert.True(r.HasUpdate);
        Assert.Null(r.Installer);
        Assert.NotNull(r.Portable);
        Assert.Equal(string.Empty, r.Portable!.Sha256);
    }

    [Fact]
    public void Installed_App_Is_Detected_By_Uninstaller_File()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexus-update-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(UpdateInstaller.IsInstalledApp(dir));
            File.WriteAllText(Path.Combine(dir, "unins000.exe"), "");
            Assert.True(UpdateInstaller.IsInstalledApp(dir));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
