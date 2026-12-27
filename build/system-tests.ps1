# Runs the system tests with administrator rights (one UAC prompt). They change this PC's network briefly and restore it.
param([string]$Filter = '', [string]$Configuration = 'Debug')
$root = Split-Path $PSScriptRoot
$bin = "$root\tests\Nexus.SystemTests\bin\x64\$Configuration\net10.0-windows10.0.22000.0"
$out = "$root\.artifacts\system"
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item "$out\report.txt" -ErrorAction SilentlyContinue
$cmd = "`$env:DOTNET_ROOT='$root\.tools\dotnet'; & '$bin\Nexus.SystemTests.exe' '$out' '$Filter' *> '$out\console.txt'; exit `$LASTEXITCODE"
$p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd)))
$p.WaitForExit()
Get-Content "$out\report.txt" -ErrorAction SilentlyContinue
if (-not (Test-Path "$out\report.txt")) { Get-Content "$out\console.txt" -ErrorAction SilentlyContinue }
"exit code $($p.ExitCode)"
