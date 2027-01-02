param(
    [string]$Version = "",
    [switch]$SkipPublish,
    [switch]$SkipSign,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)
# Builds dist\NEXUS-Setup-<version>.exe with Inno Setup 6.
# Requires publish\NEXUS (built automatically unless -SkipPublish) and ISCC.exe.
# Optional Authenticode signing uses scripts\sign.ps1 when a certificate is configured
# (WINDOWS_CERT_BASE64 + WINDOWS_CERT_PASSWORD or WINDOWS_CERT_THUMBPRINT).
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $csproj = Join-Path $root "src\Nexus.App\Nexus.App.csproj"
    if (-not $Version) {
        $m = Select-String -Path $csproj -Pattern "<Version>([^<]+)</Version>" | Select-Object -First 1
        $Version = if ($m) { $m.Matches[0].Groups[1].Value } else { "0.20.0" }
    }

    $publishDir = Join-Path $root "publish\NEXUS"
    if (-not $SkipPublish) {
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        if (-not $dotnet) { throw "dotnet SDK not found. Install .NET 10 SDK first." }
        & $dotnet.Source publish (Join-Path $root "src\Nexus.App\Nexus.App.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishReadyToRun=false -p:DebugType=none -p:DebugSymbols=false -o $publishDir
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
    }
    if (-not (Test-Path (Join-Path $publishDir "NEXUS.exe"))) {
        throw "publish\NEXUS\NEXUS.exe is missing. Run a publish build first."
    }

    $signScript = Join-Path $PSScriptRoot "sign.ps1"
    if (-not $SkipSign -and (Test-Path -LiteralPath $signScript)) {
        & $signScript -Files @((Join-Path $publishDir "NEXUS.exe"), (Join-Path $publishDir "NEXUS.dll")) -TimestampUrl $TimestampUrl
    }

    $candidates = @(
        $env:ISCC,
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 7\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe")
    )
    $iscc = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $iscc) {
        $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($cmd) { $iscc = $cmd.Source }
    }
    if (-not $iscc) {
        throw "Inno Setup (ISCC.exe) not found. Install Inno Setup 6 or 7 from https://jrsoftware.org/isdl.php or set the ISCC environment variable to ISCC.exe."
    }

    New-Item -ItemType Directory -Force -Path (Join-Path $root "dist") | Out-Null
    & $iscc "/DMyAppVersion=$Version" (Join-Path $root "installer\NEXUS.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compile failed." }

    $out = Join-Path $root "dist\NEXUS-Setup-$Version.exe"
    if (-not (Test-Path $out)) { throw "Installer was not created at $out" }
    if (-not $SkipSign -and (Test-Path -LiteralPath $signScript)) {
        & $signScript -Files @($out) -TimestampUrl $TimestampUrl
    }
    $mb = [Math]::Round(((Get-Item $out).Length / 1MB), 1)
    Write-Host "Installer ready: $out ($mb MB)"
}
finally {
    Pop-Location
}
