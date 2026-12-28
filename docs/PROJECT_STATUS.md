# Project status

Updated with every milestone. The state of each single feature is in the [feature matrix](FEATURE_MATRIX.md).

## Milestones

| Version | Milestone | State |
|---|---|---|
| 1.0 | Monitoring, DNS, firewall, tunnels, website repair, installer | Released |
| 1.1 | M0 Foundation: sections, policy arbiter, database version 2 | Done |
| 1.1 | M1 Data usage and local allowances | Done, confirmed by system tests |
| 1.1 | M2 Traffic management and VPN-only programs | Done, confirmed by system tests. Engine speed is above the target, see below |
| 1.1 | Chrome Requests, country and network owner | Done, checked with Chrome 159 |
| 1.1 | [M3 Gaming](GAMING_ENGINE.md): detection, measurements, profiles, route lab | Done, confirmed by a system test with a stand-in for a game, not yet with a real match |
| 1.1 | [M4 Privacy report, Security Center, blocklists](SECURITY_CENTER.md) | Done, confirmed by a system test |
| 1.1 | [M5 Network Intelligence](NANI_DESIGN.md): explained recommendations, one automatic action | Done, 33 unit tests. Holding a program back on a full line is not confirmed in reality, see below |
| 1.1 | M6 Security review, upgrade test, release | Done, 13 findings of the review fixed |
| 1.2 | S1 [Control panel](SERVER_DEPLOYMENT.md): accounts, roles, allowances, audit log | Done, tested in local Docker |
| 1.2 | S2 [WireGuard gateway](GATEWAY.md), alone or with the panel | Done, tested in local Docker |
| 1.2 | S3 Gateway Management and VPN Devices in NEXUS | Done, confirmed by system tests |
| 1.2 | S4 The real Windows service with the real server in Docker | Done, confirmed by the system tests "managed gateway" and "panel exception" |
| 1.2 | S5 Deployment on the owner's server | Not done. The owner's server is on the same internet line as the PC, so a tunnel to it would hide nothing |
| 1.3 | Portable copy without installation | Done, confirmed by a system test and by opening the real folder. Without a new setup program |
| 1.4 | [Audit](PRODUCT_AUDIT.md), [threat model](THREAT_MODEL.md), fixes of the security review | Done. One finding is open; it concerns only a server that is not in use |
| 1.4 | New interface: look, menu, help on every page, preview of effects, settings, search, small screens | Done, checked by the interface test. Not yet judged by other people or with a screen reader |
| 1.4 | Locked packages, list of parts, checks for known weaknesses and secrets | Done, runs with every build |

Planned features do not appear in the app until they work.

## Test results

2026-12-28, Windows 11, Intel i5-14600K.

| Tests | Version 1.1 | Version 1.2 |
|---|---|---|
| Unit and integration tests | 325 of 325 | 345 of 345 |
| Windows system tests | 12 of 13, one skipped | 14 of 14. "speed limits" and "security" needed a second run, because the internet line lost packets during the first |
| Control panel | | 38 of 38 |
| Gateway in Docker, and its logic | 8 of 8 | 8 of 8, and 5 of 5 |
| Panel, two gateways and devices together | | 11 of 11 |

Two reviews of version 1.2 found 19 problems. All are fixed.

Version 1.3: 347 of 347 unit and integration tests. The system tests "portable", "private dns" and "dns crash recovery" passed. The other system tests were not repeated, because their code did not change. The setup program of 1.3 was not tested and is not published. The fix for manual IPv6 DNS servers is not confirmed on a real adapter.

### Version 1.4

2026-12-29, same PC. The system tests ran against the program files of the published package, not a development build.

| Tests | Result |
|---|---|
| Unit and integration | 362 of 362 |
| Interface, six sizes, both languages and themes | No problem found |
| System | 14 of 15 passed, "automation" was skipped |
| Known weaknesses, secrets, licences, drivers | No problem found |

- **Second runs.** "monitoring" failed while two network traces of earlier test runs were still open in Windows, and passed after they were closed. "speed limits" passed in the second run: on a line that loses packets, one download reached only 0.62 of 1 Mbit/s. "portable" first failed because of two mistakes in the test itself.
- **Found by these runs and fixed:** after a crash, Windows can keep the old network adapter for half a minute, and tunnels did not start until then.
- **Not repeated:** "managed gateway", because it needs the server in Docker and its code did not change. The setup program of 1.4 is neither tested nor published.
- **Update tried on the real copy:** 1.3.0 was closed with Exit and replaced by the package. 1.4 opened with one prompt and kept the history.
- **Not tested:** contrast themes by eye, a screen reader.

| Used resources, side by side with 1.3.0 for a minute | 1.3.0 | 1.4 |
|---|---|---|
| Service, share of one core | 3.4 % | 3.2 % |
| Service, private memory | 39 MB | 41 MB |
| Window with the overview open, share of one core | 1.3 % | 1.5 % |
| Window, private memory | 117 MB | 119 MB |

The window stood outside of the screen during this, so that nobody could click into it. Drawing may be missing in its figures. While somebody used the 1.4 window, it took 4 to 7 % of one core and up to 198 MB.

### Automation

Skipped in 1.1 and 1.4, and not repeated for 1.2: the system test "automation". It measured the quiet line, but it needs a download that fills the line for two minutes, and the public test servers slow this address down after a few seconds. In 1.4 they delivered 4 to 5 Mbit/s on a line of 20. Recognising and holding back the program that fills the line is therefore proven by unit tests only. It never happens by itself unless you choose the automatic level.

| Packet engine, measured on this PC without the internet line | Target | Result |
|---|---|---|
| Download through the engine | 300 Mbit/s | 411 to 1241 Mbit/s |
| Added delay (P95) | under 1 ms | 0.3 to 1.0 ms |
| Download limit of 50 and 5 Mbit/s | exact | 49.7 to 49.8 and 4.99 to 5.00 |
| UDP download and TCP upload limit of 5 Mbit/s | exact | 4.98 and 5.00 |

## Decisions

- **No kernel driver of our own.** Windows has no interface that limits downloads per program. NEXUS uses its packet engine with the signed Wintun driver instead. A custom driver would need Microsoft's signature.
- **One place decides.** `PolicyArbiter` combines all speed rules. The user's rule for a program always wins over automation, and allowances and the limit for the whole PC always apply. Blocking happens below it, in the firewall.
- **One switch for the engine.** Turning the engine on or off cuts open connections, so features never do this by themselves.
- **Two kinds of allowances.** Those in NEXUS are a help for one PC and can be changed by its administrator. Those of the control panel are counted and enforced by the gateway.
- **The gateway decides by itself.** It counts, limits and blocks with its last orders, so a panel that is away stops no tunnel and loses no usage.
- **The panel never gets private keys or visited sites.** Each PC creates its own keys and signs its requests.

## Known limitations

They are listed in the [architecture document](ARCHITECTURE.md#known-limitations).
