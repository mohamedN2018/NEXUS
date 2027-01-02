# Privacy model

## Data that NEXUS keeps

Everything stays on this PC. There is no telemetry and no account.

| Data | Where | How long | Readable by |
|---|---|---|---|
| Connections, DNS names, blocked connections, site checks | `C:\ProgramData\NEXUS\nexus.db`, or `Data\nexus.db` in the copy without installation | The chosen number of days. Can be turned off | Files: SYSTEM and administrators. Through the app: every signed-in user of this PC |
| Usage per hour and program | Same | 366 days | Same |
| Private keys and proxy passwords | Same, encrypted with DPAPI | Until the profile is deleted | The service only. Never sent to the app |
| Allowed programs with publisher and SHA-256, known devices with the names you gave them, networks and ports | Same | Until they are removed or the data is deleted | Same as connections |
| Settings file | Where you save it | Until you delete it | Whoever has the file. It names your programs and sites, but holds no keys, passwords or history |
| Chrome requests | Memory of the app | Until NEXUS is closed | Only the user of that window |
| Result of the browser test page | The page | Until it is closed | Only that user |

## Contacts that NEXUS makes by itself or on request

| Contact | When |
|---|---|
| The chosen DNS providers | Private DNS or a stricter mode is on, or their speed is compared |
| Sites on the Websites page | At the interval that the user chose |
| 1.1.1.1, 8.8.8.8 and 9.9.9.9, port 443 | A checked site fails, to find out whether the whole internet is down |
| 1.1.1.1 for the public address | **Check now** |
| 1.1.1.1 through a proxy or tunnel | Test of a tunnel profile |
| `stun.cloudflare.com` | Button on the browser test page |
| `raw.githubusercontent.com` | A blocklist is on: first download, then once a day |
| `www.spamhaus.org` | **Block dangerous networks** is on: first download, then once a day |
| `easylist.to`, `easylist-downloads.adblockplus.org`, `raw.githubusercontent.com` | The ad blocker in Chrome is on: once a day, by Chrome |
| `api.github.com` | **Look for new versions** is on: once a day. Or on **Check now** there |
| `github.com` and its download server | **Update now**, or a new version when **Install new versions by itself** is on |
| `speed.cloudflare.com` | Route Lab, after confirming the amount of data |
| Ping to 1.1.1.1 | Packet size test, the ping option of Network Intelligence, or its automatic level |
| Ping to the test address or 1.1.1.1 | Route Lab |
| Ping to a game server | A UDP game runs and detection is on |

## What each mode hides

| Observer | Standard | Private DNS | Tunnel |
|---|---|---|---|
| Internet provider | Sees sites and addresses | Sees addresses and usually site names (SNI) | Sees only the tunnel server |
| DNS provider | The provider's or router's DNS sees names | The chosen provider sees names | The chosen provider sees names |
| Tunnel operator | – | – | Sees what the internet provider saw before |
| Websites | See your address | See your address | See the tunnel's address |

No mode makes you anonymous. Websites can still recognise a browser by its account, cookies and properties. The [privacy report](SECURITY_CENTER.md) shows the state at this moment.
