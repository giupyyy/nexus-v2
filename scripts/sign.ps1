param(
    [Parameter(Position = 0)]
    [string[]]$Files = @(),
    [string]$TimestampUrl = "http://timestamp.digicert.com",
    [switch]$Require,
    [switch]$AllowFailure
)
# Optional Authenticode signing helper for NEXUS builds.
# Configure one of these in the environment (or GitHub Actions secrets):
#   WINDOWS_CERT_BASE64 + WINDOWS_CERT_PASSWORD  -> base64-encoded .pfx certificate
#   WINDOWS_CERT_THUMBPRINT                     -> certificate thumbprint in the Windows cert store
# When no certificate is configured, the script skips signing and exits successfully.
$ErrorActionPreference = "Stop"

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $roots = @(
        (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"),
        (Join-Path $env:ProgramFiles "Windows Kits\10\bin"),
        (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\8.1\bin")
    )
    foreach ($root in $roots) {
        if (-not $root -or -not (Test-Path -LiteralPath $root)) { continue }
        $found = Get-ChildItem -LiteralPath $root -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "\\x64\\signtool\.exe$" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    return $null
}

function Test-Signature([string]$Path) {
    try {
        $sig = Get-AuthenticodeSignature -LiteralPath $Path
        return ($sig.Status -eq "Valid")
    }
    catch {
        return $false
    }
}

$certBase64 = [string]$env:WINDOWS_CERT_BASE64
$certPassword = [string]$env:WINDOWS_CERT_PASSWORD
$thumbprint = [string]$env:WINDOWS_CERT_THUMBPRINT
$usePfx = -not [string]::IsNullOrWhiteSpace($certBase64)
$useThumbprint = (-not $usePfx) -and (-not [string]::IsNullOrWhiteSpace($thumbprint))

if (-not $usePfx -and -not $useThumbprint) {
    $msg = "Code signing skipped: no certificate configured. Set WINDOWS_CERT_BASE64 + WINDOWS_CERT_PASSWORD, or WINDOWS_CERT_THUMBPRINT, to sign NEXUS builds."
    if ($Require) { throw $msg }
    Write-Warning $msg
    return
}

$targets = New-Object System.Collections.Generic.List[string]
foreach ($file in @($Files)) {
    if ([string]::IsNullOrWhiteSpace($file)) { continue }
    try { $full = [System.IO.Path]::GetFullPath($file) } catch { continue }
    if (Test-Path -LiteralPath $full -PathType Leaf) {
        if (-not $targets.Contains($full)) { $targets.Add($full) }
    }
    else {
        Write-Warning "Signing skipped missing file: $full"
    }
}
if ($targets.Count -eq 0) {
    $msg = "Code signing skipped: none of the requested files exist."
    if ($Require) { throw $msg }
    Write-Warning $msg
    return
}

$signtool = Find-SignTool
if (-not $signtool) {
    $msg = "Code signing skipped: signtool.exe was not found. Install the Windows SDK or add signtool.exe to PATH."
    if ($Require) { throw $msg }
    Write-Warning $msg
    return
}

$tempPfx = $null
try {
    $commonArgs = @("sign", "/fd", "SHA256", "/td", "SHA256", "/tr", $TimestampUrl, "/d", "NEXUS")
    if ($usePfx) {
        $tempPfx = Join-Path ([System.IO.Path]::GetTempPath()) ("nexus-sign-" + [Guid]::NewGuid().ToString("N") + ".pfx")
        [System.IO.File]::WriteAllBytes($tempPfx, [Convert]::FromBase64String($certBase64))
        $commonArgs += @("/f", $tempPfx, "/p", $certPassword)
    }
    else {
        $commonArgs += @("/sha1", $thumbprint.Trim())
    }

    foreach ($target in $targets) {
        Write-Host "Signing $target ..."
        & $signtool @commonArgs $target
        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed for $target (exit code $LASTEXITCODE)."
        }
        if (-not (Test-Signature $target)) {
            $status = (Get-AuthenticodeSignature -LiteralPath $target).Status
            throw "Signature check failed for $target (status: $status)."
        }
        Write-Host "Signed and verified: $target"
    }
}
catch {
    if ($AllowFailure) {
        Write-Warning ("Code signing failed but was allowed: " + $_.Exception.Message)
        return
    }
    throw
}
finally {
    if ($tempPfx -and (Test-Path -LiteralPath $tempPfx)) {
        try { Remove-Item -LiteralPath $tempPfx -Force } catch { }
    }
}
