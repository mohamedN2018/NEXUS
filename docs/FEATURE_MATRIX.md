# Feature matrix

**Yes**: works and is tested. **Partly**: works with the limits named. **Unverified**: written and covered by unit tests, but not yet proven on the real network. **Planned**: not in the app yet.

| Feature | State | Tested by | Notes |
|---|---|---|---|
| **Running** | | | |
| Without installation, one administrator prompt per start | Yes | Unit, system | Includes a crash, a simulated power cut and Exit |
| Program with rights runs from a protected copy | Yes | Unit, system | Portable copy |
| **Interface** | | | |
| Explanation of every page, preview of effects, search, first steps | Yes | Unit, interface | |
| 100 languages, eight of them right to left | Yes | Unit, interface | 98 are translated by a machine and not checked by native speakers |
| Dark, light, same as Windows | Yes | Interface | |
| Contrast themes of Windows | Unverified | – | Colours come from Windows. Not looked at yet |
| 800 × 480 up to ultrawide, 100 to 200 % scaling | Yes | Interface | Tested as window sizes, not on screens with other scaling |
| Names for screen readers, keyboard | Partly | Interface | Every control has a name. Nobody has tested with a screen reader |
| **Monitoring** | | | |
| Live connections and traffic per program | Yes | Unit, system | Per-program traffic needs the service |
| Chrome requests with kind, country, network owner | Yes | Unit, real Chrome 159 | Needs the extension. Country is an estimate |
| Country and network owner per connection | Yes | Unit | |
| Usage per program by day, week, month | Yes | Unit, system | Internet only. Without packet headers, so a few percent below the provider's figure |
| Speed on the taskbar and in a small window | Yes | Unit, interface | Windows 11, main screen, taskbar at 100 % scaling. Also with a hidden taskbar, full screen, another theme and a restart of Explorer. Other scalings only calculated |
| Calendar of days and months, import from TrafficMonitor | Yes | Unit, interface | At most one year of its own. Imported days count the whole adapter |
| Estimate for the end of the week or month | Yes | Unit | The average so far goes on. Shown after 15 % of the period |
| Details of one program | Yes | Interface | Destinations of the last 24 hours |
| Export as CSV or JSON | Yes | – | Checked by hand |
| **Traffic** | | | |
| Download and upload limit per program, temporary boost | Yes | Unit, system | This PC only. Limited programs use IPv4 |
| Live speed page with limits in the row, for the whole PC too | Yes | Unit, interface | Speed of a single connection only with the engine on |
| Limits for sites and ports, full speed | Yes | Unit, system | Same engine as the limit per program |
| Limits for addresses, protocol, each connection | Unverified | Unit | |
| Limit for the whole PC | Yes | Unit, system | |
| Limit for a folder, daily times | Unverified | Unit | Same engine as the limit per program |
| Priorities | Unverified | Unit | Need the speed of the line. Only traffic of this PC is ordered |
| Limits for other devices at home | No | – | Impossible from one PC |
| **Gaming** | | | |
| Detection from Steam, Epic, known names and by hand | Yes | Unit, system | Known name tested live, libraries with sample files |
| Latency of TCP games from Windows' counters | Yes | System | Also behind the packet engine |
| Latency of UDP games by ping | Unverified | Unit | An estimate. Many servers do not answer |
| Holding other programs back while a game runs | Yes | Unit, system | Needs Traffic Management and the line speed |
| Route lab, direct with and without QoS | Yes | Unit, system | |
| Route lab through WireGuard | Unverified | Unit | Needs a connected tunnel with internet |
| **Allowances** | | | |
| Warnings and actions | Yes | Unit, system | Local, not binding |
| Block when used up, temporary exception | Yes | Unit, system | The local network stays open |
| Slow down when used up | Unverified | Unit | Needs Traffic Management |
| **Application control** | | | |
| Block, pause, firewall rules, allowlist | Yes | Unit, system | |
| Ask before the first connection | Yes | Unit, system | The first attempt fails while NEXUS asks |
| Allowed program that was replaced asks again | Yes | Unit, system | |
| Internet lock, also after a restart of the service | Yes | Unit, system | |
| Countries for one program or the whole PC | Yes | Unit, system | At most 60 countries. The country is an estimate |
| Who talks to whom | Yes | Unit, system | From the history on this PC |
| Modes, by hand or by network | Yes | Unit, system | By time or game: unit tests only |
| Block connections from other devices in a mode | Yes | Unit, system | |
| Settings file | Yes | Unit, system | Without tunnels, keys and history |
| VPN-only programs | Yes | Unit, system | Works while the service runs |
| **Privacy and VPN** | | | |
| Encrypted DNS, leak test | Yes | Unit, system | |
| WireGuard, SOCKS5, HTTPS proxy, split tunnelling, kill switch | Yes | Unit, system | Browsing through a remote WireGuard server is not tested yet |
| [Privacy report](SECURITY_CENTER.md) from the real state | Yes | Unit, system | Five parties. The tunnel case is covered by unit tests |
| Browser test page (WebRTC, recognisable properties) | Yes | Real Chrome 159 | Stays on the PC, except the public address behind a button |
| **Protection** | | | |
| Checks of Windows, network and NEXUS | Yes | Unit, system | Reads only |
| Alerts for unusual programs | Yes | Unit, system | Hints with a reason, no virus detection |
| What happened in the last seven days | Yes | Unit, interface | At most 5,000 blocked connections are counted |
| Open ports with their programs | Yes | System | Not tested from outside |
| Note about browsers with their own encrypted DNS | Yes | Unit | Chrome, Edge, Brave, Firefox. Reads the setting only |
| Blocklists in four levels, pause for 10 minutes | Yes | Unit, system | Need Private DNS. For the whole PC, not for one program |
| Ad blocker in Chrome and Edge | Yes | Unit, real Chrome and Edge | [What it cannot do](BROWSER_EXTENSION.md#what-it-cannot-do) |
| Dangerous networks from a public list | Yes | Unit, system | |
| New device, changed router address or DNS server, newly opened port | Unverified | Unit | Hints with a reason |
| Packet size (MTU) | Yes | System | Direct line tested, through a tunnel not yet |
| **[Network Intelligence](NANI_DESIGN.md)** | | | |
| Condition of the line, 24 hour chart | Yes | Unit, system (quiet line) | Without the ping, often unknown during a pure download |
| Recommendations with reason and expected effect | Yes | Unit, system | Fixed rules, no learning model |
| Holding back the program that fills the line, measured and undone | Unverified | Unit | Automatic only if you choose that level. Needs Traffic Management |
| Changing the order of DNS providers, with undo | Unverified | Unit | Never automatic |
| **Network** | | | |
| Notice of a new version, **Update now** | Yes | Unit, installed copy | The search is off by default. Tested with a server on this PC: a changed file is refused, a broken download goes on |
| Update by itself at a quiet moment | Unverified | Unit | Off by default. Same installation as **Update now** |
| Website diagnosis and repair | Yes | Unit | |
| Ping with chart, route, name lookup, port test | Yes | Interface, internet by hand | Run in the window with your own rights. Many servers do not answer pings |
| Subnet calculator, networks of this PC | Yes | Unit, interface | IPv4 only for the calculator |
| LAN devices with own names and kinds, map | Yes | Unit, system, interface | |
| Notice when a chosen device comes or leaves | Yes | Unit, system | The system test sees the device being asked. Leaving was tested with an invented clock only. A phone that sleeps can look gone |
| Wake a device | Unverified | Unit | The packet is right. No real PC was woken with it |
| Notice of firewall changes that take effect late | Yes | Unit, system | A real delay did not occur during the test |
