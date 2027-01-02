<img src="docs/images/logo.png" alt="Red shield with the letter N" width="140">

# NEXUS

See what your programs do on the internet, and decide about it. For Windows 11, free and open source. No account, no cloud, no telemetry.

[العربية](README.ar.md) · [User guide](docs/USER-GUIDE.md) · [Privacy](PRIVACY.md) · [Security](SECURITY.md) · [Changes](CHANGELOG.md) · [Contributing](CONTRIBUTING.md)

![Home: the state of the connection, the speed now with its chart, and the four switches](docs/images/home-en.png)

The pictures show invented sample data.

## Who benefits

| You say | NEXUS gives you |
|---|---|
| **At home:** the internet is slow and I do not know why | The program that takes the line, with a limit or a pause beside it |
| **Limited package:** it ends before the month does | Usage by day and program, an estimate for the month, and an allowance that warns, slows down or stops |
| **Gamers:** the ping jumps while something downloads | Other programs are held back while the game runs, and you see the delay to its server |
| **Working from home:** my video call breaks up | Priority for the call, limits for cloud copies, and modes that start by themselves |
| **Privacy:** who gets my data? | Every company and country your programs talk to, blocked trackers and encrypted DNS |
| **Shops and small offices:** the cash desk must stay online, only for work | On that PC only the programs you choose go online. NEXUS must be on each PC |
| **Support and developers:** is it the program, the router or the line? | Ping, route, ports and every live connection with its program |

## What it does

**Decide what goes online**
- **Ask first:** a small window asks when a program connects for the first time, with its publisher, destination and country.
- **Internet lock:** nothing reaches the internet for 5, 15 or 60 minutes, or until you end it.
- **Firewall:** rules by program, site, address, port, time of day or duration. It works beside Windows Firewall and never changes its rules.
- **Countries:** block countries for one program or for the whole PC.

**See where data goes**
- **Who talks to whom:** each program with its sites, companies, countries, trackers and amounts of data.
- **Live connections** with speed for every program, and **Chrome Requests** for each request of the browser. HTTPS stays encrypted.
- **The speed beside the clock:** upload and download on the taskbar or in a small window, without a driver.
- **Data usage** by day, week and month, with a calendar and with allowances that warn, slow down or block.

**Protect**
- **Private DNS** for the whole PC, and lists against ads, trackers, dangerous sites and usage data of Windows, in four levels.
- **Ad blocker for Chrome:** an extension that blocks requests, hides empty places and closes windows with ads. [What it does and cannot do](docs/BROWSER_EXTENSION.md)
- **Dangerous addresses:** networks on a public list of criminal networks are blocked.
- **Alerts with a reason:** a new device in your network, a changed router address or DNS server, a replaced program, a newly opened port.
- **Tunnels:** your own WireGuard server, SOCKS5 or HTTPS proxy, with a kill switch and rules for each program or site.

**Know your network**
- **Devices:** every phone, printer and PC in your network, with a name and a kind that you choose, as a list or as a map.
- **Who comes and leaves:** NEXUS tells you when a device that you picked enters or leaves the network.
- **Wake** a sleeping PC, and test any device with ping and ports.

**Control speed**
- **Live speed:** every program and connection with its speed now, and its limits beside it.
- Limits and priorities also for single sites, addresses, ports, hours and days, and a gaming mode that holds other programs back while you play.
- **Website repair** finds out why a site does not open and tries to fix it.

**Easy to live with**
- **Modes** for home, public places, games and work, started by hand or by themselves.
- Before a change that can cut connections, NEXUS shows its effects and the way back.
- **20 languages:** English, العربية, Bahasa Indonesia, Deutsch, Español, Français, Italiano, Nederlands, Polski, Português, Tiếng Việt, Türkçe, Русский, Українська, اردو, فارسی, हिन्दी, 한국어, 日本語 and 中文. Arabic, Persian and Urdu run from right to left. The new ones were translated by a machine, and [corrections](CONTRIBUTING.md#correct-a-translation) are welcome.
- Dark and light. F1 explains every page.
- **Update now** installs a new version after checking the signature of the publisher, or NEXUS does it by itself if you allow that.

| A program asks | Who talks to whom |
|---|---|
| ![Question window with publisher, destination and country](docs/images/ask-en.png) | ![Table of programs with sites, countries and amounts of data](docs/images/talks-en.png) |

![Your network as a map: the router on top, and below it the devices with your own names](docs/images/network-en.png)

![Live speed: programs and their connections with speed now and limits in the same row](docs/images/speed-en.png)

## Install

Windows 11 x64. Get one of these from [Releases](../../releases/latest):

| File | For whom |
|---|---|
| `NEXUS-Setup.exe` | Most people. NEXUS protects from the start of Windows |
| `NEXUS-Portable.zip` | Trying it out. Unpack it and open `NEXUS.exe`. Windows asks for administrator rights at each start, and **Exit** puts the network settings back |

The files are [not code-signed yet](docs/CODE_SIGNING.md), so SmartScreen shows "Windows protected your PC". Compare the SHA-256 with the one in the release notes, then choose **More info → Run anyway**.

After the installation nothing is blocked. The four switches on **Home** are the quickest start.

## What it does not do

- It is no VPN service. Tunnels need a server that you run or subscribe to. Private DNS does not hide your address.
- It does not make you anonymous, and it does not replace an antivirus program.
- It does not catch every ad. No blocker does.
- It does not decrypt HTTPS and installs no certificate.
- The first attempt of an unknown program fails while NEXUS asks. It connects when it tries again.
- If the NEXUS service stops, its blocks end until Windows has started it again, normally after a second.
- Some antivirus programs slow down the filters of Windows. A new block or permission can then take effect some seconds late. NEXUS measures this and says so.
- Blocklists for sites cover the whole PC, not single programs, and need Private DNS.
- It cannot limit or see the internet traffic of other devices at home.

The rest is under [known limitations](docs/ARCHITECTURE.md#known-limitations).

## What comes next

Planned, in this order, without dates. None of it is finished.

1. **Network adapters:** address, DNS and order of the adapters, as profiles for home and work, with a way back.
2. **Control through the router:** blocking and limits for other devices, on routers that offer this.
3. **This PC as the gateway:** other devices go online through it, each with its own speed, allowance and hours.
4. **Several PCs from one screen:** state, rules and reports for offices, without a cloud.

Also open: IPv6 in the speed limiter, and [signed program files](docs/CODE_SIGNING.md). Ideas and bug reports are welcome under [Issues](../../issues).

## For developers

[Architecture](docs/ARCHITECTURE.md) · [Building](docs/BUILDING.md) · [Tests](docs/TESTING_STRATEGY.md) · [Feature matrix](docs/FEATURE_MATRIX.md) · [Threat model](docs/THREAT_MODEL.md) · [Design system](docs/DESIGN_SYSTEM.md)

## Licence

[Apache License 2.0](LICENSE). It covers the code, not the name and logo of NEXUS. Parts by others are in [docs/THIRD-PARTY.md](docs/THIRD-PARTY.md).
