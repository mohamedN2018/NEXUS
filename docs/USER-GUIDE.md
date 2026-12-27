# NEXUS user guide

## Install, update, remove

Run `NEXUS.exe` and approve the administrator prompt. Setup installs the app and one Windows service, also named NEXUS.

| Option in setup | Meaning |
|---|---|
| Desktop shortcut | Adds an icon to the desktop |
| Start NEXUS with Windows | Opens the app in the tray when you sign in. The service always starts with Windows. |
| Allow network drivers | Only needed for tunnels and routing rules. You can also decide later. |

To update, run the newer `NEXUS.exe`. Settings are kept. To remove NEXUS, use **Settings → Apps** in Windows. This restores your network settings, and asks whether to delete your data too.

Closing the window keeps NEXUS in the tray, so that alerts still arrive. Choose **Exit** in the tray menu to close the app. Monitoring and rules continue in the service.

## Privacy modes

Choose a mode under **Local VPN**.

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

## A website does not open

1. Open **Smart Connectivity**, enter the address and choose **Fix Connection**.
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

- **Applications → Block** stops one program. **Pause** blocks it for a while.
- **Firewall → New rule** combines program, address, port and protocol. Fill in minutes for a temporary rule, or two times for a daily one.
- A domain rule stands alone. It works through NEXUS DNS, so it needs Private DNS or a tunnel mode.
- **Switch policy** changes to allowlist mode, where only listed programs can connect.

## Data

Everything is stored in `C:\ProgramData\NEXUS`. Passwords and private keys are encrypted with Windows DPAPI. History is kept for 14 days unless you change it in Settings.

NEXUS contacts these servers:

| When | Server |
|---|---|
| Private DNS is on, or you compare providers | The DNS providers that you enabled |
| Every few minutes, and when you choose Fix Connection | The websites that you added |
| You allow it in Settings, or choose Check now | 1.1.1.1 (Cloudflare), to read your public address |
| Fix Connection | 1.1.1.1, 8.8.8.8 and 9.9.9.9, to test whether the internet works |

## Problems

| Problem | What to do |
|---|---|
| "Service not running" | Open `services.msc` and start NEXUS, or run setup again |
| No internet after a crash | Restart the PC or start the service. It restores the settings by itself. By hand, as administrator: `"C:\Program Files\NEXUS\Nexus.Service.exe" --restore` |
| Everything should be as before | **Settings → Restore original network settings** |
| "The local DNS proxy could not start on port 53" | Another program uses that port, for example a DNS server or Docker |
| Private DNS is on, but a browser ignores domain rules | Turn off secure DNS in the browser, so that it uses Windows DNS |

Logs are in `C:\ProgramData\NEXUS\logs`.
