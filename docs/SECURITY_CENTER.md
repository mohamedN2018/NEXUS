# Protection and privacy report

Code: `src/Nexus.Domain/Security.cs` (rules), `src/Nexus.Engine.Security` (Windows readers, signatures, blocklists), `src/Nexus.Service/SecurityModule.cs` (scans, alerts, lists).

## Principles

- The scan only reads. Every change is made by the user on the page that owns it.
- What Windows does not tell is shown as "unknown", never as good.
- An alert states a fact and its reason. It does not claim that a program is harmful, and NEXUS does not replace an antivirus program.
- Nothing leaves the PC. The only downloads are the blocklists, after consent.

## Privacy report

`PrivacyReport.Build` answers for five parties what they can see: internet provider, tunnel operator, DNS provider, websites, local network. It uses the measured state. If Tunnel mode is chosen but the tunnel is down, the report says that websites see the real address. One split tunnelling rule turns "does not see it" into "sees a part".

**Test your browser** writes `browser-test.html` to `%LOCALAPPDATA%\NEXUS` and opens it. Its content security policy forbids all requests. It shows local WebRTC addresses and properties that make a browser recognisable. The public address needs a STUN question to `stun.cloudflare.com`, which is sent only by its button.

## Checks

Every five minutes, and on **Check again**:

| Area | Source |
|---|---|
| Firewall, virus protection, updates | Windows Security Center (`WscGetSecurityProviderHealth`) |
| Network category | Network List Manager |
| Remote Desktop, SMB 1, proxy | Registry, read only |
| Open ports and their programs | TCP table. Not tested from outside |
| Redirections in the hosts file | `drivers\etc\hosts` |
| Products that can read HTTPS | Names of known products in the root certificate store |
| IPv6 address with the hardware address in it | Addresses of the adapters (EUI-64) |
| DNS, tunnel, kill switch, blocklists | State of NEXUS |

Sensitive services count as a problem in a public network and as advice in a private one.

## Alerts

| Alert | Rule |
|---|---|
| Name of a Windows program | For example `svchost.exe` outside the Windows folder |
| Changed after signing | The signature in the file does not match its content |
| Pretends to be a document | For example `invoice.pdf.exe` |
| Unsigned from a temporary folder | Also the recycle bin. Only programs that go online |
| Unsigned from Downloads | For information, without a notification |
| Many devices on administration ports | 30 or more addresses within a minute, for example on 445, 22 or 3389 |
| Dangerous site | A name on the threat list was asked for and blocked |
| Dangerous address | A program tried to reach a network on the list below |
| Replaced program | An allowed file changed and has another publisher, or none |
| New device | A hardware address that was never seen in this network. The first hour in a new network only learns |
| Router changed | The same network adapter and router address, but another hardware address |
| DNS changed | Fixed DNS servers of Windows changed, and not by NEXUS |
| New open port | In a public network, a program outside the Windows folder accepts connections on a port below 49152 that was not open before |

Signatures are checked with `WinVerifyTrust` without revocation lookups, so nothing is sent. Files over 300 MB and files on network drives are left out. Programs in the Windows folder are often signed in catalogues and not in the file, so they are not judged by signature.

**I know this** ends an alert for good. The same alert otherwise comes back after a day at the earliest.

## Blocklists

| List | Source | Level |
|---|---|---|
| Phishing and malware sites | HaGeZi Threat Intelligence Feeds, mini | Basic, Balanced |
| The same, long list | HaGeZi Threat Intelligence Feeds, medium | Strict, Aggressive |
| Ads and tracking | HaGeZi Multi Light | Balanced |
| The same, long list | HaGeZi Multi Pro | Strict |
| The same, the most complete list | HaGeZi Multi Ultimate | Aggressive |
| Windows with ads | HaGeZi Pop-Up Ads | Aggressive |
| Usage data of Windows and Office | HaGeZi Windows/Office Tracker | Balanced, Strict, Aggressive |

- The lists are not part of NEXUS. They are downloaded from GitHub after the user turns them on, then once a day, on the route of the current mode.
- A download replaces the old list only if it is complete and has at least 1,000 domains (100 for the short list of Windows).
- Names are kept as 64-bit hashes, about one megabyte for each 130,000 domains. A listed domain includes everything below it.
- Basic domains such as `microsoft.com` and `google.com` are never blocked, even if a list contains them.
- **Pause** lets everything through for 10 minutes, to find out whether a list breaks a site.
- The lists work through Private DNS, for the whole PC. A browser with its own encrypted DNS goes past them.
- They know names of sites only. Ads from the same server as the content need the [Chrome extension](BROWSER_EXTENSION.md).

## Dangerous networks

**Block dangerous networks** uses the DROP list of The Spamhaus Project: networks that were taken over by criminals or are used only by them. NEXUS downloads it after consent, then once a day, and gives it to the filter engine of Windows. It works without Private DNS. Private addresses are never blocked, and **Addresses that stay reachable** holds exceptions.

## Packet size (MTU)

Echo requests with "don't fragment" to 1.1.1.1 find the largest packet that arrives in one piece. If large packets vanish without a message, the page says so, because this makes sites hang.
