# Installs, upgrades, crashes and uninstalls dist\NEXUS-Setup.exe on this PC and checks that Windows is left as it was.
# One UAC prompt. Private DNS is on during the test, so name lookups can pause for a few seconds.
# -From names the installer of an older version. It is installed first, so the upgrade and its data are tested as well.
param([string]$From, [switch]$Elevated)
$root = Split-Path $PSScriptRoot
$out = "$root\.artifacts\installer"
if (-not $Elevated) {
    New-Item -ItemType Directory -Force $out | Out-Null
    Remove-Item "$out\report.txt" -ErrorAction SilentlyContinue
    $more = if ($From) { '-From', "`"$((Resolve-Path $From).Path)`"" } else { @() }
    $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -ArgumentList (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated') + $more)
    $p.WaitForExit()
    Get-Content "$out\report.txt"
    exit $p.ExitCode
}

$app = "$env:ProgramFiles\NEXUS"; $data = "$env:ProgramData\NEXUS"; $script:failed = 0
function Write-Line($t) { Add-Content "$out\report.txt" $t -Encoding utf8 }
function Test-That($name, [bool]$ok, $detail = '') { if (-not $ok) { $script:failed++ }; Write-Line ("{0}  {1}  {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $detail) }
function Wait-Until([scriptblock]$c, $seconds) { $w = [Diagnostics.Stopwatch]::StartNew(); while ($w.Elapsed.TotalSeconds -lt $seconds) { if (& $c) { return $true }; Start-Sleep -Milliseconds 300 }; return [bool](& $c) }
function Get-State {
    $dns = Get-DnsClientServerAddress | Sort-Object InterfaceIndex, AddressFamily | ForEach-Object { "$($_.InterfaceIndex)/$($_.AddressFamily)=$($_.ServerAddresses -join ',')" }
    $routes = Get-NetRoute | Where-Object NextHop -notin '0.0.0.0', '::' | ForEach-Object { "$($_.InterfaceIndex) $($_.DestinationPrefix) $($_.NextHop)" } | Sort-Object
    $fw = (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules').ValueCount
    $roots = @(Get-ChildItem Cert:\LocalMachine\Root).Count
    "$($dns -join ' ')`n$($routes -join '; ')`nfirewall rules $fw, root certificates $roots"
}
function Send-Request($method, $body) {
    $pipe = New-Object IO.Pipes.NamedPipeClientStream '.', 'NEXUS.Service.v1', 'InOut'
    try {
        $pipe.Connect(10000)
        $msg = @{ id = 1; method = $method }; if ($body) { $msg.body = $body }
        $b = [Text.Encoding]::UTF8.GetBytes(($msg | ConvertTo-Json -Compress -Depth 9))
        $pipe.Write([BitConverter]::GetBytes($b.Length), 0, 4); $pipe.Write($b, 0, $b.Length)
        $r = New-Object IO.BinaryReader $pipe
        while ($true) { $n = $r.ReadInt32(); $o = [Text.Encoding]::UTF8.GetString($r.ReadBytes($n)) | ConvertFrom-Json; if ($o.id -eq 1) { return $o } }
    } finally { $pipe.Dispose() }
}
function Get-ServicePid { (Get-CimInstance Win32_Service -Filter "Name='NEXUS'").ProcessId }
function Write-Load($label) {
    Start-Sleep 20 # Starting up is not what counts.
    $p = Get-Process -Id (Get-ServicePid); $c = $p.TotalProcessorTime.TotalMilliseconds; Start-Sleep 30; $p.Refresh()
    Write-Line ("INFO  service {0}: {1:N2}% of one CPU core, {2:N0} MB private memory" -f $label, (($p.TotalProcessorTime.TotalMilliseconds - $c) / 300), ($p.PrivateMemorySize64 / 1MB))
}
function Test-ProxyDns { @(Get-DnsClientServerAddress -AddressFamily IPv4 | Where-Object { $_.ServerAddresses -contains '127.0.0.1' }).Count -gt 0 }
function Invoke-Setup($file, $arguments) { $p = Start-Process $file -ArgumentList $arguments -PassThru; [void]$p.Handle; if (-not $p.WaitForExit(120000)) { return 'timeout' }; $p.ExitCode }

if ((Get-Service NEXUS -ErrorAction SilentlyContinue) -or (Test-Path $app) -or (Test-Path $data)) { Write-Line 'NEXUS is already installed here. Uninstall it first: this test deletes its data.'; exit 2 }
# Removing the data at the end also removes the look of the window and the link to Chrome. The user gets them back.
$look = "$env:LOCALAPPDATA\NEXUS"; $lookKept = "$out\look"
if (Test-Path $lookKept) { Remove-Item -Recurse -Force $lookKept }
if (Test-Path $look) { Copy-Item $look $lookKept -Recurse }
$before = Get-State
try {
    $code = Invoke-Setup $(if ($From) { $From } else { "$root\dist\NEXUS-Setup.exe" }) "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LANG=en /TASKS=desktopicon /LOG=`"$out\install.log`""
    Test-That 'silent install' ($code -eq 0) "exit $code"
    Test-That 'service is running' (Wait-Until { (Get-Service NEXUS -ErrorAction SilentlyContinue).Status -eq 'Running' } 20)
    $snap = Send-Request 'snapshot'
    Test-That 'service answers' ($null -ne $snap.body -or $null -ne $snap.result) (($snap | ConvertTo-Json -Compress -Depth 3).Substring(0, 120))
    Test-That 'installing changes no network setting' ((Get-State) -eq $before)
    $acl = (Get-Acl $data).Access | ForEach-Object { $_.IdentityReference.Value }
    Test-That 'data folder is for SYSTEM and administrators only' (@($acl | Where-Object { $_ -notmatch 'SYSTEM|Administrators' }).Count -eq 0) ($acl -join ', ')

    $version = (Get-Item "$app\Nexus.exe").VersionInfo.ProductVersion -replace '\+.*'
    $settings = (Send-Request 'settings').body; $settings.historyDays = 17
    $r = Send-Request 'settings.save' $settings
    $r2 = Send-Request 'rule.save' @{ id = [guid]::NewGuid(); name = 'Upgrade test'; action = 'Block'; domain = 'upgrade.example'; enabled = $true }
    Test-That 'a setting and a rule are saved' (-not $r.error -and -not $r2.error) "$($r.error) $($r2.error)"

    if ($From) { Write-Load $version }
    $r = Send-Request 'mode.set' @{ mode = 'PrivateDns' }
    Test-That 'Private DNS turns on' (Wait-Until { Test-ProxyDns } 15) $r.error
    $code = Invoke-Setup "$root\dist\NEXUS-Setup.exe" "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LANG=en /TASKS=desktopicon /LOG=`"$out\upgrade.log`""
    Test-That 'install over a running version' ($code -eq 0) "exit $code"
    Test-That 'the mode survives the upgrade' (Wait-Until { (Get-Service NEXUS).Status -eq 'Running' -and (Test-ProxyDns) } 30)
    Test-That 'the setting and the rule survive the upgrade' ((Send-Request 'settings').body.historyDays -eq 17 -and @((Send-Request 'rules').body | Where-Object name -eq 'Upgrade test').Count -eq 1)
    if ($From) {
        Test-That 'the new version is in place' (((Get-Item "$app\Nexus.exe").VersionInfo.ProductVersion -replace '\+.*') -ne $version) "$version -> $((Get-Item "$app\Nexus.exe").VersionInfo.ProductVersion -replace '\+.*')"
        if ($version -eq '1.0.0') { Test-That 'the old database was copied before its upgrade' (Test-Path "$data\nexus.db.v1.bak") }
    }
    Test-That 'names resolve through the service' (Wait-Until { Clear-DnsClientCache; [bool](Resolve-DnsName example.com -Type A -QuickTimeout -ErrorAction SilentlyContinue) } 30)

    if ($From) { Send-Request 'mode.set' @{ mode = 'Standard' } | Out-Null; Write-Load 'after the upgrade'; Send-Request 'mode.set' @{ mode = 'PrivateDns' } | Out-Null }

    foreach ($i in 1, 2) {
        $old = Get-ServicePid; Stop-Process -Id $old -Force
        Test-That "crash ${i}: Windows restarts the service" (Wait-Until { $n = Get-ServicePid; $n -ne 0 -and $n -ne $old } 20)
        [void](Wait-Until { Test-ProxyDns } 20); Start-Sleep 1
    }
    Stop-Process -Id (Get-ServicePid) -Force
    Test-That 'crash 3: the network is handed back' (Wait-Until { (Get-State) -eq $before } 25)
    Test-That 'crash 3: the service stays off' ((Get-Service NEXUS).Status -eq 'Stopped')

    Start-Service NEXUS
    Test-That 'service starts again by hand' (Wait-Until { Test-ProxyDns } 30)
} catch { Test-That 'no script error' $false "$_ line $($_.InvocationInfo.ScriptLineNumber)" }
finally {
    if (Test-Path "$app\unins000.exe") {
        $code = Invoke-Setup "$app\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DELETEDATA'
        [void](Wait-Until { -not (Test-Path "$app\unins000.exe") } 30)
        Test-That 'uninstall while Private DNS is on' ($code -eq 0) "exit $code"
        Test-That 'service removed' (-not (Get-Service NEXUS -ErrorAction SilentlyContinue))
        Test-That 'program folder removed' (-not (Test-Path $app))
        Test-That 'data removed on request' (-not (Test-Path $data))
        Test-That 'trace session ended' (-not (logman query -ets | Select-String 'NEXUS'))
        $after = Get-State
        Test-That 'network settings, firewall rules and root certificates are as before' ($after -eq $before)
        if ($after -ne $before) { Write-Line "--- before`n$before`n--- after`n$after" }
    }
}
if (Test-Path $lookKept) { if (Test-Path $look) { Remove-Item -Recurse -Force $look }; Copy-Item $lookKept $look -Recurse; Test-That 'the look of the window is back' (Test-Path $look) }
Write-Line "$script:failed failed"
exit $script:failed
