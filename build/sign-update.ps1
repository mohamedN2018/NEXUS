# Makes dist\NEXUS-update.json: version, size and SHA-256 of dist\NEXUS-Setup.exe, signed with the update key of the publisher.
# Installed copies of NEXUS install only what this key has signed. It must be uploaded with every release.
#   build\sign-update.ps1 -Version 1.0.0      signs; says so and goes on if this PC has no key
#   build\sign-update.ps1 -NewKey             makes the key once and shows its public part for src\Nexus.Domain\Release.cs
#   build\sign-update.ps1 -Backup <file>      copies the key into a file that a password protects
#   build\sign-update.ps1 -Restore <file>     brings it back on another PC
# The key lies in %APPDATA%\NEXUS-release, protected by Windows for this user, and never in the repository. Whoever loses it
# cannot update installed copies any more, so keep a backup in another place.
param([string]$Version, [string]$Setup, [string]$Out, [switch]$NewKey, [string]$Backup, [string]$Restore)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Add-Type -AssemblyName System.Core, System.Security
$store = "$env:APPDATA\NEXUS-release\update-key.dat"
$user = [Security.Cryptography.DataProtectionScope]::CurrentUser

function Save-Key([byte[]]$blob) {
    if (Test-Path $store) { throw "There is a key already: $store" }
    New-Item -ItemType Directory -Force (Split-Path $store) | Out-Null
    [IO.File]::WriteAllBytes($store, [Security.Cryptography.ProtectedData]::Protect($blob, $null, $user))
}
function Read-Key { [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($store), $null, $user) }
function Get-Cipher([string]$file, [byte[]]$salt) {
    $p = Read-Host "Password for $file" -AsSecureString
    $text = [Net.NetworkCredential]::new('', $p).Password
    if ($text.Length -lt 12) { throw 'At least 12 characters.' }
    $d = [Security.Cryptography.Rfc2898DeriveBytes]::new($text, $salt, 600000, [Security.Cryptography.HashAlgorithmName]::SHA256)
    $a = [Security.Cryptography.Aes]::Create(); $a.Key = $d.GetBytes(32); $a.IV = $d.GetBytes(16); $a
}
# The magic number and the length come first, then X and Y.
function Get-Public([Security.Cryptography.CngKey]$k) { $b = $k.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob); [Convert]::ToBase64String($b, 8, 64) }

if ($NewKey) {
    $p = New-Object Security.Cryptography.CngKeyCreationParameters; $p.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    $k = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $null, $p)
    Save-Key $k.Export([Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
    "Public key  $(Get-Public $k)"
    exit 0
}
if ($Backup) {
    $salt = New-Object byte[] 16; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($salt)
    $a = Get-Cipher $Backup $salt; $blob = Read-Key
    [IO.File]::WriteAllBytes($Backup, $salt + $a.CreateEncryptor().TransformFinalBlock($blob, 0, $blob.Length)); "Saved       $Backup"; exit 0
}
if ($Restore) {
    $all = [IO.File]::ReadAllBytes($Restore); $a = Get-Cipher $Restore $all[0..15]
    $blob = $a.CreateDecryptor().TransformFinalBlock($all, 16, $all.Length - 16)
    Save-Key $blob; "Restored    public key $(Get-Public ([Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)))"; exit 0
}

if (-not $Setup) { $Setup = "$root\dist\NEXUS-Setup.exe" }
if (-not $Out) { $Out = "$root\dist\NEXUS-update.json" }
if (Test-Path $Out) { Remove-Item $Out }
if (-not (Test-Path $store)) { 'NO UPDATE FILE: this PC has no update key, so installed copies cannot install this version by themselves.'; exit 0 }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { 'NO UPDATE FILE: only finished versions such as 1.2.3 are offered.'; exit 0 }
$k = [Security.Cryptography.CngKey]::Import((Read-Key), [Security.Cryptography.CngKeyBlobFormat]::EccPrivateBlob)
$expected = [regex]::Match([IO.File]::ReadAllText("$root\src\Nexus.Domain\Release.cs"), 'PublicKey = "([^"]+)"').Groups[1].Value
if ((Get-Public $k) -ne $expected) { throw 'The key on this PC is not the one that NEXUS expects.' }
$data = [Text.Encoding]::UTF8.GetBytes((@{ version = $Version; file = 'NEXUS-Setup.exe'; size = (Get-Item $Setup).Length; sha256 = (Get-FileHash $Setup -Algorithm SHA256).Hash } | ConvertTo-Json -Compress))
$ec = New-Object Security.Cryptography.ECDsaCng $k; $ec.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
$json = @{ data = [Convert]::ToBase64String($data); signature = [Convert]::ToBase64String($ec.SignData($data)) } | ConvertTo-Json -Compress
[IO.File]::WriteAllText($Out, $json)
"Update file $Out for $Version"
