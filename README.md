<img src="docs/images/logo.png" alt="Red shield with the letter N" width="160">

# NEXUS

Network monitoring, encrypted DNS, a firewall and split tunnelling for Windows 11, in one local app. No account, no cloud, no telemetry.

[العربية](docs/USER-GUIDE.ar.md) · [User guide](docs/USER-GUIDE.md) · [Architecture](docs/ARCHITECTURE.md) · [Building](docs/BUILDING.md) · [Status](docs/PROJECT_STATUS.md) · [Changes](CHANGELOG.md)

![Overview](docs/images/dashboard.png)

Before a change that cuts connections, NEXUS shows what will happen:

![Preview of effects](docs/images/preview.png)

## What it does

- **Monitoring:** live connections and traffic for each application, history, new-application alerts, CSV and JSON export.
- **Chrome requests:** every request with its address, kind of site, country, server and network owner. Visible only to you, and HTTPS stays encrypted.
- **Data usage:** internet traffic per program by day, week and month, with allowances that warn, slow down or block.
- **Speed limits:** download and upload limits and priorities for programs on this PC.
- **Gaming:** notices games, measures the latency to the server, holds other programs back while you play, and compares routes with real measurements.
- **Websites:** checks DNS, TCP, TLS and HTTP separately, names the cause of a failure, and offers **Fix Connection**.
- **Private DNS:** DNS over HTTPS or TLS for the whole PC, with caching, fallback and a leak test.
- **Tunnels:** your own WireGuard server, SOCKS5 proxy or HTTPS proxy, with a kill switch and rules per application or domain.
- **Firewall:** block or allow by application, domain, address, port, protocol, time or duration. It works beside Windows Firewall and does not change its rules.
- **VPN-only programs:** blocked whenever no tunnel is up.
- **Privacy report:** shows who can see what right now, and what websites can read from your browser.
- **Security Center:** checks Windows and your network, lists open ports, alerts you to unusual programs with the reason, and blocks dangerous sites and ads with public lists.
- **Network Intelligence:** explains the state of your line and recommends what would help. Automatic actions are off until you choose them, temporary, measured and undoable.
- **Own gateway:** run your own VPN server with a control panel for several devices, with speed limits, data allowances and a second gateway as a reserve. See [server deployment](docs/SERVER_DEPLOYMENT.md).
- **LAN devices:** finds devices on your own network.
- **Explained:** every page has its own help, and you see the effects of a risky change before you make it.
- English and Arabic (right to left), dark, light or the same as Windows.

## Run

Windows 11 x64 is required.

- **Without installation:** download `NEXUS-Portable.zip` from [Releases](../../releases), unpack it, open `NEXUS.exe` and approve the administrator prompt. It asks once each time you open it. **Exit** ends everything and puts the network settings back.
- **With installation:** the setup program is in [version 1.2.0](../../releases/tag/v1.2.0). It adds a Windows service, so NEXUS protects from the start of Windows and does not ask again.

The files are not code-signed yet, so SmartScreen shows "Windows protected your PC". Compare the file's SHA-256 with the one in the release notes, then choose **More info → Run anyway**.

## What it does not do

- It includes no VPN service. Tunnel modes need a server that you run, such as the NEXUS gateway, or one that you subscribe to.
- Private DNS is not a VPN: your IP address and traffic path stay the same.
- It does not decrypt HTTPS or install certificates.
- It is not an antivirus program, and it cannot make you anonymous.
- It cannot limit or count other devices at home.
- It cannot see traffic between other devices on your network.
- It cannot fix IP blocking or site-name filtering without a tunnel, or faults on the website's own server.

See [known limitations](docs/ARCHITECTURE.md#known-limitations) for the rest.

## Licences

Third-party components are listed in [docs/THIRD-PARTY.md](docs/THIRD-PARTY.md).
