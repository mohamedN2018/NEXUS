# Makes dist\NEXUS-Portable.zip from the published files, and dist\NEXUS-Portable to try it. Called by build\build.ps1.
# A copy in dist that was used already keeps its program and its data; the ZIP is new in any case.
param([string]$Publish = "$(Split-Path $PSScriptRoot)\.artifacts\publish")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $out = "$root\.artifacts\portable\NEXUS-Portable"; $try = "$root\dist\NEXUS-Portable"; $zip = "$try.zip"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
if (Test-Path $zip) { Remove-Item -Force $zip }
New-Item -ItemType Directory -Force $out, "$root\dist" | Out-Null
Copy-Item $Publish "$out\app" -Recurse

# One program to open, and hundreds of files out of sight: the .NET starter holds the path of its program in a fixed
# field of 1024 bytes. There "Nexus.dll" becomes "app\Nexus.dll".
$bytes = [IO.File]::ReadAllBytes("$out\app\Nexus.exe"); $text = [Text.Encoding]::GetEncoding(28591).GetString($bytes)
$at = $text.IndexOf("Nexus.dll`0`0`0`0", [StringComparison]::Ordinal)
if ($at -lt 0 -or $text.IndexOf("Nexus.dll`0`0`0`0", $at + 1, [StringComparison]::Ordinal) -ge 0) { throw 'The path in Nexus.exe was not found.' }
$new = [Text.Encoding]::ASCII.GetBytes('app\Nexus.dll'); [Array]::Copy($new, 0, $bytes, $at, $new.Length)
[IO.File]::WriteAllBytes("$out\NEXUS.exe", $bytes)
Remove-Item "$out\app\Nexus.exe"
& "$root\build\sign.ps1" "$out\NEXUS.exe" # Again, because its content is another one now.

[IO.File]::WriteAllText("$out\app\portable.txt", "This file makes NEXUS run without installation. Do not delete it.`r`n")
Copy-Item "$root\docs\PORTABLE.txt" "$out\READ ME.txt"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, 'Optimal', $true)
"{0}  {1:N1} MB  SHA-256 {2}" -f $zip, ((Get-Item $zip).Length / 1MB), (Get-FileHash $zip).Hash
if (Test-Path "$try\Data") { "$try was used, so it stays as it is." }
else { if (Test-Path $try) { Remove-Item -Recurse -Force $try }; Copy-Item $out $try -Recurse }
