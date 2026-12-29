# Updates the NEXUS that is installed on this PC to dist\NEXUS-Setup.exe and keeps its data. One UAC prompt.
# The data is copied first to C:\ProgramData\NEXUS-backup-<version>-<time>, which only administrators can read.
param([switch]$Elevated)
$root = Split-Path $PSScriptRoot
$out = "$root\.artifacts\update"
$app = "$env:ProgramFiles\NEXUS"
if (-not $Elevated) {
    New-Item -ItemType Directory -Force $out | Out-Null
    Remove-Item "$out\report.txt" -ErrorAction SilentlyContinue # Never show the result of an earlier run.
    try { $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated' -ErrorAction Stop }
    catch { "NOT RUN: $($_.Exception.Message)"; exit 1 }
    $p.WaitForExit()
    Get-Content "$out\report.txt"
    # Started from here, so that the window does not get administrator rights.
    if ($p.ExitCode -eq 0) { Start-Process "$app\Nexus.exe" }
    exit $p.ExitCode
}

function Write-Line($t) { Add-Content "$out\report.txt" $t -Encoding utf8 }
function Test-That($name, [bool]$ok, $detail = '') { if (-not $ok) { $script:failed++ }; Write-Line ("{0}  {1}  {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $detail) }
function Get-Dns { (Get-DnsClientServerAddress | Sort-Object InterfaceIndex, AddressFamily | ForEach-Object { "$($_.InterfaceIndex)/$($_.AddressFamily)=$($_.ServerAddresses -join ',')" }) -join ' ' }
function Get-Version { (Get-Item "$app\Nexus.exe" -ErrorAction SilentlyContinue).VersionInfo.ProductVersion -replace '\+.*' }
$script:failed = 0; $data = "$env:ProgramData\NEXUS"
try {
    $old = Get-Version; $before = (Get-FileHash "$app\Nexus.dll" -ErrorAction SilentlyContinue).Hash
    if (-not $old -or -not (Test-Path $data)) { Write-Line 'NEXUS is not installed here. Run dist\NEXUS-Setup.exe instead.'; exit 2 }
    $dns = Get-Dns
    $backup = "$env:ProgramData\NEXUS-backup-$old-$(Get-Date -Format yyyyMMdd-HHmm)"
    # The service is stopped first, so that the copy of the database is complete. The log says more than a silent failure.
    & "$app\Nexus.exe" --exit | Out-Null
    & "$app\Nexus.Service.exe" --stop | Out-Null
    [void](New-Item -ItemType Directory $backup)
    icacls $backup /inheritance:r /grant '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null # Before any data is in it.
    robocopy $data $backup /E /COPYALL /R:2 /W:1 /NP "/LOG:$out\backup.log" | Out-Null
    $copied = $LASTEXITCODE -lt 8 -and (Test-Path "$backup\nexus.db") -and (Get-FileHash "$backup\nexus.db").Hash -eq (Get-FileHash "$data\nexus.db").Hash
    Test-That 'data copied' $copied $backup
    if (-not $copied) { Start-Service NEXUS; exit 1 } # Nothing has been replaced yet.

    $p = Start-Process "$root\dist\NEXUS-Setup.exe" -PassThru -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$out\update.log`""
    [void]$p.Handle
    $done = $p.WaitForExit(180000)
    Test-That 'setup finished' ($done -and $p.ExitCode -eq 0) $(if ($done) { "exit $($p.ExitCode)" } else { 'timeout' })
    for ($i = 0; $i -lt 60 -and (Get-Service NEXUS -ErrorAction SilentlyContinue).Status -ne 'Running'; $i++) { Start-Sleep -Milliseconds 500 }
    Start-Sleep 3
    Test-That 'service is running' ((Get-Service NEXUS -ErrorAction SilentlyContinue).Status -eq 'Running')
    Test-That 'new files are in place' ((Get-FileHash "$app\Nexus.dll").Hash -ne $before) "$old -> $(Get-Version)"
    Test-That 'old database was kept as a copy' (Test-Path "$backup\nexus.db")
    Test-That 'DNS settings are as before' ((Get-Dns) -eq $dns)
} catch { Test-That 'no script error' $false "$_ line $($_.InvocationInfo.ScriptLineNumber)" }
Write-Line "$script:failed failed"
exit $script:failed
