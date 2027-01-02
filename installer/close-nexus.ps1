$ErrorActionPreference = 'SilentlyContinue'

# Give a running NEXUS a moment to close by itself, then close leftovers.
$deadline = (Get-Date).AddSeconds(8)
while ((Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
    Start-Sleep -Milliseconds 250
}
Get-Process -Name 'NEXUS' -ErrorAction SilentlyContinue | ForEach-Object {
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}

# WebView2 can keep interface files locked for a few seconds. Wait for the
# WebView2 processes that belong to NEXUS, then stop any that are left.
$deadline = (Get-Date).AddSeconds(12)
$wv = @()
do {
    $wv = @(Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" -ErrorAction SilentlyContinue | Where-Object {
        $_.CommandLine -and ($_.CommandLine -like '*\NEXUS\WebView2*' -or $_.CommandLine -like '*--webview-exe-name=NEXUS.exe*')
    })
    if ($wv.Count -eq 0) { break }
    Start-Sleep -Milliseconds 300
} while ((Get-Date) -lt $deadline)
foreach ($p in $wv) {
    Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
}

Start-Sleep -Milliseconds 1200
exit 0
