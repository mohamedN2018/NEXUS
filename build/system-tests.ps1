# Runs the system tests with administrator rights (one UAC prompt). They change this PC's network briefly and restore it.
# -Service names another Nexus.Service.exe to test, for example the one of the finished package in .artifacts\publish.
# -LineMbit is the real download speed of the line. The automation test needs it, and takes 20 when it is not given.
param([string]$Filter = '', [string]$Configuration = 'Debug', [string]$Service = '', [int]$LineMbit = 0)
$root = Split-Path $PSScriptRoot
# Solution and project builds write to different folders. An old copy in the other one must not be tested by mistake.
$exe = Get-Item "$root\tests\Nexus.SystemTests\bin\x64\$Configuration\net10.0-windows10.0.22000.0\Nexus.SystemTests.dll", "$root\tests\Nexus.SystemTests\bin\$Configuration\net10.0-windows10.0.22000.0\Nexus.SystemTests.dll" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $exe) { 'Build the solution first.'; exit 1 }
$bin = $exe.DirectoryName
$newer = Get-ChildItem "$root\tests\Nexus.SystemTests" -Filter *.cs | Where-Object LastWriteTime -gt $exe.LastWriteTime
if ($newer) { "Build the solution first: $($newer.Name -join ', ') changed after the last build."; exit 1 }
$out = "$root\.artifacts\system"
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item "$out\report.txt", "$out\console.txt" -ErrorAction SilentlyContinue # Never show the results of an earlier run.
$cmd = "`$env:DOTNET_ROOT='$root\.tools\dotnet'; $(if ($LineMbit -gt 0) { "`$env:NEXUS_LINE_MBIT='$LineMbit'; " })& '$bin\Nexus.SystemTests.exe' '$out' '$(if ($Filter) { $Filter } else { '*' })' $(if ($Service) { "'$((Resolve-Path $Service).Path)'" }) *> '$out\console.txt'; exit `$LASTEXITCODE"
try { $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))) -ErrorAction Stop }
catch { "NOT RUN: $($_.Exception.Message)"; exit 1 }
$p.WaitForExit()
Get-Content "$out\report.txt" -ErrorAction SilentlyContinue
if (-not (Test-Path "$out\report.txt")) { Get-Content "$out\console.txt" -ErrorAction SilentlyContinue }
"exit code $($p.ExitCode)"
