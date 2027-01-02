# Tests, publishes and packages NEXUS into dist\NEXUS-Setup.exe and dist\NEXUS-Portable.zip (runs without installation).
# Packages that differ from the lock files stop the build. The list of parts goes to dist\NEXUS-sbom.json and into both packages.
# With a certificate (see build\sign.ps1) all programs of NEXUS are signed. Without one the build says NOT SIGNED.
# dist\NEXUS-update.json lets installed copies update themselves (see build\sign-update.ps1). Upload it with every release.
# Needs the .NET 10 SDK and Inno Setup 6, from .tools (see docs/BUILDING.md) or installed on the PC.
param([string]$Version = '1.2.0', [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (Test-Path "$root\.tools\dotnet\dotnet.exe") { $env:DOTNET_ROOT = "$root\.tools\dotnet"; $env:PATH = "$env:DOTNET_ROOT;$env:PATH"; $env:NUGET_PACKAGES = "$root\.tools\nuget" }
# DOTNET_CLI_HOME below would also move the packages, and then build.ps1 and security.ps1 look in different places.
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = "$env:USERPROFILE\.nuget\packages" }
# Keeps the SDK from adding a developer certificate and first-run files to the user profile.
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_HOME = "$root\.artifacts\home"
function Invoke-Checked([scriptblock]$Command) { & $Command; if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code $LASTEXITCODE" } }

$publish = "$root\.artifacts\publish"
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
Invoke-Checked { dotnet restore "$root\Nexus.slnx" --locked-mode --nologo -v q }
Invoke-Checked { powershell -NoProfile -ExecutionPolicy Bypass -File "$root\build\security.ps1" -Version $Version }
if (-not $SkipTests) {
    Invoke-Checked { dotnet build "$root\tests\Nexus.Tests" -c Release --nologo -v q }
    Invoke-Checked { dotnet test "$root\tests\Nexus.Tests" -c Release --no-build --nologo }
}
# The programs share one folder and one copy of the runtime, so users need nothing preinstalled.
foreach ($p in 'Nexus.Service', 'Nexus.App', 'Nexus.BrowserBridge') {
    Invoke-Checked { dotnet publish "$root\src\$p" -c Release -r win-x64 --self-contained -p:Version=$Version -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=en -o $publish --nologo -v q }
}
& "$root\build\sign.ps1" -Folder $publish
New-Item -ItemType Directory -Force "$publish\licenses" | Out-Null
Copy-Item "$root\third_party\wintun\LICENSE.txt" "$publish\licenses\wintun.txt"
Copy-Item "$root\third_party\wireguard-nt\LICENSE.txt" "$publish\licenses\wireguard-nt.txt"
Copy-Item "$root\LICENSE" "$publish\licenses\NEXUS.txt"
Copy-Item "$root\docs\THIRD-PARTY.md" "$publish\licenses\THIRD-PARTY.md"
Copy-Item "$root\dist\NEXUS-sbom.json" "$publish\licenses\NEXUS-sbom.json"

$iscc = @("$root\.tools\inno\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found.' }
# The setup program signs itself and the uninstaller in it.
$sign = if ($env:NEXUS_SIGN_THUMBPRINT) { '/DSign', "/Snexus=powershell.exe -NoProfile -ExecutionPolicy Bypass -File `$q$root\build\sign.ps1`$q `$f" } else { @() }
Invoke-Checked { & $iscc /Qp @sign "/DVersion=$Version" "/DFileVersion=$(($Version -split '-')[0])" "/DSource=$publish" "$root\installer\nexus.iss" }
$out = Get-Item "$root\dist\NEXUS-Setup.exe"
"{0}  {1:N1} MB  SHA-256 {2}" -f $out.FullName, ($out.Length / 1MB), (Get-FileHash $out).Hash
& "$root\build\sign-update.ps1" -Version $Version
& "$root\build\portable.ps1" -Publish $publish
