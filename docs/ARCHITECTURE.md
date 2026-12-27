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
   └─ Storage        SQLite, DPAPI, network journal
```

The app holds no privileges and no secrets. Everything that needs rights happens in the service.

## Projects

| Project | Content |
|---|---|
| `Nexus.Domain` | Models and pure logic: firewall rules, diagnosis, routing decisions, WireGuard file parser |
| `Nexus.Application` | Interfaces, settings, IPC contract |
| `Nexus.Infrastructure` | SQLite, DPAPI, journal and restorer, logs |
| `Nexus.Engine.*` | Monitoring, Dns, Firewall, Vpn, Connectivity |
| `Nexus.Service` | Host, coordinator (`NexusCore`), pipe server, service registration |
| `Nexus.App` | WPF user interface |

## Never leave the network broken

Most changes disappear by themselves when the service process ends:

- Firewall filters live in a *dynamic* WFP session, which Windows removes with the process.
- Wintun and WireGuard adapters, with their routes and addresses, exist only while the process holds them.

Two changes survive the process: the DNS servers of network adapters, and one host route to a WireGuard server when split tunnelling is on. Each is written to `network-journal.json` *before* it is made. The journal is undone:

1. when the feature is turned off or the service stops,
2. when the service starts again; Windows restarts it after 1 second, then after 5 seconds,
3. by `Nexus.Service.exe --restore`, which Windows runs as the third recovery action,
4. when NEXUS is uninstalled.

NEXUS never edits Windows Firewall rules.

## Tunnels

| Situation | Engine |
|---|---|
| WireGuard profile, no routing rules | WireGuardNT with kernel routing. NEXUS does not touch the packets. |
| Proxy, or any routing rule | Wintun adapter takes the default route. `TunStack` ends each TCP connection and UDP flow, decides the path, and opens the matching connection. |

`TcpFlow` is a small TCP endpoint inside the service. An earlier design redirected connections to a local listening port. That needs a firewall exception, and third-party firewalls blocked it during testing.

The path is chosen by application rule first, then the most specific domain rule, then the default. The domain comes from the TLS SNI or HTTP Host header, or from a recent DNS answer. Payload is never stored or decrypted.

The service pins its own sockets to the physical adapter (`IP_UNICAST_IF`) so that they do not loop into the tunnel. The interface always shows whether a path is an external VPN, an external proxy, or only local routing.

## DNS

Queries go to the first healthy provider. Providers are contacted by fixed IP with normal certificate validation, so no plain DNS lookup is needed. Names of the local network, private reverse zones and single-label names go only to the network's own DNS servers. Answers are cached for their TTL.

Windows is pointed at the proxy only after the proxy has resolved a test name.

## Security

- **Pipe:** remote callers are denied. Interactive users may read. Changes need membership of the Administrators group, or full elevation when that option is on. Frames are limited in size and validated.
- **Data folder:** only SYSTEM and Administrators have access.
- **Secrets:** private keys and proxy passwords are DPAPI-encrypted and never sent back to the app.
- **Drivers:** only the signed WireGuard LLC files are loaded, from the program folder, after a SHA-256 check, and only after consent.
- **WireGuard files:** script commands are refused.
- **Network scan:** starts only by hand, and only for directly attached private networks up to a /22.

By default, any program that runs under an administrator account can send commands to the service, also without elevation. Turn on **Require administrator elevation for every change** if that is not acceptable.

## Known limitations

**Privacy**
- The kill switch fails open. If the service crashes, Windows lifts the block and traffic uses the normal connection until the service is back.
- With *Keep access to the local network* on, programs can still use the DNS server of the local network. Maximum Privacy blocks that.
- Without a tunnel, your provider still sees IP addresses and usually site names.

**Visibility**
- Browsers with their own encrypted DNS bypass domain rules.
- Encrypted Client Hello hides the site name. Domain routing then relies on DNS answers, which are ambiguous when sites share an address.
- Connections that open and close between two samples may be missing from the live list. Their traffic is still counted.

**Tunnels**
- With a proxy or routing rules, only IPv4 is carried. IPv6 is blocked while such a tunnel is active, and programs fall back to IPv4.
- HTTPS proxies carry TCP only, so QUIC falls back to TCP.
- DNS servers in a WireGuard file are ignored; NEXUS uses its own encrypted DNS.
- Split tunnelling with a WireGuard server that has only an IPv6 address is not supported.
- Only one `[Peer]` per file.

**Installation**
- The installer is not code-signed, so SmartScreen warns.
- x64 only.

**Not tested**
- Browsing through a remote WireGuard server. The handshake, routing and encrypted transfer were tested against a second WireGuard adapter on the same PC, which has no internet exit.
- A restart of the PC while a tunnel is active. A killed service was tested instead.
- Clean Windows installations, other PCs, and other firewall products than Windows Firewall and Avast.
