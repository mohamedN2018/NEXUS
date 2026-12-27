# NEXUS

Network monitoring, encrypted DNS, a firewall and split tunnelling for Windows 11, in one local app. No account, no cloud, no telemetry.

[العربية](docs/USER-GUIDE.ar.md) · [User guide](docs/USER-GUIDE.md) · [Architecture](docs/ARCHITECTURE.md) · [Building](docs/BUILDING.md)

![Dashboard](docs/images/dashboard.png)

## What it does

- **Monitoring:** live connections and traffic for each application, history, new-application alerts, CSV export.
- **Websites:** checks DNS, TCP, TLS and HTTP separately, names the cause of a failure, and offers **Fix Connection**.
- **Private DNS:** DNS over HTTPS or TLS for the whole PC, with caching, fallback and a leak test.
- **Tunnels:** your own WireGuard server, SOCKS5 proxy or HTTPS proxy, with a kill switch and rules per application or domain.
- **Firewall:** block or allow by application, domain, address, port, protocol, time or duration. It works beside Windows Firewall and does not change its rules.
- **LAN devices:** finds devices on your own network.
- English and Arabic (right to left), dark and light.

## Install

1. Download `NEXUS.exe` from [Releases](../../releases).
2. Run it and approve the administrator prompt. Windows 11 x64 is required.

The installer is not code-signed yet, so SmartScreen shows "Windows protected your PC". Compare the file's SHA-256 with the one in the release notes, then choose **More info → Run anyway**.

## What it does not do

- It does not provide a VPN server. Tunnel modes need a WireGuard server or proxy that you run or subscribe to.
- Private DNS is not a VPN: your IP address and traffic path stay the same.
- It does not decrypt HTTPS or install certificates.
- It cannot see traffic between other devices on your network.
- It cannot fix IP blocking or site-name filtering without a tunnel, or faults on the website's own server.

See [known limitations](docs/ARCHITECTURE.md#known-limitations) for the rest.

## Licences

Third-party components are listed in [docs/THIRD-PARTY.md](docs/THIRD-PARTY.md).
