# Changelog

## 2.0.0 (2026-12-29)

The first version for everybody: free, open source, and easier to use.

**New**
- **Ask before a program goes online.** A small window shows the program, its publisher and where it wants to go. Allow or block it always, for an hour, or until it ends.
- **Internet lock** for 5, 15 or 60 minutes, or until you end it. Also in the menu next to the clock.
- **Who talks to whom:** each program with its sites, companies, countries, trackers and amounts of data, and a button to block each of them.
- **Block countries** for one program or for the whole PC.
- **Block dangerous networks** from a public list of networks that belong to criminals.
- **Three levels** against ads, trackers and dangerous sites, now also for usage data of Windows and Office, with a pause when a site does not work.
- **New alerts:** a new device in your network, a changed router address or DNS server, an allowed program that was replaced, and a program that opens this PC to a public network.
- **Modes** for home, public places, games and work, by hand or by themselves.
- **Settings file** to keep your settings or take them to another PC.
- **Notice of new versions**, if you turn it on.
- **Setup program again**, beside the copy without installation.

**Changed**
- **Calm Windows 11 look,** eight sections instead of fourteen, and a Home page that starts with one sentence and four switches.
- Three first steps instead of six.
- The names of device makers come from the lists of IEEE.

**Removed**
- Gateway Management and VPN Devices. NEXUS has no connection to any server of its own. Tunnels to your own WireGuard server or proxy stay, and the profile of an old gateway becomes a normal tunnel profile.

**Good to know**
- Everything new that blocks something is off until you turn it on.
- Rules, limits, history and settings of 1.4.0 stay. To update, choose **Exit**, then replace the folder `app` and `NEXUS.exe`, and keep `Data`.
- The files are not code-signed yet, so Windows warns at the first start.

## 1.4.0 (2026-12-29)

**Security: please update.** In the portable copy of 1.3.0, a program without administrator rights could replace a file of NEXUS and so get administrator rights at the next start. The part with administrator rights now runs from a copy that only administrators can change. A review found seven smaller problems. Six are fixed, and one concerns only a server that is not in use yet. All are listed in the [threat model](docs/THREAT_MODEL.md#risk-register).

**New**
- **New look** with the shield, a grouped menu that can be narrow, dark, light or the same as Windows, and support for contrast themes.
- **Overview** says first whether the internet works, how you are protected, and whether there is a security problem.
- **F1 explains every page.** Ten short answers, in English and Arabic.
- **You see the effects first:** before a change cuts connections or blocks something, NEXUS shows what will happen, how many connections are open now, and how to undo it.
- **Settings** with meaning, effect, standard value and a way back for each entry, in three levels.
- **Search (Ctrl+K)** over pages, settings and explanations. **First steps** at the first start.
- **Fits small screens and large scaling:** from 800 × 480 up. Tables leave out less important columns instead of cutting their headings.
- **Error messages** say whether internet and protection still work. **Report for support** contains no addresses, sites or names.

**Fixed**
- "Limit speed…", "Fix Connection" and links in alerts could open an empty page.
- In the Arabic window, figures and units such as "231 KB" stood in the wrong order.
- Input fields had no names for screen readers.
- Turning the kill switch off, the exception for the local network, routing rules and website routes cut open connections without a warning. They now show their effects first, and a change that has no effect cuts nothing.
- Several changes to the firewall in a short time could fail while Windows was busy. NEXUS now tries again.
- After a crash, Windows can need half a minute to remove the old network adapter. Until then tunnels and Traffic Management failed to start. NEXUS now waits for it.
- In the portable copy, a stopped service gave advice that only fits the installed version. There is now a button to start it again.

**Good to know**
- To update, choose **Exit** in NEXUS, then replace the folder `app` and `NEXUS.exe`. Keep `Data`.
- This version comes without a setup program too.

## 1.3.0 (2026-12-28)

**New**
- **NEXUS without installation:** unpack `NEXUS-Portable.zip` and open `NEXUS.exe`. Windows asks for administrator rights once, at the start. **Exit** ends everything, and nothing stays in Windows except what the user guide lists.
- If the PC loses power while the portable copy has changed Windows DNS, a task puts the DNS settings back at the next boot.

**Fixed**
- Manual IPv6 DNS servers were not put back on PCs where Private DNS could not use IPv6.

**Good to know**
- This version comes without a setup program. The one of 1.2.0 stays available.

## 1.2.0 (2026-12-28)

**New**
- **Gateway Management:** register this PC at your own control panel with a code that works once. The tunnel sets itself up, follows the panel, and moves to another gateway when one fails. The kill switch stays on meanwhile.
- **New key for this PC** with one button. Private keys never leave the PC.
- **VPN Devices:** approve, suspend and revoke devices, see their usage, and create codes, with an access token of the panel.
- **For your server:** a control panel and a WireGuard gateway as two Compose applications for Dokploy. Accounts, roles, speed limits, binding data allowances, audit log. The gateway keeps working while the panel is away.

**Fixed**
- With the kill switch on, a tunnel whose server moved to another address could not reconnect. The new address is now let through before the first contact, and nothing else.
- Deleting a profile while its tunnel is starting is now refused.

**Good to know**
- The server parts are tested in Docker on one PC. They have not run on a real server yet.

## 1.1.0 (2026-12-28)

**New**
- **Chrome Requests:** every request of Chrome with its address, kind of site, country, server address and network owner. The list stays in the memory of your own window.
- **Network Monitor** shows country and network owner for the connections of every program.
- **Traffic Management:** download and upload limits for this PC, a program or a folder, with daily times, priorities and a temporary boost.
- **Gaming Accelerator:** notices games, shows median, P95, jitter and loss to the game server, and holds other programs back while you play. Five profiles. NEXUS says when a figure is only an estimate.
- **Route Lab:** compares the direct connection and your WireGuard VPN, each with and without QoS, with real measurements.
- **Data Usage:** internet traffic per program for each day, week or month, with charts and export.
- **Data allowances:** warnings at 50, 80, 90 and 100 percent, then notify, slow down or block, with temporary exceptions.
- **VPN-only programs:** Windows blocks them whenever no tunnel is up.
- **Privacy report:** who can see what at this moment, from the real state of your connection. A test page shows what websites can read from your browser.
- **Security Center:** checks Windows, your network and NEXUS, lists programs that accept connections, and alerts you to unusual programs with the reason.
- **Blocklists:** optional public lists of dangerous sites and of ads, for all programs that use Private DNS.
- **Network Intelligence:** says whether the line is free, busy or congested, recommends what would help, and gives the reason. If you choose the automatic level, it holds back a program that fills the line, measures the effect, and undoes it if it did not help.
- **Packet size test:** finds a wrong MTU, a common reason for sites that hang.
- The pages are grouped into sections. Each section shows its real state.
- Every export can be saved as CSV or JSON.

**Fixed**
- Saving a setting while no DNS provider answered could end the tunnel and its kill switch until the next change. A running tunnel now stays up.
- Speed limits, routes and rules could apply to the wrong program when Windows reused a process number.
- Rules for a program on a drive that was connected later now take effect within seconds.
- Two copies of the NEXUS service can use the firewall at the same time. Before, the second one failed with 0x80320009.
- Programs that run for a second or two are named in the usage figures. Before, their traffic could appear as "Unknown".
- The packet engine no longer sends part of the data twice on about half of all connections.

**Changed**
- While a game runs, tunnels and Traffic Management cannot be switched, because that would cut the game off.
- Traffic that passes the packet engine or a tunnel is no longer counted twice.
- The database moves to version 2. It is copied to `nexus.db.v1.bak` first, and nothing is deleted.

## 1.0.0

First release: monitoring, encrypted DNS, website diagnosis and repair, firewall, split tunnelling, WireGuard, SOCKS5 and HTTPS proxy, English and Arabic.
