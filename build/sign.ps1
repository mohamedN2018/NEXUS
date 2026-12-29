# Signs files of NEXUS with a time stamp, and checks the result. Files that others made and signed stay as they are.
#   build\sign.ps1 file1 file2 …     signs these files
#   build\sign.ps1 -Folder <folder>  signs every Nexus*.exe and Nexus*.dll in it
# The certificate is found by its thumbprint in NEXUS_SIGN_THUMBPRINT. With Certum it is in the store of Windows while
# SimplySign Desktop is signed in, and the key never leaves Certum. No thumbprint: nothing is signed, and that is said.
# -Pfx <file> is only for trying the steps with a certificate that nobody trusts.
param([Parameter(ValueFromRemainingArguments)][string[]]$File, [string]$Folder, [string]$Pfx, [string]$TimeServer = 'http://time.certum.pl')
$ErrorActionPreference = 'Stop'
if ($Pfx) { $cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2 $Pfx, '' }
elseif ($env:NEXUS_SIGN_THUMBPRINT) {
    $cert = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -CodeSigningCert | Where-Object Thumbprint -eq ($env:NEXUS_SIGN_THUMBPRINT -replace '\s') | Select-Object -First 1
    if (-not $cert) { throw 'The certificate was not found. Is SimplySign Desktop signed in?' }
    if ($cert.NotAfter -lt (Get-Date)) { throw "The certificate ended on $($cert.NotAfter)." }
}
else { 'NOT SIGNED: no certificate is set (NEXUS_SIGN_THUMBPRINT).'; exit 0 }

$all = @($File | Where-Object { $_ })
if ($Folder) { $all += (Get-ChildItem $Folder -Recurse -Include 'Nexus*.exe', 'Nexus*.dll').FullName }
if ($all.Count -eq 0) { throw 'No file to sign.' }
foreach ($f in $all) {
    $s = $null
    # The time server can be busy. Without its stamp the signature would end with the certificate.
    foreach ($try in 1..4) { $s = Set-AuthenticodeSignature -FilePath $f -Certificate $cert -HashAlgorithm SHA256 -IncludeChain NotRoot -TimestampServer $TimeServer; if ($s.TimeStamperCertificate) { break }; Start-Sleep ($try * 2) }
    $s = Get-AuthenticodeSignature $f
    if (-not $s.SignerCertificate -or $s.SignerCertificate.Thumbprint -ne $cert.Thumbprint) { throw "$f was not signed: $($s.StatusMessage)" }
    if (-not $s.TimeStamperCertificate) { throw "$f has no time stamp." }
    if (-not $Pfx -and $s.Status -ne 'Valid') { throw "$f`: Windows does not accept the signature: $($s.StatusMessage)" }
}
"Signed      $($all.Count) files as $($cert.GetNameInfo('SimpleName', $false))"
