using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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
    // True when the previous app files were saved so the update can roll back.
    public bool RollbackSaved { get; set; }
}

public sealed class UpdateRollbackInfo
{
    public bool Available { get; set; }
    public string PreviousVersion { get; set; } = string.Empty;
    public string RollbackDirectory { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
}

public enum UpdateSignatureState
{
    Unknown,
    Unsigned,
    Valid,
    Invalid
}

public sealed class UpdateSignatureCheckResult
{
    public UpdateSignatureState State { get; set; } = UpdateSignatureState.Unknown;
    public string Detail { get; set; } = string.Empty;
    public bool IsInvalid => State == UpdateSignatureState.Invalid;
}

/// <summary>
/// Downloads a newer NEXUS build, verifies its SHA-256 when GitHub provides one,
/// makes a database backup, and starts a hidden PowerShell helper that waits for
/// NEXUS to close, replaces the app files, and starts NEXUS again. User data in
/// %LOCALAPPDATA%\NEXUS (database, settings, backups, replays) is never touched.
/// </summary>
public static class UpdateInstaller
{
    private const string InstalledMarker = "unins000.exe";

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
        CancellationToken ct = default,
        string? logDirectory = null,
        string? webViewDataDirectory = null,
        int? waitForProcessId = null,
        string? rollbackRoot = null)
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

        // Signed binaries must have a valid Windows signature. Unsigned official builds still use the SHA-256 check above.
        var downloadSignature = VerifyAuthenticode(downloadPath);
        if (downloadSignature.IsInvalid)
        {
            TryDelete(downloadPath);
            return Fail("The downloaded update has an invalid Windows signature. Nothing was changed.", mode);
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
                var extractedExe = Path.Combine(sourceDir, "NEXUS.exe");
                if (!File.Exists(extractedExe))
                    return Fail("The update package does not contain NEXUS.exe. Nothing was changed.", mode);
                var exeSignature = VerifyAuthenticode(extractedExe);
                if (exeSignature.IsInvalid)
                    return Fail("The update package contains NEXUS.exe with an invalid Windows signature. Nothing was changed.", mode);
            }
            catch (Exception ex)
            {
                return Fail($"Could not unpack the update: {ex.Message}", mode);
            }
        }

        var exePath = Path.Combine(appDir, "NEXUS.exe");
        var scriptPath = Path.Combine(workDir, "apply-update.ps1");
        var currentPid = waitForProcessId ?? Environment.ProcessId;
        var rollbackDir = ResolveRollbackDirectory(rollbackRoot);
        var previousVersion = string.IsNullOrWhiteSpace(info.CurrentVersion) ? CurrentAssemblyVersion() : info.CurrentVersion.Trim();
        try
        {
            var script = BuildHelperScript(
                mode, workDir, downloadPath, appDir, exePath, sourceDir,
                logDirectory, webViewDataDirectory, currentPid, rollbackDir, previousVersion);
            // UTF-8 with BOM: Windows PowerShell 5 reads non-ASCII paths correctly.
            await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(true), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Fail($"Could not prepare the update script: {ex.Message}", mode);
        }

        report?.Invoke(new UpdateProgress { Phase = "launching", Percent = 100, Message = "NEXUS will restart to finish the update…" });
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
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
            RollbackSaved = true,
            Message = mode == "installer"
                ? "NEXUS is installing the update and will start again by itself."
                : "NEXUS is replacing its app files and will start again by itself."
        };
    }

    /// <summary>Builds the hidden helper script. Pure string building so it can be tested.</summary>
    public static string BuildHelperScript(
        string mode,
        string workDir,
        string downloadPath,
        string appDir,
        string exePath,
        string? sourceDir,
        string? logDirectory,
        string? webViewDataDirectory,
        int waitForProcessId,
        string? rollbackDir = null,
        string? previousVersion = null)
    {
        var logFile = Path.Combine(workDir, "update.log");
        var appLog = string.IsNullOrWhiteSpace(logDirectory) ? string.Empty : Path.Combine(logDirectory, "update.log");
        var setupLog = Path.Combine(workDir, "setup.log");
        var rollbackPath = string.IsNullOrWhiteSpace(rollbackDir) ? string.Empty : rollbackDir;
        var versionLabel = string.IsNullOrWhiteSpace(previousVersion) ? "previous" : previousVersion.Trim();
        var sb = new StringBuilder();

        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        sb.AppendLine($"$logFile = {PsQuote(logFile)}");
        sb.AppendLine($"$appLog = {PsQuote(appLog)}");
        sb.AppendLine($"$rollbackDir = {PsQuote(rollbackPath)}");
        sb.AppendLine($"$previousVersion = {PsQuote(versionLabel)}");
        sb.AppendLine("$rollbackReady = $false");
        sb.AppendLine("function Log([string]$msg) {");
        sb.AppendLine("  $line = ('[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg)");
        sb.AppendLine("  try { Add-Content -LiteralPath $logFile -Value $line -Encoding UTF8 } catch { }");
        sb.AppendLine("  if ($appLog) { try { Add-Content -LiteralPath $appLog -Value $line -Encoding UTF8 } catch { } }");
        sb.AppendLine("}");
        sb.AppendLine("try { if (Test-Path -LiteralPath $logFile) { Remove-Item -LiteralPath $logFile -Force } } catch { }");
        sb.AppendLine("Log 'Update helper started.'");
        sb.AppendLine($"$appDir = {PsQuote(appDir)}");
        sb.AppendLine($"$exePath = {PsQuote(exePath)}");
        sb.AppendLine($"$waitPid = {Math.Max(0, waitForProcessId)}");
        sb.AppendLine($"$webViewDir = {PsQuote(webViewDataDirectory ?? string.Empty)}");
        sb.AppendLine("function Restore-PreviousVersion([string]$reason) {");
        sb.AppendLine("  Log $reason");
        sb.AppendLine("  if (-not $rollbackDir -or -not (Test-Path -LiteralPath (Join-Path $rollbackDir 'NEXUS.exe'))) { Log 'Rollback copy is missing NEXUS.exe.'; return }");
        sb.AppendLine("  & robocopy $rollbackDir $appDir /E /R:3 /W:1 /XF rollback-meta.json /NFL /NDL /NJH /NJS /NP | Out-Null");
        sb.AppendLine("  Log (\"Rollback robocopy exit code: \" + $LASTEXITCODE)");
        sb.AppendLine("  Start-Sleep -Milliseconds 1200");
        sb.AppendLine("  if (Test-Path -LiteralPath $exePath) {");
        sb.AppendLine("    for ($attempt = 1; $attempt -le 3; $attempt++) {");
        sb.AppendLine("      try {");
        sb.AppendLine("        $started = Start-Process -FilePath $exePath -WorkingDirectory $appDir -PassThru");
        sb.AppendLine("        Log (\"Started previous NEXUS (PID \" + $started.Id + \").\")");
        sb.AppendLine("        break");
        sb.AppendLine("      } catch {");
        sb.AppendLine("        Log (\"Could not start previous NEXUS (attempt $attempt): \" + $_.Exception.Message)");
        sb.AppendLine("        Start-Sleep -Seconds 2");
        sb.AppendLine("      }");
        sb.AppendLine("    }");
        sb.AppendLine("    Start-Sleep -Seconds 5");
        sb.AppendLine("    $back = @(Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath })");
        sb.AppendLine("    if ($back.Count -gt 0) { Log 'Rollback succeeded. Previous version is running.' } else { Log 'Rollback started, but NEXUS is not running.' }");
        sb.AppendLine("  } else { Log 'Rollback restore did not find NEXUS.exe.' }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("# 1. Let the running NEXUS close by itself (it quits right after starting this helper).");
        sb.AppendLine("if ($waitPid -gt 0) {");
        sb.AppendLine("  $deadline = (Get-Date).AddSeconds(12)");
        sb.AppendLine("  while ((Get-Process -Id $waitPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 200 }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("# 2. Stop any NEXUS process that runs from this app folder.");
        sb.AppendLine("for ($i = 0; $i -lt 20; $i++) {");
        sb.AppendLine("  $procs = @(Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath })");
        sb.AppendLine("  if ($procs.Count -eq 0) { break }");
        sb.AppendLine("  foreach ($p in $procs) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("  Start-Sleep -Milliseconds 250");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("# 3. Wait for NEXUS WebView2 processes to exit, so interface files unlock before the copy.");
        sb.AppendLine("if ($webViewDir) {");
        sb.AppendLine("  $deadline = (Get-Date).AddSeconds(12)");
        sb.AppendLine("  $wv = @()");
        sb.AppendLine("  do {");
        sb.AppendLine("    $wv = @(Get-CimInstance Win32_Process -Filter \"Name='msedgewebview2.exe'\" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -and ($_.CommandLine -like \"*$webViewDir*\" -or $_.CommandLine -like '*--webview-exe-name=NEXUS.exe*') })");
        sb.AppendLine("    if ($wv.Count -eq 0) { break }");
        sb.AppendLine("    Start-Sleep -Milliseconds 300");
        sb.AppendLine("  } while ((Get-Date) -lt $deadline)");
        sb.AppendLine("  foreach ($p in $wv) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("}");
        sb.AppendLine("Start-Sleep -Milliseconds 1200");
        sb.AppendLine("Log 'Old processes closed.'");
        sb.AppendLine();
        sb.AppendLine("# 4. Save the current app files so a failed or bad update can be rolled back.");
        sb.AppendLine("if ($rollbackDir) {");
        sb.AppendLine("  Log 'Saving previous version files for rollback...'");
        sb.AppendLine("  try { if (Test-Path -LiteralPath $rollbackDir) { Remove-Item -LiteralPath $rollbackDir -Recurse -Force } } catch { }");
        sb.AppendLine("  New-Item -ItemType Directory -Path $rollbackDir -Force | Out-Null");
        sb.AppendLine("  & robocopy $appDir $rollbackDir /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null");
        sb.AppendLine("  $backupCode = $LASTEXITCODE");
        sb.AppendLine("  Log \"Rollback backup robocopy exit code: $backupCode\"");
        sb.AppendLine("  if ($backupCode -lt 8 -and (Test-Path -LiteralPath (Join-Path $rollbackDir 'NEXUS.exe'))) {");
        sb.AppendLine("    try {");
        sb.AppendLine("      $meta = [ordered]@{ previousVersion = $previousVersion; createdAtUtc = (Get-Date).ToUniversalTime().ToString('o'); mode = " + PsQuote(mode) + " }");
        sb.AppendLine("      $json = $meta | ConvertTo-Json");
        sb.AppendLine("      [System.IO.File]::WriteAllText((Join-Path $rollbackDir 'rollback-meta.json'), $json, (New-Object System.Text.UTF8Encoding -ArgumentList $false))");
        sb.AppendLine("      $rollbackReady = $true");
        sb.AppendLine("    } catch { Log ('Could not write rollback metadata: ' + $_.Exception.Message) }");
        sb.AppendLine("  } else {");
        sb.AppendLine("    Log 'Rollback backup incomplete.'");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        sb.AppendLine();

        sb.AppendLine("$updateOk = $false");
        if (mode == "installer")
        {
            sb.AppendLine($"$setup = {PsQuote(downloadPath)}");
            sb.AppendLine($"$setupLog = {PsQuote(setupLog)}");
            sb.AppendLine("$setupArgs = \"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /LOG=`\"$setupLog`\"\"");
            sb.AppendLine("for ($attempt = 1; $attempt -le 2; $attempt++) {");
            sb.AppendLine("  Log \"Starting installer (attempt $attempt).\"");
            sb.AppendLine("  $p = Start-Process -FilePath $setup -ArgumentList $setupArgs -PassThru -Wait");
            sb.AppendLine("  $code = if ($p) { $p.ExitCode } else { -1 }");
            sb.AppendLine("  Log \"Installer exit code: $code\"");
            sb.AppendLine("  if ($code -eq 0) { $updateOk = $true; break }");
            sb.AppendLine("  Start-Sleep -Seconds 2");
            sb.AppendLine("}");
        }
        else
        {
            sb.AppendLine($"$sourceDir = {PsQuote(sourceDir ?? string.Empty)}");
            sb.AppendLine("for ($attempt = 1; $attempt -le 5; $attempt++) {");
            sb.AppendLine("  Log \"Copying app files (attempt $attempt).\"");
            sb.AppendLine("  & robocopy $sourceDir $appDir /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null");
            sb.AppendLine("  $code = $LASTEXITCODE");
            sb.AppendLine("  Log \"robocopy exit code: $code\"");
            sb.AppendLine("  if ($code -lt 8) { $updateOk = $true; break }");
            sb.AppendLine("  Start-Sleep -Seconds 2");
            sb.AppendLine("}");
        }

        sb.AppendLine();
        sb.AppendLine("if (-not $updateOk -and $rollbackReady) {");
        sb.AppendLine("  Restore-PreviousVersion 'Update did not complete. Restoring the previous version...'");
        sb.AppendLine("} else {");
        sb.AppendLine("  # Always start NEXUS again when the update finishes, unless setup already did.");
        sb.AppendLine("  Start-Sleep -Milliseconds 1500");
        sb.AppendLine("  $running = @(Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath })");
        sb.AppendLine("  if ($running.Count -gt 0) {");
        sb.AppendLine("    Log 'NEXUS is already running after the update.'");
        sb.AppendLine("  } elseif (Test-Path -LiteralPath $exePath) {");
        sb.AppendLine("    for ($attempt = 1; $attempt -le 3; $attempt++) {");
        sb.AppendLine("      try {");
        sb.AppendLine("        $started = Start-Process -FilePath $exePath -WorkingDirectory $appDir -PassThru");
        sb.AppendLine("        Log (\"Started NEXUS (PID \" + $started.Id + \").\")");
        sb.AppendLine("        break");
        sb.AppendLine("      } catch {");
        sb.AppendLine("        Log (\"Could not start NEXUS (attempt $attempt): \" + $_.Exception.Message)");
        sb.AppendLine("        Start-Sleep -Seconds 2");
        sb.AppendLine("      }");
        sb.AppendLine("    }");
        sb.AppendLine("  } else {");
        sb.AppendLine("    Log 'NEXUS.exe was not found after the update.'");
        sb.AppendLine("  }");
        sb.AppendLine("  if ($updateOk -and $rollbackReady) {");
        sb.AppendLine("    Log 'Waiting for the new version to settle...'");
        sb.AppendLine("    Start-Sleep -Seconds 8");
        sb.AppendLine("    $healthy = @(Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath })");
        sb.AppendLine("    if ($healthy.Count -gt 0) {");
        sb.AppendLine("      Log 'New version started OK. Rollback copy kept for manual rollback.'");
        sb.AppendLine("    } else {");
        sb.AppendLine("      Restore-PreviousVersion 'New version is not running. Restoring the previous version...'");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        sb.AppendLine("Log 'Update helper finished.'");
        return sb.ToString();
    }

    /// <summary>Points at the folder that holds a copy of the app files from before the last update.</summary>
    public static string ResolveRollbackDirectory(string? rollbackRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(rollbackRoot)
            ? Path.Combine(Path.GetTempPath(), "NEXUS-Update", "rollback")
            : rollbackRoot;
        return Path.GetFullPath(root);
    }

    /// <summary>Reads rollback metadata. Available is true only when the saved app files and metadata exist.</summary>
    public static UpdateRollbackInfo GetRollbackInfo(string? rollbackRoot = null)
    {
        var dir = ResolveRollbackDirectory(rollbackRoot);
        var info = new UpdateRollbackInfo { RollbackDirectory = dir };
        try
        {
            if (!Directory.Exists(dir) || !File.Exists(Path.Combine(dir, "NEXUS.exe"))) return info;
            var metaPath = Path.Combine(dir, "rollback-meta.json");
            if (!File.Exists(metaPath)) return info;
            var json = File.ReadAllText(metaPath);
            if (string.IsNullOrWhiteSpace(json)) return info;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return info;
            info.PreviousVersion = root.TryGetProperty("previousVersion", out var pv) ? (pv.GetString() ?? string.Empty) : string.Empty;
            info.CreatedAtUtc = root.TryGetProperty("createdAtUtc", out var ca) ? (ca.GetString() ?? string.Empty) : string.Empty;
            info.Mode = root.TryGetProperty("mode", out var m) ? (m.GetString() ?? string.Empty) : string.Empty;
            info.Available = true;
        }
        catch
        {
            info.Available = false;
        }
        return info;
    }

    /// <summary>Starts a hidden helper that restores the saved app files and starts NEXUS again.</summary>
    public static UpdateInstallResult StartRollback(
        string? rollbackRoot = null,
        string? appDirectory = null,
        string? logDirectory = null,
        int? waitForProcessId = null)
    {
        var info = GetRollbackInfo(rollbackRoot);
        if (!info.Available)
            return new UpdateInstallResult { Ok = false, Started = false, Message = "No previous version backup was found." };

        var appDir = string.IsNullOrWhiteSpace(appDirectory) ? AppContext.BaseDirectory : appDirectory;
        appDir = appDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var exePath = Path.Combine(appDir, "NEXUS.exe");
        var workDir = Path.Combine(Path.GetTempPath(), "NEXUS-Update", "rollback-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        try
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
            Directory.CreateDirectory(workDir);
            var script = BuildRollbackScript(
                info.RollbackDirectory, appDir, exePath, logDirectory, waitForProcessId ?? Environment.ProcessId);
            var scriptPath = Path.Combine(workDir, "apply-rollback.ps1");
            File.WriteAllText(scriptPath, script, new UTF8Encoding(true));
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = workDir
            };
            if (Process.Start(psi) == null)
                return new UpdateInstallResult { Ok = false, Started = false, Mode = info.Mode, Message = "Could not start the rollback helper." };
        }
        catch (Exception ex)
        {
            return new UpdateInstallResult { Ok = false, Started = false, Mode = info.Mode, Message = "Could not start the rollback: " + ex.Message };
        }

        var version = string.IsNullOrWhiteSpace(info.PreviousVersion) ? "previous" : info.PreviousVersion;
        return new UpdateInstallResult
        {
            Ok = true,
            Started = true,
            Mode = info.Mode,
            Message = $"NEXUS is going back to version {version} and will start again by itself."
        };
    }

    /// <summary>Builds the hidden manual rollback helper script. Pure string building so it can be tested.</summary>
    public static string BuildRollbackScript(
        string rollbackDir,
        string appDir,
        string exePath,
        string? logDirectory,
        int waitForProcessId)
    {
        var logFile = Path.Combine(Path.GetTempPath(), "NEXUS-Update", "rollback-helper.log");
        var appLog = string.IsNullOrWhiteSpace(logDirectory) ? string.Empty : Path.Combine(logDirectory, "rollback.log");
        var sb = new StringBuilder();

        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        sb.AppendLine($"$logFile = {PsQuote(logFile)}");
        sb.AppendLine($"$appLog = {PsQuote(appLog)}");
        sb.AppendLine("function Log([string]$msg) {");
        sb.AppendLine("  $line = ('[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg)");
        sb.AppendLine("  try { Add-Content -LiteralPath $logFile -Value $line -Encoding UTF8 } catch { }");
        sb.AppendLine("  if ($appLog) { try { Add-Content -LiteralPath $appLog -Value $line -Encoding UTF8 } catch { } }");
        sb.AppendLine("}");
        sb.AppendLine("try { if (Test-Path -LiteralPath $logFile) { Remove-Item -LiteralPath $logFile -Force } } catch { }");
        sb.AppendLine("Log 'Rollback helper started.'");
        sb.AppendLine($"$rollbackDir = {PsQuote(rollbackDir)}");
        sb.AppendLine($"$appDir = {PsQuote(appDir)}");
        sb.AppendLine($"$exePath = {PsQuote(exePath)}");
        sb.AppendLine($"$waitPid = {Math.Max(0, waitForProcessId)}");
        sb.AppendLine("if ($waitPid -gt 0) {");
        sb.AppendLine("  $deadline = (Get-Date).AddSeconds(12)");
        sb.AppendLine("  while ((Get-Process -Id $waitPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 200 }");
        sb.AppendLine("}");
        sb.AppendLine("for ($i = 0; $i -lt 20; $i++) {");
        sb.AppendLine("  $procs = @(Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath })");
        sb.AppendLine("  if ($procs.Count -eq 0) { break }");
        sb.AppendLine("  foreach ($p in $procs) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("  Start-Sleep -Milliseconds 250");
        sb.AppendLine("}");
        sb.AppendLine("Start-Sleep -Milliseconds 1500");
        sb.AppendLine("Log 'Restoring previous version files...'");
        sb.AppendLine("if (Test-Path -LiteralPath (Join-Path $rollbackDir 'NEXUS.exe')) {");
        sb.AppendLine("  & robocopy $rollbackDir $appDir /E /R:3 /W:1 /XF rollback-meta.json /NFL /NDL /NJH /NJS /NP | Out-Null");
        sb.AppendLine("  Log (\"Rollback robocopy exit code: \" + $LASTEXITCODE)");
        sb.AppendLine("} else {");
        sb.AppendLine("  Log 'Rollback copy is missing NEXUS.exe.'");
        sb.AppendLine("}");
        sb.AppendLine("Start-Sleep -Milliseconds 1000");
        sb.AppendLine("$running = @(Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath })");
        sb.AppendLine("if ($running.Count -gt 0) {");
        sb.AppendLine("  Log 'NEXUS is already running after rollback.'");
        sb.AppendLine("} elseif (Test-Path -LiteralPath $exePath) {");
        sb.AppendLine("  for ($attempt = 1; $attempt -le 3; $attempt++) {");
        sb.AppendLine("    try {");
        sb.AppendLine("      $started = Start-Process -FilePath $exePath -WorkingDirectory $appDir -PassThru");
        sb.AppendLine("      Log (\"Started previous NEXUS (PID \" + $started.Id + \").\")");
        sb.AppendLine("      break");
        sb.AppendLine("    } catch {");
        sb.AppendLine("      Log (\"Could not start NEXUS after rollback (attempt $attempt): \" + $_.Exception.Message)");
        sb.AppendLine("      Start-Sleep -Seconds 2");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        sb.AppendLine("} else {");
        sb.AppendLine("  Log 'NEXUS.exe was not found after rollback.'");
        sb.AppendLine("}");
        sb.AppendLine("Log 'Rollback helper finished.'");
        return sb.ToString();
    }

    /// <summary>PowerShell snippet that reports whether a file is validly signed, unsigned, or has a bad signature.</summary>
    public static string BuildSignatureCheckScript(string filePath)
    {
        var quoted = PsQuote(filePath ?? string.Empty);
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("try {");
        sb.AppendLine($"  $sig = Get-AuthenticodeSignature -LiteralPath {quoted}");
        sb.AppendLine("  $status = [string]$sig.Status");
        sb.AppendLine("  if ($status -eq 'Valid') { Write-Output 'SIGNED_VALID' }");
        sb.AppendLine("  elseif ($status -eq 'NotSigned') { Write-Output 'UNSIGNED' }");
        sb.AppendLine("  else { Write-Output ('SIGNED_INVALID:' + $status) }");
        sb.AppendLine("} catch { Write-Output ('CHECK_ERROR:' + $_.Exception.Message) }");
        return sb.ToString();
    }

    /// <summary>Reads the output of the signature check script. Pure parser so it can be tested.</summary>
    public static UpdateSignatureCheckResult ParseSignatureCheckOutput(string? output)
    {
        var text = (output ?? string.Empty).Trim();
        if (text.Length == 0)
            return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = "No output from signature check." };
        foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Contains("SIGNED_VALID", StringComparison.Ordinal))
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Valid, Detail = "Valid Windows signature." };
            if (line.Contains("SIGNED_INVALID", StringComparison.Ordinal))
            {
                var detail = line.StartsWith("SIGNED_INVALID:", StringComparison.Ordinal)
                    ? line["SIGNED_INVALID:".Length..].Trim()
                    : line;
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Invalid, Detail = detail };
            }
            if (line.Contains("UNSIGNED", StringComparison.Ordinal))
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unsigned, Detail = "File is not signed." };
            if (line.StartsWith("CHECK_ERROR:", StringComparison.Ordinal))
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = line["CHECK_ERROR:".Length..].Trim() };
        }
        return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = text.Length > 200 ? text[..200] : text };
    }

    /// <summary>Checks Authenticode on Windows. Invalid signatures are rejected; unsigned or unavailable checks stay allowed.</summary>
    public static UpdateSignatureCheckResult VerifyAuthenticode(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = "File not found for signature check." };
            var psi = new ProcessStartInfo("powershell.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(BuildSignatureCheckScript(filePath));
            using var process = Process.Start(psi);
            if (process == null)
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = "Could not start the signature check." };
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = "Signature check timed out." };
            }
            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(stdout)) return ParseSignatureCheckOutput(stdout);
            return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = stderr.Trim() };
        }
        catch (Exception ex)
        {
            return new UpdateSignatureCheckResult { State = UpdateSignatureState.Unknown, Detail = ex.Message };
        }
    }

    private static string CurrentAssemblyVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    private static string PsQuote(string value) => "'" + (value ?? string.Empty).Replace("'", "''") + "'";

    private static UpdateInstallResult Fail(string message, string mode) =>
        new() { Ok = false, Started = false, Mode = mode, Message = message };

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
