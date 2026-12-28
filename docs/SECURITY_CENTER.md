# Security Center and privacy report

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

Signatures are checked with `WinVerifyTrust` without revocation lookups, so nothing is sent. Files over 300 MB and files on network drives are left out. Programs in the Windows folder are often signed in catalogues and not in the file, so they are not judged by signature.

**I know this** ends an alert for good. The same alert otherwise comes back after a day at the earliest.

## Blocklists

| List | Source | Size on 2026-12-28 |
|---|---|---|
| Phishing and malware sites | HaGeZi Threat Intelligence Feeds, mini | 130,537 domains |
| Ads and tracking | HaGeZi Multi Light | 101,095 domains |

- The lists are not part of NEXUS. They are downloaded from GitHub after the user turns them on, then once a day, on the route of the current mode.
- A download replaces the old list only if it is complete and has at least 1,000 domains.
- Names are kept as 64-bit hashes, about one megabyte for each 130,000 domains. A listed domain includes everything below it.
- Basic domains such as `microsoft.com` and `google.com` are never blocked, even if a list contains them.
- The lists work through Private DNS. A browser with its own encrypted DNS goes past them.

## Packet size (MTU)

Echo requests with "don't fragment" to 1.1.1.1 find the largest packet that arrives in one piece. If large packets vanish without a message, the page says so, because this makes sites hang.
