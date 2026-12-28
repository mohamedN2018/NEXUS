# Privacy model

## Data that NEXUS keeps

Everything stays on this PC. There is no telemetry and no account.

| Data | Where | How long | Readable by |
|---|---|---|---|
| Connections, DNS names, blocked connections, site checks | `C:\ProgramData\NEXUS\nexus.db` | The chosen number of days. Can be turned off | Files: SYSTEM and administrators. Through the app: every signed-in user of this PC |
| Usage per hour and program | Same | 366 days | Same |
| Private keys and proxy passwords | Same, encrypted with DPAPI | Until the profile is deleted | The service only. Never sent to the app |
| Keys of this PC for a control panel, access token | Same, encrypted with DPAPI | Until you leave the panel or remove the token | The service only. Never sent to the app |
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
| `raw.githubusercontent.com` | A blocklist is on: first download and updates |
| `speed.cloudflare.com` | Route Lab, after confirming the amount of data |
| Your own control panel | This PC is registered there: once a minute, more often while something is wrong |
| Ping to your gateways | **Measure** on the Gateway page |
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

## What your own server learns

| Part | Learns | Never learns |
|---|---|---|
| Control panel | Name of the PC, its public keys, NEXUS version, time of contact, byte totals per day | Sites, programs, connection history, private keys |
| Gateway | Bytes per device. As a VPN server it carries the traffic, so the server could see destination addresses. NEXUS Gateway does not record them | Content of HTTPS |

A test searches the database, the logs and the gateway's files for the address of a visited site and must not find it.
