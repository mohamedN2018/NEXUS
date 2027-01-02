# NEXUS architecture

## Processes

```
Nexus.exe  (WPF, normal user rights)
   │  named pipe NEXUS.Service.v1, JSON messages with a length prefix
   ▼
Nexus.Service.exe  (Windows service, LocalSystem)
   ├─ Monitoring     IP Helper tables + ETW kernel network events
   ├─ DNS            local proxy on 127.0.0.1:53 → DoH / DoT
   ├─ Firewall       Windows Filtering Platform, dynamic session
   ├─ Tunnels        WireGuardNT, or Wintun + packet engine → SOCKS5 / HTTPS proxy / direct
   ├─ Connectivity   website checks, diagnosis, Fix Connection
   ├─ Modules        questions and lock, countries, alerts, modes, traffic management, allowances
   └─ Storage        SQLite, DPAPI, network journal
```

Chrome Requests uses a separate path that never touches the service:

```
Chrome extension → Nexus.BrowserBridge.exe (started by Chrome) → pipe NEXUS.Browser.v1.<user SID> → Nexus.exe, memory only
```

The app holds no privileges and no secrets. Everything that needs rights happens in the service.

## Projects

| Project | Content |
|---|---|
| `Nexus.Domain` | Models and pure logic: firewall rules, diagnosis, routing decisions, WireGuard file parser |
| `Nexus.Application` | Interfaces, settings, IPC contract |
| `Nexus.Infrastructure` | SQLite, DPAPI, journal and restorer, logs |
| `Nexus.Engine.*` | Monitoring, Dns, Firewall, Vpn, Connectivity |
| `Nexus.Engine.Browser` | Chrome request list, country and network data, kinds of sites, pipe receiver |
| `Nexus.Engine.Gaming` | Game detection, latency probes, [route lab](GAMING_ENGINE.md) |
| `Nexus.Engine.Security` | Windows state, signatures, [blocklists](SECURITY_CENTER.md). Reads only |
| `IntelligenceModule` in `Nexus.Service` | [Recommendations and automation](NANI_DESIGN.md). Rules in `Nexus.Domain` |
| `Nexus.BrowserBridge` | Passes messages from Chrome to the app and stores nothing |
| `browser-extension` | [Chrome extension](BROWSER_EXTENSION.md): blocks ads and lists requests |
| `Nexus.Service` | Host, coordinator (`NexusCore`), feature modules (`IServiceModule`), pipe server, service registration |
| `Nexus.App` | WPF user interface. [Design system](DESIGN_SYSTEM.md) |

## Updates

`UpdateModule` asks GitHub for the newest release. After **Update now** (or by itself, if allowed, at a quiet moment) the service downloads `NEXUS-update.json`, checks its signature against the key in `Release.cs`, downloads the setup program into the protected data folder, and compares size and SHA-256. Then the windows close, the setup program runs silently as SYSTEM, and the new service opens the windows again. If the setup fails, the old service starts again and says so. An older version is never installed.

The portable copy only shows the notice.

## Never leave the network broken

Most changes disappear by themselves when the service process ends:

- Firewall filters live in a *dynamic* WFP session, which Windows removes with the process.
- Wintun and WireGuard adapters, with their routes and addresses, exist only while the process holds them.

Two changes survive the process: the DNS servers of network adapters, and one host route to a WireGuard server when split tunnelling is on. Each is written to `network-journal.json` *before* it is made. The journal is undone:

1. when the feature is turned off or the service stops,
2. when the service starts again; Windows restarts it after 1 second, then after 5 seconds,
3. by `Nexus.Service.exe --restore`, which Windows runs as the third recovery action,
4. when NEXUS is uninstalled.

Changes run one after another. A change that a running game or a silent DNS provider forbids is refused before it is saved. If a mode fails for another reason, Windows gets its own configuration back, and NEXUS tries the mode again every 15 seconds.

NEXUS never edits Windows Firewall rules.

## Tunnels

| Situation | Engine |
|---|---|
| WireGuard profile, no routing rules | WireGuardNT with kernel routing. NEXUS does not touch the packets. |
| Proxy, or any routing rule | Wintun adapter takes the default route. `TunStack` ends each TCP connection and UDP flow, decides the path, and opens the matching connection. |

`TcpFlow` is a small TCP endpoint inside the service. An earlier design redirected connections to a local listening port. That needs a firewall exception, and third-party firewalls blocked it during testing.

The path is chosen by application rule first, then the most specific domain rule, then the default. The domain comes from the TLS SNI or HTTP Host header, or from a recent DNS answer. Payload is never stored or decrypted.

The service pins its own sockets to the physical adapter (`IP_UNICAST_IF`) so that they do not loop into the tunnel. The interface always shows whether a path is an external VPN, an external proxy, or only local routing.

## Speed limits

`BandwidthShaper` sits in the packet engine. Every flow has to pass all limits that apply to it, and then its priority class. Waiting data fills the buffers behind it, so the sender slows down as on a slower line and nothing is lost. For UDP the socket buffer drops packets instead.

- `PolicyArbiter` decides which limits apply. For one program the user's most exact rule counts. Allowances and the limit for the whole PC apply in addition. Automatic rules never touch a program that has a rule of the user.
- Priorities need the speed of the line. Low priority keeps at least 5 percent, so that downloads do not fail.
- Changed limits apply to open connections at once. Only turning the engine on or off cuts connections.
- The engine carries IPv4. IPv6 is blocked for limited programs, so that it is no way around the limit.
- In this mode Windows keeps its DNS settings.

## Questions, lock and blocked addresses

`AskModule`, `AddressModule` and `SituationModule` in `Nexus.Service` decide, and `FilterCompiler` turns the decision into filters.

- **Ask:** the policy works like a list of allowed programs. A connection of any other program is blocked, and the report of Windows about it becomes the question. A connection cannot wait for the answer: that would need a kernel driver.
- **Trust:** NEXUS remembers publisher, size, date and SHA-256 of each allowed file. A new file from the same signed publisher passes, any other change ends the permission.
- **Lock:** one filter for all internet addresses. It is stored, so a restart does not end it.
- **Countries and dangerous networks:** Windows gets one filter with many ranges instead of one filter for each range. At most 60 countries are possible at the same time.
- **Modes:** `SituationArbiter` chooses one: the user first, then a game, the time, the network. A mode never starts or stops a tunnel, the packet engine or Private DNS.
- **Alerts about the network:** `WatchModule` reads the neighbour table of Windows every 30 seconds and sends nothing.

## Data usage

ETW reports the bytes of each process, up to a second late. Windows also reports the file of every program that starts, so that traffic of programs that have already ended still gets the right name. Command lines are not read, and starts are kept in memory only. Only internet addresses count. Traffic that the service or WireGuard carries for other programs is left out, because it was counted at the program already. Totals are stored per hour and program, and allowances use local time, including days without a midnight when the clock changes.

The calendar adds days from `imported-usage` only where NEXUS has none itself. Allowances never see them.

## The speed on the taskbar

`Nexus.App/SpeedBar` draws what the service sends anyway once a second, so there is no second measurement. `TaskbarHost` puts a child window into `Shell_TrayWnd`, before the corner with the clock. Windows joins the input of parent and child window, so a frozen child would freeze the taskbar. Therefore this window has a thread of its own, which never waits for the window of NEXUS. It gets finished frames (`BarFrame`) and answers only with events.

Twice a second it compares the place of the taskbar, the clock and the buttons, and creates its window again after a restart of Explorer or another scaling. If Windows refuses the child window, a window above the taskbar takes its place, and NEXUS tries again after 2, 8, 32 and then every 120 seconds. `SpeedBarPlace` in `Nexus.Domain` calculates the place and is tested without a taskbar.

## DNS

Queries go to the first healthy provider. Providers are contacted by fixed IP with normal certificate validation, so no plain DNS lookup is needed. Names of the local network, private reverse zones and single-label names go only to the network's own DNS servers. Answers are cached for their TTL.

Windows is pointed at the proxy only after the proxy has resolved a test name.

## Security

- **Pipe:** remote callers are denied. Interactive users may read. Changes need membership of the Administrators group, or full elevation when that option is on. Frames are limited in size and validated.
- **Chrome requests:** the pipe belongs to the signed-in user alone, and the bridge checks its owner before it sends anything. The service, which every account can read from, never gets the data. Queries, fragments and credentials in addresses are removed in the extension and again in the app.
- **Country data:** shipped with NEXUS (DB-IP Lite, IPtoASN), so no address is sent to a lookup service.
- **Data folder:** only SYSTEM and Administrators have access.
- **Secrets:** private keys and proxy passwords are DPAPI-encrypted and never sent back to the app.
- **Drivers:** only the signed WireGuard LLC files are loaded, from the program folder, after a SHA-256 check, and only after consent.
- **WireGuard files:** script commands are refused.
- **Settings file:** reading one uses the same commands and checks as the window. Tunnels, keys and history are never in it.
- **New versions:** asked at GitHub only after consent. The answer is used as a number, and the button opens a fixed address. Nothing is downloaded.
- **Blocklists:** downloaded only after consent. A broken or incomplete download never replaces a working list, and basic domains cannot be blocked by one.
- **Network scan:** starts only by hand, and only for directly attached private networks up to a /22.

By default, any program that runs under an administrator account can send commands to the service, also without elevation. Turn on **Lock changes** in the settings if that is not acceptable.

## Portable copy

`NEXUS.exe` in the portable folder is the normal window. The file `app\portable.txt` tells it to use its own pipe (`NEXUS.Portable.v1`) and data folder, and to start `Nexus.Service.exe --portable` with one administrator prompt.

| Part | Rights | Job |
|---|---|---|
| Window | User | As in the installed version. It talks to the pipe only if Windows or an administrator owns it. **Exit** sends `portable.exit` |
| `--portable` | Administrator | Copies `app` to `Data\program`, where only administrators can write, and goes on from there. Starts the worker, starts it again after a crash (twice), then restores the network. The installed version leaves this to Windows |
| `--portable-worker` | Administrator | The normal service without Windows' service manager |

If the window crashes, the other parts go on, so protection does not end unnoticed. Opening NEXUS again connects to them without a prompt.

Windows keeps DNS settings across a restart, but nothing starts the portable copy then. While DNS is changed, the scheduled task `NEXUS restore DNS …` exists. At boot it runs `netsh` with the saved values. It never runs a file of the portable folder, because every program of the user could replace that file.

## Known limitations

**Privacy**
- The kill switch fails open. If the service crashes, Windows lifts the block and traffic uses the normal connection until the service is back.
- Other security software can slow down the filter engine of Windows. On a PC with Avast Antivirus, Windows logged about 55 late filter changes a minute, and a new rule sometimes took effect a second later, once not within 15 seconds. While Avast was paused, all of 614 changes worked at once. NEXUS measures the delay: every change also blocks one unused address inside this PC (`127.77.64.0/18`), and the change counts as late while that address still answers after two seconds. Then a notification appears and **Firewall** shows a note. It cannot make the change faster. To check: event 1030 in the log `Microsoft-Windows-WFP/Operational`.
- With *Keep access to the local network* on, programs can still use the DNS server of the local network. Maximum Privacy blocks that.
- Private DNS uses the addresses that the public provider returns. On some internet lines a few of them cannot be reached, although the DNS server of the network returns others that work. NEXUS does not notice this by itself.
- Without a tunnel, your provider still sees IP addresses and usually site names.

**Visibility**
- Browsers with their own encrypted DNS bypass domain rules.
- Encrypted Client Hello hides the site name. Domain routing then relies on DNS answers, which are ambiguous when sites share an address.
- Connections that open and close between two samples may be missing from the live list. Their traffic is still counted.

- Chrome Requests lists what Chrome reports to extensions: not its own requests, not those of other extensions, and not incognito windows. The list holds the latest 20,000 requests while NEXUS runs.
- Countries are estimates from the address. They age until the next NEXUS version brings new data.

- Windows gives at most eight programs the traffic figures of other programs. If all places are taken, NEXUS gets none. It notices this after about 25 seconds, says so, and shows no figures instead of zeros.

**Questions, lock and countries**
- The first attempt of an unknown program fails, because only a kernel driver could let it wait.
- Like all filters of NEXUS, they end when the service stops, until Windows has started it again.
- A program that connects through another one, for example a script through PowerShell, is seen as that other program.
- The country of an address is an estimate. Large companies answer from the nearest place.
- Lists of site names count for the whole PC, because Windows asks for all programs together.
- A mode that blocks connections from other devices leaves open connections as they are.

**Limits and allowances**
- They work only while the NEXUS service runs, and an administrator can change them.
- They cover this PC only. NEXUS cannot slow down or count other devices.
- Counts leave out packet headers, so the provider's figure is usually 3 to 5 percent higher.
- IPv6 blocking for limited programs is tested in the rule compiler only, because the development network has no IPv6.
- Turning Traffic Management on or off cuts open connections once.
- Games are recognised in every session of the PC. A program with the name of a game that another user runs therefore also delays changes of the tunnel. Mark it as "not a game" under Gaming.
- Other programs that limit speed, such as NetLimiter, see engine traffic twice: at the program and at NEXUS. Their limit for the whole PC then lets only about half the speed through.

**Tunnels**
- With a proxy or routing rules, only IPv4 is carried. IPv6 is blocked while such a tunnel is active, and programs fall back to IPv4.
- HTTPS proxies carry TCP only, so QUIC falls back to TCP.
- DNS servers in a WireGuard file are ignored; NEXUS uses its own encrypted DNS.
- Split tunnelling with a WireGuard server that has only an IPv6 address is not supported.
- Only one `[Peer]` per file.

**Installation**
- The files are not code-signed, so SmartScreen warns.
- x64 only.

**Not tested**
- Priorities, daily times, folder and whole-PC limits, and slowing down a used-up allowance on the real network. They are covered by unit tests against the in-memory engine.
- Browsing through a remote WireGuard server. The handshake, routing and encrypted transfer were tested against a second WireGuard adapter on the same PC, which has no internet exit.
- A restart of the PC while a tunnel is active. A killed service was tested instead.
- Clean Windows installations, other PCs, and other firewall products than Windows Firewall and Avast.
