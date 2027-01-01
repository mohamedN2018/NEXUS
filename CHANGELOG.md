# Changelog

## 1.1.0 (2027-01-02)

**The speed of your internet, always in sight**
- **On the taskbar:** two lines beside the clock show upload and download every second, also while the window of NEXUS is closed. Move the mouse over them for the speed of every adapter, the internet data of today and the program with the most traffic.
- **In a small window,** if you prefer that: it stays in front, and you drag it where you want it.
- Unit, network adapter, size, colour, order, place and a small chart of the last minute are in **Settings → Speed on the taskbar**, and the most important ones in its menu (right-click). A double-click opens the live speed.
- It is off until you turn it on: in the first steps, in the settings, or in the menu of the icon beside the clock. It needs no driver.
- While the speed is not known, a dash stands there and never a zero.
- A speed moves to the next unit by itself: 999 KB/s is followed by 1.0 MB/s. Upload and download each have their own unit.

**A new look**
- The colours of the logo in the whole window: black, silver and one red, in both themes. The open section is red. Programs show their own icon in every table.
- Home starts with the state and the speed in large figures, above the chart of the last minutes. The busiest programs, the devices of your network and the recent events stand below it.
- Switches that are on are red like the logo and easy to tell from those that are off. Tables, tabs, buttons and both themes are redrawn.

**What is NEXUS for?**
- Click the logo: a new page explains what NEXUS does, who benefits from it, what it does not do and what comes next. **Copy this explanation** puts it into the clipboard, to send it to somebody.

**More in every section**
- **Programs:** choose a program to see its speed, its destinations of the last day, its rules and its maker, with all actions beside it.
- **Live speed:** a dense table with the whole PC as its first row, received and sent data, and a sign for every kind of rule. Click a heading to sort, and a row to see its properties and change its rules beside the table.
- **Tools:** a new page with ping and its chart, the route to an address, name lookup, port test, the networks of this PC and a subnet calculator. Nothing is sent before you press a button.
- **Protection:** what was blocked and what was new in the last seven days. The list of devices names the router and this PC, and when a device was first seen.
- **Privacy:** NEXUS says when a browser uses an encrypted DNS of its own, which the lists do not reach. The Chrome extension also works in Microsoft Edge.
- **Usage:** an estimate of what the week or month will have used at its end.
- **Settings:** one group at a time, and a list of all keys. **Ctrl** with a number from 1 to 8 opens a section.

**A calendar of your data usage**
- Every day of a month, the more data the stronger its colour, and every month of a year. Click a day for its hours and programs.
- The history of TrafficMonitor can be imported. Those days are marked, and a day that NEXUS counted itself is not replaced.

**Fixed**
- Setup writes the new files to the disk at once. Until now a crash of Windows soon after an installation could leave empty files behind, and the service of NEXUS did not start any more.

## 1.0.0 (2026-12-29)

The first version. Free, open source, for Windows 11, in English and Arabic.

**Decide what goes online**
- NEXUS can ask before a program connects for the first time, with its publisher, destination and country.
- Internet lock for some minutes or until you end it.
- Firewall rules by program, site, address, port, time of day or duration. Countries can be blocked for one program or for the whole PC.

**Control speed**
- **Live speed:** every program and connection with its speed now, and its limits beside it. Tick, type a number, press Enter.
- Limits, full speed, block and priority for a program, folder or the whole PC, also for certain sites, addresses, ports or protocols, for each connection on its own, and at certain hours and days.
- Gaming mode, data allowances, and advice about the line.

**Fewer ads and trackers**
- Four levels of lists for the whole PC. They need Private DNS.
- **Ad blocker in the Chrome extension:** blocks requests, hides empty places, closes windows with ads, and skips ads on YouTube. It can be turned off for a site with one click.

**See and protect**
- Who talks to whom, live connections, requests of Chrome, data usage and history.
- Alerts with a reason: new device, changed router or DNS server, replaced program, newly opened port. Networks of criminals can be blocked.
- Private DNS, and tunnels to your own WireGuard server or proxy with a kill switch.
- Modes for home, public places, games and work.

**Easy to read**
- Text size from 80 % to 200 % for the whole program, in the settings or with Ctrl and + or −.

**Updates**
- NEXUS tells you about a new version and installs it with **Update now**, or by itself if you allow that. Only versions signed by the publisher are installed.

**Good to know**
- Everything that blocks or limits something is off until you turn it on.
- The files are not code-signed yet, so Windows warns at the first start.
- No ad blocker catches every ad. [What stays visible](docs/BROWSER_EXTENSION.md#what-it-cannot-do).
