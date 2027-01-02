using System.Diagnostics;
using System.Text;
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
    public void Helper_Script_Installer_Mode_Waits_Installs_With_Log_And_Relaunches()
    {
        var script = UpdateInstaller.BuildHelperScript(
            "installer", @"C:\Temp\NEXUS-Update\0.9.0", @"C:\Temp\NEXUS-Update\0.9.0\NEXUS-Setup-0.9.0.exe",
            @"C:\Users\O'Brien\AppData\Local\Programs\NEXUS", @"C:\Users\O'Brien\AppData\Local\Programs\NEXUS\NEXUS.exe",
            null, @"C:\Users\O'Brien\AppData\Local\NEXUS\logs", @"C:\Users\O'Brien\AppData\Local\NEXUS\WebView2", 4242,
            @"C:\Users\O'Brien\AppData\Local\NEXUS\update-rollback", "0.13.0");

        Assert.Contains("$waitPid = 4242", script);
        Assert.Contains("'C:\\Users\\O''Brien\\AppData\\Local\\Programs\\NEXUS'", script);
        Assert.Contains("$rollbackDir = 'C:\\Users\\O''Brien\\AppData\\Local\\NEXUS\\update-rollback'", script);
        Assert.Contains("$previousVersion = '0.13.0'", script);
        Assert.Contains("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /LOG=", script);
        Assert.Contains("Start-Process -FilePath $setup", script);
        Assert.Contains("if ($code -eq 0) { $updateOk = $true; break }", script);
        Assert.Contains("msedgewebview2.exe", script);
        Assert.Contains("Start-Process -FilePath $exePath", script);
        Assert.Contains("update.log", script);
        Assert.Contains("& robocopy $appDir $rollbackDir /E", script);
        Assert.Contains("rollback-meta.json", script);
        Assert.Contains("Start-Sleep -Seconds 8", script);
        Assert.Contains("New version started OK", script);
        Assert.Contains("Restore-PreviousVersion 'New version is not running", script);
        Assert.Contains("Restore-PreviousVersion 'Update did not complete", script);
    }

    [Fact]
    public void Helper_Script_Portable_Mode_Copies_With_Robocopy_And_Relaunches()
    {
        var script = UpdateInstaller.BuildHelperScript(
            "portable", @"C:\Temp\work", @"C:\Temp\work\update.zip", @"D:\Apps\NEXUS", @"D:\Apps\NEXUS\NEXUS.exe",
            @"C:\Temp\work\extracted", null, null, 0, @"D:\Apps\NEXUS-rollback", "0.9.0");

        Assert.Contains("$waitPid = 0", script);
        Assert.Contains("-le 5", script);
        Assert.Contains("& robocopy $sourceDir $appDir", script);
        Assert.Contains("if ($code -lt 8) { $updateOk = $true; break }", script);
        Assert.Contains("Start-Process -FilePath $exePath", script);
        Assert.DoesNotContain("/VERYSILENT", script);
        Assert.Contains("$rollbackDir = 'D:\\Apps\\NEXUS-rollback'", script);
        Assert.Contains("& robocopy $appDir $rollbackDir /E", script);
        Assert.Contains("/XF rollback-meta.json", script);
    }

    [Fact]
    public void Helper_Script_Backs_Up_Before_Update_And_Verifies_New_Version()
    {
        var script = UpdateInstaller.BuildHelperScript(
            "portable", @"C:\Temp\work", @"C:\Temp\work\update.zip", @"D:\Apps\NEXUS", @"D:\Apps\NEXUS\NEXUS.exe",
            @"C:\Temp\work\extracted", @"C:\Users\Test\AppData\Local\NEXUS\logs", @"C:\Users\Test\AppData\Local\NEXUS\WebView2", 0,
            @"C:\Users\Test\AppData\Local\NEXUS\update-rollback", "0.13.0");

        var backupIndex = script.IndexOf("& robocopy $appDir $rollbackDir /E", StringComparison.Ordinal);
        var updateIndex = script.IndexOf("& robocopy $sourceDir $appDir", StringComparison.Ordinal);
        Assert.True(backupIndex > 0);
        Assert.True(updateIndex > backupIndex, "The rollback copy must be saved before app files are replaced.");
        Assert.Contains("$rollbackReady = $false", script);
        Assert.Contains("$rollbackReady = $true", script);
        Assert.Contains("$meta = [ordered]@{ previousVersion = $previousVersion; createdAtUtc = (Get-Date).ToUniversalTime().ToString('o'); mode = 'portable' }", script);
        Assert.Contains("New-Object System.Text.UTF8Encoding -ArgumentList $false", script);
        Assert.Contains("Restore-PreviousVersion([string]$reason)", script);
        Assert.Contains("Start-Process -FilePath $exePath -WorkingDirectory $appDir -PassThru", script);
        Assert.Contains("if ($back.Count -gt 0) { Log 'Rollback succeeded. Previous version is running.' }", script);
    }

    [Fact]
    public void Rollback_Helper_Script_Restores_Previous_Files_And_Relaunches()
    {
        var script = UpdateInstaller.BuildRollbackScript(
            @"C:\Users\O'Brien\AppData\Local\NEXUS\update-rollback",
            @"C:\Users\O'Brien\AppData\Local\Programs\NEXUS",
            @"C:\Users\O'Brien\AppData\Local\Programs\NEXUS\NEXUS.exe",
            @"C:\Users\O'Brien\AppData\Local\NEXUS\logs", 5151);

        Assert.Contains("$waitPid = 5151", script);
        Assert.Contains("$rollbackDir = 'C:\\Users\\O''Brien\\AppData\\Local\\NEXUS\\update-rollback'", script);
        Assert.Contains("$appDir = 'C:\\Users\\O''Brien\\AppData\\Local\\Programs\\NEXUS'", script);
        Assert.Contains("& robocopy $rollbackDir $appDir /E", script);
        Assert.Contains("/XF rollback-meta.json", script);
        Assert.Contains("Start-Process -FilePath $exePath -WorkingDirectory $appDir -PassThru", script);
        Assert.Contains("Rollback helper started.", script);
        Assert.Contains("Rollback helper finished.", script);
        Assert.Contains("rollback.log", script);
        Assert.DoesNotContain("/VERYSILENT", script);
    }

    [Fact]
    public void GetRollbackInfo_Reads_Metadata_And_Requires_App_Files()
    {
        var root = Path.Combine(Path.GetTempPath(), "nexus-rollback-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var missing = UpdateInstaller.GetRollbackInfo(root);
            Assert.False(missing.Available);
            Assert.Equal(Path.GetFullPath(root), missing.RollbackDirectory);

            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "NEXUS.exe"), "stub");
            Assert.False(UpdateInstaller.GetRollbackInfo(root).Available);

            var meta = """
            {
              "previousVersion": "0.13.0",
              "createdAtUtc": "2027-01-02T04:00:00.0000000Z",
              "mode": "portable"
            }
            """;
            File.WriteAllText(Path.Combine(root, "rollback-meta.json"), meta, new UTF8Encoding(true));
            var info = UpdateInstaller.GetRollbackInfo(root);
            Assert.True(info.Available);
            Assert.Equal("0.13.0", info.PreviousVersion);
            Assert.Equal("2027-01-02T04:00:00.0000000Z", info.CreatedAtUtc);
            Assert.Equal("portable", info.Mode);
            Assert.Equal(Path.GetFullPath(root), info.RollbackDirectory);

            File.WriteAllText(Path.Combine(root, "rollback-meta.json"), "not-json");
            Assert.False(UpdateInstaller.GetRollbackInfo(root).Available);

            File.WriteAllText(Path.Combine(root, "rollback-meta.json"), meta);
            File.Delete(Path.Combine(root, "NEXUS.exe"));
            Assert.False(UpdateInstaller.GetRollbackInfo(root).Available);

            var result = UpdateInstaller.StartRollback(root);
            Assert.False(result.Ok);
            Assert.False(result.Started);
            Assert.Contains("No previous version backup", result.Message);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Helper_Scripts_Have_Valid_PowerShell_Syntax()
    {
        foreach (var mode in new[] { "installer", "portable" })
        {
            var dir = Path.Combine(Path.GetTempPath(), "nexus-helper-syntax-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var script = UpdateInstaller.BuildHelperScript(
                    mode, dir, Path.Combine(dir, "NEXUS-Setup-1.0.0.exe"), @"C:\Apps\NEXUS",
                    @"C:\Apps\NEXUS\NEXUS.exe", mode == "portable" ? Path.Combine(dir, "extracted") : null,
                    @"C:\Users\Test\AppData\Local\NEXUS\logs", @"C:\Users\Test\AppData\Local\NEXUS\WebView2", 1234,
                    @"C:\Users\Test\AppData\Local\NEXUS\update-rollback", "1.0.0");
                var path = Path.Combine(dir, "apply-update.ps1");
                File.WriteAllText(path, script, new UTF8Encoding(true));
                AssertValidPowerShell(path, mode);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        var rollbackDir = Path.Combine(Path.GetTempPath(), "nexus-rollback-syntax-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rollbackDir);
        try
        {
            var script = UpdateInstaller.BuildRollbackScript(
                @"C:\Users\Test\AppData\Local\NEXUS\update-rollback", @"C:\Apps\NEXUS", @"C:\Apps\NEXUS\NEXUS.exe",
                @"C:\Users\Test\AppData\Local\NEXUS\logs", 1234);
            var path = Path.Combine(rollbackDir, "apply-rollback.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(true));
            AssertValidPowerShell(path, "rollback");
        }
        finally
        {
            try { Directory.Delete(rollbackDir, recursive: true); } catch { }
        }
    }

    private static void AssertValidPowerShell(string path, string label)
    {
        var ps = "$t=$null;$e=$null;[System.Management.Automation.Language.Parser]::ParseFile('" + path.Replace("'", "''")
            + "',[ref]$t,[ref]$e) | Out-Null; if ($e.Count -gt 0) { $e | ForEach-Object { Write-Output $_.Message }; exit 1 } else { exit 0 }";
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"" + ps + "\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(15000), "PowerShell parser timed out.");
        Assert.True(p.ExitCode == 0, $"{label}: {stdout} {stderr}");
    }

    [Fact]
    public void Signature_Check_Script_Quotes_Paths_And_Parses_Statuses()
    {
        var script = UpdateInstaller.BuildSignatureCheckScript(@"C:\Users\O'Brien\AppData\Local\Temp\NEXUS-Setup.exe");
        Assert.Contains("Get-AuthenticodeSignature -LiteralPath 'C:\\Users\\O''Brien\\AppData\\Local\\Temp\\NEXUS-Setup.exe'", script);

        var dir = Path.Combine(Path.GetTempPath(), "nexus-signature-syntax-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "check-signature.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(true));
            AssertValidPowerShell(path, "signature");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }

        Assert.Equal(UpdateSignatureState.Valid, UpdateInstaller.ParseSignatureCheckOutput("SIGNED_VALID").State);
        Assert.Equal(UpdateSignatureState.Unsigned, UpdateInstaller.ParseSignatureCheckOutput("UNSIGNED").State);
        var invalid = UpdateInstaller.ParseSignatureCheckOutput("SIGNED_INVALID:HashMismatch");
        Assert.True(invalid.IsInvalid);
        Assert.Equal("HashMismatch", invalid.Detail);
        Assert.Equal(UpdateSignatureState.Unknown, UpdateInstaller.ParseSignatureCheckOutput("").State);
        Assert.Equal(UpdateSignatureState.Unknown, UpdateInstaller.ParseSignatureCheckOutput("CHECK_ERROR:no powershell").State);
        var missing = Path.Combine(Path.GetTempPath(), "nexus-missing-signature-test", "missing.exe");
        Assert.Equal(UpdateSignatureState.Unknown, UpdateInstaller.VerifyAuthenticode(missing).State);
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
