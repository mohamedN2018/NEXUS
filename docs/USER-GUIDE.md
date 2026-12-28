# NEXUS user guide

## Without installation

Unpack `NEXUS-Portable.zip` anywhere on your PC and open `NEXUS.exe`. Do not open it inside the zip file. Windows asks for administrator rights once each time you start NEXUS, and not again for single changes.

- Closing the window leaves NEXUS running next to the clock. **Exit** in the menu of its icon ends it and puts the network settings back. Rules, limits and protection work only while it runs.
- Settings and history are in the folder `Data`, readable for administrators only. They are separate from those of an installed NEXUS. Use only one of the two at a time.
- **Update:** choose Exit, then replace the folder `app` and `NEXUS.exe`, and keep `Data`. Settings, rules and history stay.
- At each start NEXUS copies its program to `Data\program`, where only administrators can write, and runs from there. This needs about 250 MB.
- **Remove:** choose Exit, then delete the folder. What may remain: language and theme in `%LOCALAPPDATA%\NEXUS`, the link to Chrome if you turned it on, and the signed network drivers if you used a tunnel or a speed limit.
- Keep the folder where only you can write. Whoever can replace its files can run them with your administrator rights.

## Install, update, remove

Run `NEXUS.exe` and approve the administrator prompt. Setup installs the app and one Windows service, also named NEXUS.

| Option in setup | Meaning |
|---|---|
| Desktop shortcut | Adds an icon to the desktop |
| Start NEXUS with Windows | Opens the app in the tray when you sign in. The service always starts with Windows. |
| Allow network drivers | Only needed for tunnels and routing rules. You can also decide later. |

To update, run the newer `NEXUS.exe`. Settings are kept. To remove NEXUS, use **Settings → Apps** in Windows. This restores your network settings, and asks whether to delete your data too.

Closing the window keeps NEXUS in the tray, so that alerts still arrive. Choose **Exit** in the tray menu to close the app. Monitoring and rules continue in the service.

## Find your way

- **At the first start** six short steps show what NEXUS found on this PC. They change nothing without your click. You find them again under **Settings → First steps**.
- **Overview** answers three questions: does the internet work, how am I protected, is there a security problem.
- **Ctrl+K** finds every page and setting, in English and Arabic.
- **F1** explains the open page: what it does, what it needs, its risks, and how to turn it off again.
- Before a change that cuts connections or blocks something, NEXUS shows what will happen and how you undo it. Nothing changes until you agree.
- In **Settings** each entry shows its meaning, its effect and its standard value. **Expert** under **Show** adds the settings that most people never need.
- If something fails, the message says whether your internet and your protection still work. **Copy details** copies the states without addresses, sites or names, so that you can ask somebody for help.

## Privacy modes

Choose a mode under **Privacy & VPN → Local VPN**.

| Mode | What changes | What you need |
|---|---|---|
| Standard | Nothing. NEXUS only watches. | – |
| Private DNS | DNS queries of the whole PC are encrypted | – |
| Tunnel | All traffic goes through your server. The kill switch is optional. | WireGuard file or proxy |
| Maximum Privacy | Tunnel, kill switch, and unencrypted DNS is blocked for all programs | WireGuard file or proxy |

**Who can see what** on the same page shows what your router, internet provider, DNS provider, tunnel operator and the website still see in each mode.

### Add a tunnel

1. Open **Local VPN** and choose **Import WireGuard file**, or fill in **Add a SOCKS5 or HTTPS proxy**.
2. Select the profile and choose **Test**.
3. Choose **Use this mode** under Tunnel.

Files with script commands such as `PostUp` are refused, because they would run with system rights.

### Kill switch

It blocks everything outside the tunnel, also while NEXUS reconnects. If the NEXUS service itself stops, Windows removes the block within seconds. This keeps you from being locked out, but it also means that traffic can then use the normal connection.

### Your own gateway

For a server that runs the NEXUS control panel ([how to set it up](SERVER_DEPLOYMENT.md)).

1. Open **Gateway Management**, enter the address of the panel and the code you were given, and choose **Register**.
2. Wait until somebody approves this PC in the panel. NEXUS notices by itself.
3. Choose **Open Local VPN**, select the profile of the gateway, and choose **Use this mode** under Tunnel.

The panel sets speed limits and the data allowance. It learns the name of this PC and how much data it moves, never which sites or programs you use. If the panel cannot be reached, everything stays as it is.

**New key for this PC** replaces the key, for example after a doubt about its safety. **Leave the panel** removes the PC there and deletes its keys here.

If you manage the panel, create an access token there under **App tokens** and enter it under **Manage a panel from here**. **Device Manager → VPN Devices** then lists all devices.

## A website does not open

1. Open **Diagnostics & Tools → Smart Connectivity**, enter the address and choose **Fix Connection**.
2. Read the result. NEXUS says which step failed and what it tried.

| Cause shown | What helps |
|---|---|
| DNS blocked, DNS failure | Private DNS. NEXUS can turn it on for you. |
| IP blocked, site name filtered | Only a tunnel or proxy outside the blocked network. Tick **Allow route changes** to send just this website through it. |
| Wrong certificate | Often a Wi-Fi sign-in page or a block page |
| Server error, timeout | Only the website can fix this |
| Local rule | One of your own firewall rules |

NEXUS checks every change and undoes it if it does not help. Active changes are listed on the same page, with **Restore original**.

## Firewall

Everything here is under **Application Control**.

- **Applications → Block** stops one program. **Pause** blocks it for a while.
- **Firewall → New rule** combines program, address, port and protocol. Fill in minutes for a temporary rule, or two times for a daily one.
- A domain rule stands alone. It works through NEXUS DNS, so it needs Private DNS or a tunnel mode.
- **Switch policy** changes to allowlist mode, where only listed programs can connect.
- **VPN-only** lists programs that may connect only through a tunnel. Without a tunnel they are blocked.

## Limit speed

1. Open **Traffic Management** and choose **Turn on**. Open downloads and calls are cut once.
2. Under **New rule**, choose the program, enter the speed in Mbit/s and choose **Save rule**.

8 Mbit/s is 1 MB per second. Choose a folder for programs such as Discord, whose file moves with every update. **Full speed for 15 min** lifts the limit for a while.

To let one program go first, give it **High priority** and enter the speed of your line at the bottom of the page. Priorities do nothing without it.

Limits work for this PC only, not for other devices at home.

## Play games

Open **Gaming Accelerator**. NEXUS notices games from Steam, Epic Games and many known online games. Add any other game with **Add a program** or **Add a folder**.

1. Under **Traffic Management**, enter the speed of your line and turn it on **before** you start the game.
2. Choose a profile. **Competitive** leaves other programs 15% of the line, **Casual** 50%.
3. Play. The page shows the latency to the game server and to your router. If only the router figure is high, the problem is your Wi-Fi or cable.

- "Estimate" means a ping to the server's address. The game itself may show another figure. Many servers do not answer pings; then no figure is shown.
- While a game runs, NEXUS refuses to start or stop a tunnel, because that would cut the game off.
- NEXUS cannot shorten the way to a server. It helps when your own downloads raise the ping.
- **Route Lab** compares the direct connection with your WireGuard VPN. It asks before it downloads test data.

## Data usage and allowances

**Data Usage** shows what each program used per day, week or month. Select a program to see only its chart.

Under **New allowance** you set how much may be used. NEXUS warns you at 50, 80, 90 and 100 percent, and then does what you chose:

| At the limit | Effect |
|---|---|
| Only tell me | One notification |
| Slow down | Limits the speed. Traffic Management must be on. |
| Block internet | Blocks the internet, but not the local network, until the period ends |

**Allow 1 more hour** opens a used-up allowance for a while. Your provider's figure is usually a few percent higher, so set the allowance a little below your real one.

## Privacy report and Security Center

**Privacy & VPN → Privacy report** lists who can see what at this moment: your provider, the operator of your tunnel, your DNS provider, websites and the local network. **Test your browser** opens a page that shows what websites can read from it.

**Security Center** has three tabs:

- **Security status:** problems first, then tips. An alert names an unusual program and the reason. Select it, then choose **I know this** or **Block this program**. An alert is a hint, no proof.
- **Network exposure:** programs that accept connections from the network, and a test of the packet size. Try the test when some sites hang.
- **Blocklists:** turn on the list of dangerous sites, the list of ads, or both. They need Private DNS. If a list blocks a site that you need, add it under **Always reachable**.

If your browser uses its own encrypted DNS ("Secure DNS" in Chrome), turn that off, or the lists do not work there.

## Network Intelligence

The page tells you whether your line is free, busy or congested, and what would help. Each recommendation states its reason and the expected effect. **Not now** hides it for a week.

Choose how much NEXUS may do:

- **Manual:** it only measures.
- **Recommended:** it explains, and you decide. This is the default.
- **Automatic:** it also holds back a program that fills the line, for at most 30 minutes. This needs Traffic Management. NEXUS measures the delay again after a minute and undoes the limit if it did not help.

**What NEXUS did** lists every action with the figures before and after, and **Undo** takes it back. For more exact figures, turn on the ping to 1.1.1.1.

## See what Chrome requests

**Network Monitor → Chrome Requests** lists every request of your Chrome: its address, the kind of site, the country, the server address and who runs that network. Choose a site on the left to see only what that site loads, and filter by country or kind.

Turn it on once:

1. Choose **Turn on**.
2. In Chrome, open `chrome://extensions` and turn on **Developer mode**.
3. Choose **Load unpacked** and select the folder that NEXUS shows.
4. Open or reload a page.

What to know:

- **Only you see the list.** It stays in the memory of the NEXUS window. Other accounts on the PC cannot read it, and closing NEXUS forgets it.
- **HTTPS is not decrypted.** The extension reports addresses only. It drops everything after "?", and it never reads passwords, cookies or page content. It does not run in incognito windows.
- **The country is an estimate.** It says where the answering server probably is. Large networks such as Cloudflare answer from the nearest of many places.
- **The kind of site** comes from a short list inside NEXUS. Other sites show "Unclassified".
- Chrome does not report its own requests or those of other extensions. Their connections are on the **Network Monitor** tab, which also shows country and network owner for every program.

The line above the list says who else can see these requests at the moment. Only a VPN server outside your network hides the sites from your internet provider.

## Data

Everything except the Chrome list is stored in `C:\ProgramData\NEXUS`. Passwords and private keys are encrypted with Windows DPAPI. History is kept for 14 days unless you change it in Settings.

NEXUS contacts these servers:

| When | Server |
|---|---|
| Private DNS is on, or you compare providers | The DNS providers that you enabled |
| Every few minutes, and when you choose Fix Connection | The websites that you added |
| You allow it in Settings, or choose Check now | 1.1.1.1 (Cloudflare), to read your public address |
| You turned a blocklist on | raw.githubusercontent.com, once a day |
| Packet size test | 1.1.1.1 (pings) |
| "Ask for my public address" on the browser test page | stun.cloudflare.com |
| Fix Connection | 1.1.1.1, 8.8.8.8 and 9.9.9.9, to test whether the internet works |

## Problems

| Problem | What to do |
|---|---|
| "The part of NEXUS with administrator rights is not running" | Choose **Start again**. In the installed version, open `services.msc` and start NEXUS |
| "Another program pretends to be the NEXUS service" | NEXUS sent nothing to it. Restart Windows. If the message returns, check this PC for malware |
| No internet after a crash | Restart the PC or start the service. It restores the settings by itself. By hand, as administrator: `"C:\Program Files\NEXUS\Nexus.Service.exe" --restore` |
| Everything should be as before | **Settings → Help and repair → Restore original network settings** |
| "The local DNS proxy could not start on port 53" | Another program uses that port, for example a DNS server or Docker |
| Speed drops to about half with Traffic Management, routing rules or a proxy | Another speed limiter such as NetLimiter counts the traffic twice. Use only one of the two |
| Chrome Requests stays empty | Check that the extension is on in `chrome://extensions` and that NEXUS is open, then reload the page |
| Private DNS is on, but a browser ignores domain rules | Turn off secure DNS in the browser, so that it uses Windows DNS |
| Some sites stop opening while Private DNS is on | Your line may not reach the addresses that public providers return. Go back to **Standard**, so that the DNS server of your network is used again |

Logs are in `C:\ProgramData\NEXUS\logs`.
