# Checks what NEXUS is made of, and writes the list of parts to dist\NEXUS-sbom.json (CycloneDX 1.6).
# 1 known weaknesses in packages, 2 secrets and personal data in the files and the history of Git, 3 licences, 4 drivers.
# Changes nothing. Asks only nuget.org, for the list of known weaknesses.
param([string]$Version = '1.2.0')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $bad = @()
if (Test-Path "$root\.tools\dotnet\dotnet.exe") { $env:DOTNET_ROOT = "$root\.tools\dotnet"; $env:PATH = "$env:DOTNET_ROOT;$env:PATH"; $env:NUGET_PACKAGES = "$root\.tools\nuget" }
# DOTNET_CLI_HOME below would also move the packages, and then build.ps1 and security.ps1 look in different places.
if (-not $env:NUGET_PACKAGES) { $env:NUGET_PACKAGES = "$env:USERPROFILE\.nuget\packages" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_HOME = "$root\.artifacts\home"
$packages = $env:NUGET_PACKAGES

# 1. Known weaknesses, also in packages that other packages bring along.
$json = & dotnet list "$root\Nexus.slnx" package --vulnerable --include-transitive --format json
if ($LASTEXITCODE -ne 0) { throw "The packages could not be checked:`n$json" }
$report = ($json -join "`n") | ConvertFrom-Json
if (@($report.projects).Count -lt 17) { throw 'Not every project was checked.' }
foreach ($p in $report.projects) { foreach ($f in $p.frameworks) { foreach ($k in @($f.topLevelPackages) + @($f.transitivePackages)) { if ($k) { $bad += "Known weakness: $($k.id) $($k.resolvedVersion) in $(Split-Path $p.path -Leaf)" } } } }
"Packages    $(@($report.projects).Count) projects checked"

# 2. Secrets. Only the place is shown, never the text. A finding in the history stays public to everybody with the repository.
$patterns = '-----BEGIN [A-Z ]*PRIVATE KEY-----', '(PrivateKey|PresharedKey) *= *[A-Za-z0-9+/]{43}=', 'AKIA[0-9A-Z]{16}', 'gh[pousr]_[A-Za-z0-9]{36}', 'github_pat_[A-Za-z0-9_]{60}', 'xox[baprs]-[A-Za-z0-9-]{20}', 'sk-[A-Za-z0-9_-]{32}', 'eyJ[A-Za-z0-9_-]{15,}\.eyJ[A-Za-z0-9_-]{15,}\.', '://[^/ :@{}$<>]+:[^/ :@{}$<>]{6,}@'
$all = ($patterns -join '|') # No double quotes: Windows PowerShell loses them on the way to Git.
# Made for tests: their values protect nothing.
$known = '^(tests/|server/)' # The folder server/ exists only in the history, with samples for its tests.
Push-Location $root
try {
    $now = @(& git grep -nIE -e $all -- . ':!build/security.ps1' | ForEach-Object { ($_ -split ':', 3)[0..1] -join ':' })
    if ($LASTEXITCODE -gt 1) { throw 'The files could not be searched.' }
    foreach ($h in $now) { if ($h -notmatch $known) { $bad += "Possible secret: $h" } }
    $past = @(& git log --all --format='commit %h' --name-only -G $all --extended-regexp -- . ':!build/security.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'The history could not be searched.' }
    $commit = ''; foreach ($l in $past) { if ($l -match '^commit (.+)') { $commit = $Matches[1] } elseif ($l -and $l -notmatch $known) { $bad += "Possible secret in the history: $commit $l" } }
    $tracked = @(& git ls-files | Where-Object { $_ -notlike '*.example' -and $_ -match '(^|/)(\.env(\..*)?|id_[a-z0-9]+|.*\.(pfx|p12|key|pem))$' })
    foreach ($t in $tracked) { $bad += "This kind of file does not belong in Git: $t" }
    # Personal data of whoever builds: found out here and never written down. A finding names only the kind.
    $mine = [ordered]@{ 'account name' = $env:USERNAME; 'e-mail address' = (& git config user.email); 'name of this PC' = $env:COMPUTERNAME }
    Get-DnsClientServerAddress -AddressFamily IPv4 | ForEach-Object { $_.ServerAddresses } | Where-Object { $_ -match '^(192\.168|10|172\.(1[6-9]|2\d|3[01]))\.' } | Sort-Object -Unique | ForEach-Object { $mine["DNS server $($mine.Count - 2)"] = $_ }
    foreach ($k in @($mine.Keys)) {
        if (-not $mine[$k] -or $mine[$k].Length -lt 5) { continue }
        foreach ($f in @(& git grep -lIiFw -e $mine[$k] -- .)) { $bad += "Personal data ($k): $f" }
        if ($LASTEXITCODE -gt 1) { throw 'The files could not be searched.' }
    }
    foreach ($f in @(& git grep -lIiE -e 'C:[\\/]+Users[\\/]+[a-z0-9]+[\\/]' -- . ':!tests')) { $bad += "Path of an account: $f" }
} finally { Pop-Location }
"Personal    $($mine.Count) kinds of data searched"
"Secrets     $($now.Count) places match, all others than tests are listed below"

# 3. Parts and licences of what is shipped, from the lock files.
$allowed = 'MIT', 'Apache-2.0', 'BSD-3-Clause', 'BSD-2-Clause'; $parts = @{}
foreach ($p in 'Nexus.Service', 'Nexus.App', 'Nexus.BrowserBridge') {
    $lock = Get-Content "$root\src\$p\packages.lock.json" -Raw | ConvertFrom-Json
    foreach ($f in $lock.dependencies.PSObject.Properties) { foreach ($d in $f.Value.PSObject.Properties) { if ($d.Value.type -ne 'Project') { $parts["$($d.Name)|$($d.Value.resolved)"] = $d.Value.contentHash } } }
}
$components = foreach ($k in $parts.Keys | Sort-Object) {
    $name, $v = $k -split '\|'; $spec = "$packages\$($name.ToLowerInvariant())\$v\$($name.ToLowerInvariant()).nuspec"
    if (-not (Test-Path $spec)) { throw "$name $v is not restored." }
    $m = ([xml](Get-Content $spec -Raw)).package.metadata; $l = if ($m.license -and $m.license.type -eq 'expression') { $m.license.'#text' } else { '' }
    if ($allowed -notcontains $l) { $bad += "Check the licence of $name $v ($(if ($l) { $l } else { 'not stated as a name' }))" }
    [ordered]@{ type = 'library'; name = $name; version = $v; purl = "pkg:nuget/$name@$v"; hashes = @(@{ alg = 'SHA-512'; content = -join ([Convert]::FromBase64String($parts[$k]) | ForEach-Object { $_.ToString('x2') }) }); licenses = @(@{ license = @{ id = $l } }) }
}
$runtime = ((& dotnet --list-runtimes) -match '^Microsoft\.NETCore\.App 10\.' | Select-Object -Last 1) -replace '^\S+ (\S+).*', '$1'
$components = @($components) + [ordered]@{ type = 'framework'; name = '.NET with Windows Desktop'; version = $runtime; licenses = @(@{ license = @{ id = 'MIT' } }) }

# 4. The drivers must be the unchanged, signed files that the program expects.
$source = Get-Content "$root\src\Nexus.Engine.Vpn\NativeLibraries.cs" -Raw
foreach ($d in @('wintun\wintun.dll', '0.14.1'), @('wireguard-nt\wireguard.dll', '1.1')) {
    $file = "$root\third_party\$($d[0])"; $hash = (Get-FileHash $file).Hash; $s = Get-AuthenticodeSignature $file
    if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'WireGuard LLC') { $bad += "Signature of $($d[0]): $($s.Status)" }
    if ($source -notmatch $hash) { $bad += "$($d[0]) is not the file that the program expects" }
    $components += [ordered]@{ type = 'library'; name = Split-Path $d[0] -Leaf; version = $d[1]; hashes = @(@{ alg = 'SHA-256'; content = $hash.ToLowerInvariant() }); licenses = @(@{ license = @{ name = 'Prebuilt Binaries License' } }) }
}
"Drivers     checked"

$bom = [ordered]@{ bomFormat = 'CycloneDX'; specVersion = '1.6'; version = 1; metadata = [ordered]@{ timestamp = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'); component = [ordered]@{ type = 'application'; name = 'NEXUS'; version = $Version } }; components = $components }
New-Item -ItemType Directory -Force "$root\dist" | Out-Null
[IO.File]::WriteAllText("$root\dist\NEXUS-sbom.json", ($bom | ConvertTo-Json -Depth 8))
"Parts       $(@($components).Count) in dist\NEXUS-sbom.json"
if ($bad.Count -gt 0) { $bad | Sort-Object -Unique | ForEach-Object { "PROBLEM     $_" }; exit 1 }
'No problem found.'
