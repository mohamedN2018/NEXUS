# Runs the system tests with administrator rights (one UAC prompt). They change this PC's network briefly and restore it.
# -Service names another Nexus.Service.exe to test, for example the one of the finished package in .artifacts\publish.
param([string]$Filter = '', [string]$Configuration = 'Debug', [string]$Service = '')
$root = Split-Path $PSScriptRoot
$bin = "$root\tests\Nexus.SystemTests\bin\x64\$Configuration\net10.0-windows10.0.22000.0"
$out = "$root\.artifacts\system"
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item "$out\report.txt", "$out\console.txt" -ErrorAction SilentlyContinue # Never show the results of an earlier run.
$cmd = "`$env:DOTNET_ROOT='$root\.tools\dotnet'; & '$bin\Nexus.SystemTests.exe' '$out' '$Filter' $(if ($Service) { "'$((Resolve-Path $Service).Path)'" }) *> '$out\console.txt'; exit `$LASTEXITCODE"
try { $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))) -ErrorAction Stop }
catch { "NOT RUN: $($_.Exception.Message)"; exit 1 }
$p.WaitForExit()
Get-Content "$out\report.txt" -ErrorAction SilentlyContinue
if (-not (Test-Path "$out\report.txt")) { Get-Content "$out\console.txt" -ErrorAction SilentlyContinue }
"exit code $($p.ExitCode)"
