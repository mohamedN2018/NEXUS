# NEXUS user guide

## Install, update, remove

Run `NEXUS-Setup.exe` and approve the administrator prompt. Setup installs the app and one Windows service, also named NEXUS. SmartScreen warns because the files are not signed yet: compare the SHA-256 with the one on the download page, then choose **More info → Run anyway**.

| Option in setup | Meaning |
|---|---|
| Desktop shortcut | Adds an icon to the desktop |
| Start NEXUS with Windows | Opens the app in the tray when you sign in. The service always starts with Windows. |
| Allow network drivers | Only needed for tunnels, routing rules and speed limits. You can also decide later. |

To update, choose **Update now** when NEXUS shows a new version, or run the newer `NEXUS-Setup.exe`. Settings are kept. To remove NEXUS, use **Settings → Apps** in Windows. This restores your network settings, and asks whether to delete your data too.

Closing the window keeps NEXUS in the tray, so that alerts and questions still arrive. Choose **Exit** in the tray menu to close the app. Monitoring and rules continue in the service.

## Without installation

Unpack `NEXUS-Portable.zip` anywhere on your PC and open `NEXUS.exe`. Do not open it inside the zip file. Windows asks for administrator rights once each time you start NEXUS, and not again for single changes.

- Closing the window leaves NEXUS running next to the clock. **Exit** in the menu of its icon ends it and puts the network settings back. Rules, limits and protection work only while it runs.
- Settings and history are in the folder `Data`, readable for administrators only. They are separate from those of an installed NEXUS. Use only one of the two at a time.
- **Update:** choose Exit, then replace the folder `app` and `NEXUS.exe`, and keep `Data`. Settings, rules and history stay.
- At each start NEXUS copies its program to `Data\program`, where only administrators can write, and runs from there. This needs about 250 MB.
- **Remove:** choose Exit, then delete the folder. What may remain: language and theme in `%LOCALAPPDATA%\NEXUS`, the link to Chrome if you turned it on, and the signed network drivers if you used a tunnel or a speed limit.
- Keep the folder where only you can write. Whoever can replace its files can run them with your administrator rights.

## Find your way

| Section | What is there |
|---|---|
| Home | State of the connection, speed now with its chart, four switches, busiest programs, devices |
| Programs | Applications, firewall, who talks to whom, live connections, VPN-only |
| Privacy | Blocklists, privacy report, Chrome requests, DNS, VPN |
| Protection | Security status and alerts, countries and addresses, network exposure |
| Speed | Speed limits, games, Route Lab, recommendations |
| Usage | Data usage and allowances, history |
| Network | Devices in your network, ping, route, ports and addresses, website checks and repair |
| Settings | All settings, modes, and About NEXUS |

To explain NEXUS to somebody, click the logo: the page says what it does, who benefits and what comes next. **Copy this explanation** puts it into the clipboard as text.

- **At the first start** three short steps show what NEXUS found on this PC. They turn nothing on by themselves. You find them again under **Settings → First steps**.
- **Ctrl+K** finds every page and setting, in your language and in English. **Ctrl+1** to **Ctrl+8** open the sections of the menu. All keys are at the end of the settings.
- **Language:** Settings → Language, with 100 languages. All but English and Arabic were translated by a machine.
- **Text size:** Settings → Text size, from 80 % to 200 %. Or hold Ctrl and press + or −, or turn the mouse wheel. **Ctrl+0** goes back to 100 %. In a small window the text grows only as far as everything still fits.
- **F1** explains the open page: what it does, what it needs, its risks, and how to turn it off again.
- Before a change that cuts connections or blocks something, NEXUS shows what will happen and how you undo it.
- If something fails, the message says whether your internet and your protection still work. **Copy details** copies the states without addresses, sites or names, so that you can ask somebody for help.

## The four switches on Home

| Switch | What happens |
|---|---|
| Ask before a program goes online | See [below](#ask-before-a-program-goes-online) |
| Block ads and trackers | Turns on Private DNS and the lists of the level **Balanced** |
| Block dangerous networks | Blocks addresses from a public list of criminal networks. The list is downloaded once a day |
| Lock the internet | No program reaches the internet, for as long as you choose. Your local network keeps working. The menu of the icon next to the clock has it too |

All four are off at first.

## Ask before a program goes online

Programs that NEXUS has seen online before are allowed when you turn this on, and parts of Windows always are. For any other program a small window shows its name, its publisher, and where it wants to go. Choose **Allow** or **Block**, and whether your answer counts always, for an hour, or until the program ends.

- The first attempt of the program fails while NEXUS asks. Most programs try again by themselves. If not, start the program again.
- While you play or use a program in full screen, the window waits. Open questions are under **Programs → Firewall**.
- An updated program is allowed again if its signed publisher is the same. If a file changed in any other way, NEXUS asks again.
- No answer means no connection.

## Privacy modes

Choose a mode under **Privacy → DNS Protection** or **Privacy → Local VPN**.

| Mode | What changes | What you need |
|---|---|---|
| Standard | Nothing. NEXUS only watches. | – |
| Private DNS | DNS queries of the whole PC are encrypted | – |
| Tunnel | All traffic goes through your server. The kill switch is optional. | WireGuard file or proxy |
| Maximum Privacy | Tunnel, kill switch, and unencrypted DNS is blocked for all programs | WireGuard file or proxy |

**Who can see what** on the Local VPN page shows what your router, internet provider, DNS provider, tunnel operator and the website still see in each mode.

### Add a tunnel

1. Open **Privacy → Local VPN** and choose **Import WireGuard file**, or fill in **Add a SOCKS5 or HTTPS proxy**.
2. Select the profile and choose **Test**.
3. Choose **Use this mode** under Tunnel.

Files with script commands such as `PostUp` are refused, because they would run with system rights.

### Kill switch

It blocks everything outside the tunnel, also while NEXUS reconnects. If the NEXUS service itself stops, Windows removes the block within seconds. This keeps you from being locked out, but it also means that traffic can then use the normal connection.

## A website does not open

1. Open **Network → Smart Connectivity**, enter the address and choose **Fix Connection**.
2. Read the result. NEXUS says which step failed and what it tried.

| Cause shown | What helps |
|---|---|
| DNS blocked, DNS failure | Private DNS. NEXUS can turn it on for you. |
| IP blocked, site name filtered | Only a tunnel or proxy outside the blocked network. Tick **Allow route changes** to send just this website through it. |
| Wrong certificate | Often a Wi-Fi sign-in page or a block page |
| Server error, timeout | Only the website can fix this |
| Local rule | One of your own firewall rules |

NEXUS checks every change and undoes it if it does not help. Active changes are listed on the same page, with **Restore original**.

## Test the network yourself

**Network → Network tools** works with any name or address. Nothing is sent before you press a button.

| Button | What you learn |
|---|---|
| Ping | How fast the address answers, once a second until you stop, and how many answers are missing |
| Trace the route | Each router on the way, with its country and owner |
| Look up | The addresses of a name |
| Test this port | Whether a program answers there, for example 3389 for Remote Desktop |

To find out where a fault is, click the router under **Networks of this PC** and choose **Ping**, then do the same with `1.1.1.1`. If only the second one fails, the fault is behind your router. Test only devices that are yours or that you may test.

## The devices in your network

Open **Network → LAN Devices** and choose **Scan this network**. Click a device to open its details.

| What | How |
|---|---|
| Give it a name and a kind | Fill in both and choose **Save**. NEXUS keeps them when the address changes |
| See everything at a glance | Turn on **Show as a map** |
| Know when it comes or leaves | Turn on **Tell me when it comes or leaves**. NEXUS asks this device every half minute, and it counts as gone after five silent minutes |
| Wake it up | For a sleeping PC that allows waking over the network in its own settings |
| Test it | **Ping and ports…** |

Some phones use a new hardware address in every network or from time to time. NEXUS then sees a new device. Phones also sleep and can look gone although they are at home.

## Firewall

Everything here is under **Programs**.

- **Applications:** choose a program to see its speed, its destinations and its rules, and to act on it. **Block** stops it. **Pause** blocks it for a while.
- **Firewall → New rule** combines program, address, port and protocol. Fill in minutes for a temporary rule, or two times for a daily one.
- A domain rule stands alone. It works through NEXUS DNS, so it needs Private DNS or a tunnel mode.
- **Policy** decides about programs without a rule: allow everything, ask, or only programs on the list.
- **VPN-only** lists programs that may connect only through a tunnel. Without a tunnel they are blocked.

## Limit speed

1. Open **Speed → Live speed**. Every program shows its speed now, and the first row is the whole PC. The arrow opens the connections of a program.
2. Type a number under **Download limit** or **Upload limit** and press Enter. In the row of a connection it counts for that site only.
3. Choose **Turn the limiter on**. Open downloads and calls are cut once. Later changes cut nothing.

To pause a limit, remove its tick. The number stays.

The signs under **Rules** have fixed places: download limit, upload limit, priority, full speed, allowance, blocked. Red means in force, orange that it slows the program down now, and grey that it is written down but does not work now. Hold the mouse over them for the details.

Click a row to see its properties and change its rules beside the table. Click a heading to sort. The buttons above show only the internet, the local network, programs with rules, or those that are offline.

**Speed → Traffic Management** has the full form: folders, the whole PC, certain sites, addresses and ports, a limit for each connection, full speed, hours and days.

8 Mbit/s is 1 MB per second. Choose a folder for programs such as Discord, whose file moves with every update. **Full speed for 15 min** lifts the limit for a while.

To let one program go first, give it **High priority** and enter the speed of your line at the bottom of the page. Priorities do nothing without it.

Limits work for this PC only, not for other devices at home.

## Play games

Open **Speed → Gaming**. NEXUS notices games from Steam, Epic Games and many known online games. Add any other game with **Add a program** or **Add a folder**.

1. Under **Traffic Management**, enter the speed of your line and turn it on **before** you start the game.
2. Choose a profile. **Competitive** leaves other programs 15% of the line, **Casual** 50%.
3. Play. The page shows the latency to the game server and to your router. If only the router figure is high, the problem is your Wi-Fi or cable.

- "Estimate" means a ping to the server's address. The game itself may show another figure. Many servers do not answer pings; then no figure is shown.
- While a game runs, NEXUS refuses to start or stop a tunnel, because that would cut the game off.
- NEXUS cannot shorten the way to a server. It helps when your own downloads raise the ping.
- **Route Lab** compares the direct connection with your WireGuard VPN. It asks before it downloads test data.

## Data usage and allowances

**Usage → Data Usage** shows what each program used per day, week or month. Select a program to see only its chart. **At the end, at this rate** estimates the whole week or month from the days until now.

**Calendar** shows every day of a month: the more data, the stronger the colour. A click on a day shows its hours and programs above. **Year** shows twelve months. NEXUS keeps one year. An empty day was not recorded, which is not the same as zero.

If you used TrafficMonitor before, **Import from TrafficMonitor…** reads its file `history_traffic.dat`. Imported days have a dot. They count the whole network adapter, also the local network, so they can be higher than the days of NEXUS. They do not count for allowances, and **Remove the imported days** takes them away again.

Under **New allowance** you set how much may be used. NEXUS warns you at 50, 80, 90 and 100 percent, and then does what you chose:

| At the limit | Effect |
|---|---|
| Only tell me | One notification |
| Slow down | Limits the speed. Traffic Management must be on. |
| Block internet | Blocks the internet, but not the local network, until the period ends |

**Allow 1 more hour** opens a used-up allowance for a while. Your provider's figure is usually a few percent higher, so set the allowance a little below your real one.

## The speed beside the clock

Turn it on in the menu of the NEXUS icon beside the clock with **Speed on the taskbar**, or in **Settings → Speed on the taskbar**. **Speed in a small window** shows the same figures in a window that you can drag anywhere. Both can be on together.

- Move the mouse over it for the speed of every adapter, the internet data of today and the program with the most traffic.
- Double-click: the page with the live speed. Right-click: unit, network adapter, internet lock and settings.
- The speed moves to the next unit by itself, for example from KB/s to MB/s. The unit in the settings is the smallest one that is shown.
- The settings also have the size, the colour, which direction stands above, a small chart, and the place: beside the clock or beside Start. **Move it by** shifts it by some pixels.
- It shows all traffic of the network adapter, also with devices in your own network. The data of today counts only the internet.
- A dash means that the speed is not known: the service does not run, or the chosen adapter is not connected.
- If another program, for example TrafficMonitor, already shows something beside the clock, the speed stands next to it.
- If Windows lets no window into the taskbar, the speed stands above it, and the settings say so. NEXUS tries again by itself.
- It appears on the main screen only.

## Who talks to whom

**Programs → Who talks to whom** adds up the history on this PC: which sites and companies each program contacted, in which country, how often, and how much it sent. Turn on **Only trackers and ads** to see those. Select a line, then choose **Block this destination**, **Block its country** or **Block the program**.

The owner of an address can be a hosting company, for example Amazon, although the site belongs to somebody else.

## Block ads, trackers and dangerous sites

Choose a level under **Privacy → Blocklists**. The lists need Private DNS.

| Level | Blocks |
|---|---|
| Basic | Phishing and malware sites |
| Balanced | The same, ads and trackers, and usage data that Windows and Office send |
| Strict | Longer lists. Some sites or apps may stop working |
| Aggressive | The longest lists, and windows with ads. More sites may stop working |

If a site does not work, choose **Pause 10 min** and load it again. If it works then, add it under **Always reachable**. If your browser uses its own encrypted DNS ("Secure DNS" in Chrome), turn that off, or the lists do not work there. NEXUS tells you at the top of the page when it finds this. The lists count for the whole PC, not for single programs.

## Countries and dangerous addresses

Under **Protection → Countries and addresses** you choose countries that one program, or every program, must not reach. The country is an estimate, and big companies answer from many countries, so block only what you do not need. **Addresses that stay reachable** holds the exceptions.

## Privacy report and security status

**Privacy → Privacy report** lists who can see what at this moment: your provider, the operator of your tunnel, your DNS provider, websites and the local network. **Test your browser** opens a page that shows what websites can read from it.

**Protection → Security status** shows problems first, then tips. **The last 7 days** sums up what was blocked and what was new. An alert names something unusual and the reason, for example:

- a new device in your network,
- another router address or DNS server than before,
- an allowed program that was replaced by another file,
- a program that opened this PC to a public network.

Select it, then choose **I know this** or **Block this program**. An alert is a hint, no proof.

**Protection → Network exposure** lists programs that accept connections from the network, and tests the packet size. Try the test when some sites hang.

## Modes

Under **Settings → Modes** you decide what counts at home, in public places, while you play and at work: whether new programs are asked about, how much is blocked, whether other devices can connect to this PC, which speed rules work, and whether messages wait.

Choose **Use this mode now**, or turn on **Start modes by themselves**. What you chose yourself goes first, then a game, then the time, then the network. A mode never starts or stops a tunnel, the speed engine or Private DNS, because that would cut connections.

## Keep your settings

**Settings → Save settings to a file** writes rules, limits, lists, countries, modes and games into one file. Tunnels, keys, passwords and history are not in it, but names of your programs and sites are. **Read settings from a file** shows what is in the file before it changes anything.

## New versions

Turn on **Look for new versions** in the settings. NEXUS then asks GitHub once a day and shows a new version at the top of the window.

- **Update now** downloads it, checks the signature of the publisher, installs it and opens NEXUS again. The window is closed for about a minute, and your settings stay.
- **Install new versions by itself** does this at a quiet moment, never during a game. If a tunnel or the speed limiter is on, it waits for the hours between 3 and 6 at night.
- The copy without installation only shows the notice. [Update it by hand](#without-installation).

## Network Intelligence

**Speed → Network Intelligence** tells you whether your line is free, busy or congested, and what would help. Each recommendation states its reason and the expected effect. **Not now** hides it for a week.

Choose how much NEXUS may do:

- **Manual:** it only measures.
- **Recommended:** it explains, and you decide. This is the default.
- **Automatic:** it also holds back a program that fills the line, for at most 30 minutes. This needs Traffic Management. NEXUS measures the delay again after a minute and undoes the limit if it did not help.

**What NEXUS did** lists every action with the figures before and after, and **Undo** takes it back. For more exact figures, turn on the ping to 1.1.1.1.

## Ad blocker and requests of Chrome

The extension of NEXUS blocks ads in Chrome. **Privacy → Chrome Requests** also lists every request of your Chrome: its address, the kind of site, the country, the server address and who runs that network. Choose a site on the left to see only what that site loads, and filter by country or kind.

Turn it on once:

1. Choose **Turn on**.
2. In Chrome, open `chrome://extensions` and turn on **Developer mode**.
3. Choose **Load unpacked** and select the folder that NEXUS shows. In Microsoft Edge the address is `edge://extensions`, and the folder is the same.
4. Open or reload a page.

Its icon in Chrome shows how much was blocked, and turns the blocker off for one site or everywhere. Ads that look like normal posts often stay, and YouTube can bring its ads back at any time. [More](BROWSER_EXTENSION.md#what-it-cannot-do)

What to know:

- **Only you see the list.** It stays in the memory of the NEXUS window. Other accounts on the PC cannot read it, and closing NEXUS forgets it.
- **HTTPS is not decrypted.** The extension reports addresses only, without everything after "?". To hide ads it reads the names of page elements inside Chrome. It never reads passwords, cookies or text. It does not run in incognito windows.
- **The country is an estimate.** It says where the answering server probably is. Large networks such as Cloudflare answer from the nearest of many places.
- **The kind of site** comes from a short list inside NEXUS. Other sites show "Unclassified".
- Chrome does not report its own requests or those of other extensions. Their connections are under **Programs → Live connections**, which also shows country and network owner for every program.

The line above the list says who else can see these requests at the moment. Only a VPN server outside your network hides the sites from your internet provider.

## Data

Everything except the Chrome list is stored in `C:\ProgramData\NEXUS`, or in the folder `Data` of the copy without installation. Passwords and private keys are encrypted with Windows DPAPI. History is kept for 14 days unless you change it in Settings.

NEXUS contacts these servers:

| When | Server |
|---|---|
| Private DNS is on, or you compare providers | The DNS providers that you enabled |
| Every few minutes, and when you choose Fix Connection | The websites that you added |
| You allow it in Settings, or choose Check now | 1.1.1.1 (Cloudflare), to read your public address |
| You turned a blocklist on | raw.githubusercontent.com, once a day |
| The ad blocker in Chrome is on | easylist.to, easylist-downloads.adblockplus.org and raw.githubusercontent.com, once a day |
| **Block dangerous networks** is on | www.spamhaus.org, once a day |
| **Look for new versions** is on, or you choose Check now there | api.github.com, once a day |
| You choose **Update now**, or allow NEXUS to do it by itself | github.com and its download server |
| Packet size test | 1.1.1.1 (pings) |
| "Ask for my public address" on the browser test page | stun.cloudflare.com |
| Fix Connection | 1.1.1.1, 8.8.8.8 and 9.9.9.9, to test whether the internet works |

## Problems

| Problem | What to do |
|---|---|
| "The part of NEXUS with administrator rights is not running" | Choose **Start again**. In the installed version, open `services.msc` and start NEXUS |
| "Another program pretends to be the NEXUS service" | NEXUS sent nothing to it. Restart Windows. If the message returns, check this PC for malware |
| No internet after a crash | Restart the PC or start the service. It restores the settings by itself. By hand, as administrator: `"C:\Program Files\NEXUS\Nexus.Service.exe" --restore` |
| Everything should be as before | **Settings → Restore original network settings** |
| "The local DNS proxy could not start on port 53" | Another program uses that port, for example a DNS server or Docker |
| Speed drops to about half with Traffic Management, routing rules or a proxy | Another speed limiter such as NetLimiter counts the traffic twice. Use only one of the two |
| Chrome Requests stays empty | Check that the extension is on in `chrome://extensions` and that NEXUS is open, then reload the page |
| Private DNS is on, but a browser ignores domain rules | Turn off secure DNS in the browser, so that it uses Windows DNS |
| A site or app stopped working after you turned on a list | **Privacy → Blocklists → Pause 10 min**. If it works then, add the site under **Always reachable** |
| Some sites stop opening while Private DNS is on | Your line may not reach the addresses that public providers return. Go back to **Standard**, so that the DNS server of your network is used again |
| A new block or permission works some seconds late | Another security program, such as Avast, can slow down the filters of Windows. NEXUS notices this and says so. Wait a moment and open the program again |

Logs are in the folder `logs` beside the data.
