using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace Nexus.App.Services;

public sealed class UpdateProgress
{
    // preparing | downloading | verifying | backup | launching
    public string Phase { get; set; } = string.Empty;
    public long ReceivedBytes { get; set; }
    public long TotalBytes { get; set; }
    public int Percent { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class UpdateInstallResult
{
    public bool Ok { get; set; }
    public bool Started { get; set; }
    // installer (silent setup) | portable (zip files replaced in the app folder)
    public string Mode { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string BackupPath { get; set; } = string.Empty;
}

/// <summary>
/// Downloads a newer NEXUS build, verifies its SHA-256 when GitHub provides one,
/// makes a database backup, and starts a small helper script that replaces only
/// the app files after NEXUS quits, then starts NEXUS again. User data in
/// %LOCALAPPDATA%\NEXUS (database, settings, backups, replays) is never touched.
/// </summary>
public static class UpdateInstaller
{
    private const string InstalledMarker = "unins000.exe";
    private const string InstallerArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS";

    private static HttpClient? _downloadHttp;

    /// <summary>True when NEXUS runs from an Inno Setup install (it has an uninstaller next to NEXUS.exe).</summary>
    public static bool IsInstalledApp() => IsInstalledApp(AppContext.BaseDirectory);

    public static bool IsInstalledApp(string appDirectory)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(appDirectory) &&
                   File.Exists(Path.Combine(appDirectory, InstalledMarker));
        }
        catch
        {
            return false;
        }
    }

    public static async Task<UpdateInstallResult> PrepareAndLaunchAsync(
        UpdateCheckResult info,
        Action<UpdateProgress>? report = null,
        Func<BackupInfo>? createBackup = null,
        string? appDirectory = null,
        CancellationToken ct = default)
    {
        if (!info.Ok) return Fail(info.Message, info.InstallMode);
        if (!info.HasUpdate) return Fail("NEXUS is already up to date.", info.InstallMode);

        var appDir = string.IsNullOrWhiteSpace(appDirectory) ? AppContext.BaseDirectory : appDirectory;
        appDir = appDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var installed = IsInstalledApp(appDir);
        var asset = installed ? info.Installer : info.Portable;
        var mode = installed ? "installer" : "portable";
        if (asset == null)
        {
            // Fall back to the other package when this release only ships one of them.
            if (!installed && info.Installer != null)
            {
                asset = info.Installer;
                mode = "installer";
            }
            else if (installed && info.Portable != null)
            {
                asset = info.Portable;
                mode = "portable";
            }
        }
        if (asset == null) return Fail("This release has no downloadable files yet.", mode);

        var version = string.IsNullOrWhiteSpace(info.LatestVersion) ? "new" : info.LatestVersion;
        var safeVersion = string.Concat(version.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_'));
        var workDir = Path.Combine(Path.GetTempPath(), "NEXUS-Update", safeVersion);
        try
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
            Directory.CreateDirectory(workDir);
        }
        catch (Exception ex)
        {
            return Fail($"Could not prepare the update folder: {ex.Message}", mode);
        }

        var downloadPath = Path.Combine(workDir, asset.Name);
        report?.Invoke(new UpdateProgress { Phase = "downloading", Message = $"Downloading {asset.Name}…", TotalBytes = asset.Size });

        try
        {
            _downloadHttp ??= new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            using var req = new HttpRequestMessage(HttpMethod.Get, asset.Url);
            req.Headers.UserAgent.ParseAdd("NEXUS-Desktop-Updater");
            using var resp = await _downloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? asset.Size;
            await using (var source = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = File.Create(downloadPath))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    received += read;
                    var percent = total > 0 ? (int)Math.Min(100, received * 100 / total) : 0;
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        report?.Invoke(new UpdateProgress
                        {
                            Phase = "downloading",
                            ReceivedBytes = received,
                            TotalBytes = total,
                            Percent = percent,
                            Message = $"Downloading update… {percent}%"
                        });
                    }
                }
                if (!string.IsNullOrEmpty(asset.Sha256))
                {
                    var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    if (!hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDelete(downloadPath);
                        return Fail("The downloaded file did not match the expected checksum. Nothing was changed.", mode);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            TryDelete(downloadPath);
            return Fail($"Download failed: {ex.Message}", mode);
        }

        report?.Invoke(new UpdateProgress { Phase = "backup", Percent = 100, Message = "Saving a backup of your data…" });
        var backupPath = string.Empty;
        try
        {
            if (createBackup != null) backupPath = createBackup().Path ?? string.Empty;
        }
        catch
        {
            // A failed backup must not block the update, but the data folder is still untouched.
        }

        string? sourceDir = null;
        if (mode == "portable")
        {
            try
            {
                sourceDir = Path.Combine(workDir, "extracted");
                Directory.CreateDirectory(sourceDir);
                ZipFile.ExtractToDirectory(downloadPath, sourceDir, overwriteFiles: true);
                if (!File.Exists(Path.Combine(sourceDir, "NEXUS.exe")))
                    return Fail("The update package does not contain NEXUS.exe. Nothing was changed.", mode);
            }
            catch (Exception ex)
            {
                return Fail($"Could not unpack the update: {ex.Message}", mode);
            }
        }

        var exePath = Path.Combine(appDir, "NEXUS.exe");
        var scriptPath = Path.Combine(workDir, "apply-update.cmd");
        try
        {
            var script = new StringBuilder();
            script.AppendLine("@echo off");
            // Give NEXUS time to close and release its files.
            script.AppendLine("timeout /t 3 /nobreak >nul");
            if (mode == "installer")
            {
                // Make sure the old NEXUS process is gone before the files are replaced.
                script.AppendLine("taskkill /IM NEXUS.exe /F >nul 2>&1");
                // Silent per-user setup: updates the same install folder and never removes the data folder.
                // skipifsilent in the installer means the setup does not start NEXUS itself; the helper does.
                script.AppendLine($"\"{downloadPath}\" {InstallerArgs}");
            }
            else
            {
                // Replace app files only. Extra user files in the folder are left alone.
                script.AppendLine($"robocopy \"{sourceDir}\" \"{appDir}\" /E /R:10 /W:1 /NFL /NDL /NJH /NJS /NP >nul");
            }
            // Start the updated NEXUS again. /d waits 1 second in case a file is still being released.
            script.AppendLine("timeout /t 1 /nobreak >nul");
            script.AppendLine($"start \"\" \"{exePath}\"");
            await File.WriteAllTextAsync(scriptPath, script.ToString(), Encoding.ASCII, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Fail($"Could not prepare the update script: {ex.Message}", mode);
        }

        report?.Invoke(new UpdateProgress { Phase = "launching", Percent = 100, Message = "NEXUS will restart to finish the update…" });
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{scriptPath}\"\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = workDir
            };
            if (Process.Start(psi) == null)
                return Fail("Could not start the update helper.", mode);
        }
        catch (Exception ex)
        {
            return Fail($"Could not start the update: {ex.Message}", mode);
        }

        return new UpdateInstallResult
        {
            Ok = true,
            Started = true,
            Mode = mode,
            BackupPath = backupPath,
            Message = mode == "installer"
                ? "NEXUS is installing the update and will restart by itself."
                : "NEXUS is replacing its app files and will restart by itself."
        };
    }

    private static UpdateInstallResult Fail(string message, string mode) =>
        new() { Ok = false, Started = false, Mode = mode, Message = message };

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
