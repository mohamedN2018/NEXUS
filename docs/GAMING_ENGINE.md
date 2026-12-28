# Gaming engine

Code: `src/Nexus.Domain/Gaming.cs` (rules and figures), `src/Nexus.Engine.Gaming` (detection, probes, route lab), `src/Nexus.Service/GamingModule.cs` (session).

## Limits that are kept on purpose

- Games are recognised by the path of their program file. NEXUS asks Windows for that path only. It does not read or change game memory, loads nothing into a game and does not touch anti-cheat systems.
- No figure is guessed. A server that does not answer is shown as "not measured", not as 0 ms or 100% loss.
- The route of a running game is never changed. While a game runs, starting or stopping a tunnel or the packet engine is refused, because it would cut the connection. A tunnel that was already wanted, for example after a restart of the service, still starts.
- A lower ping is not promised. NEXUS can only keep traffic of this PC from filling the line.

## Detection

1. The user's own list, in both directions: added games and "not a game".
2. Steam libraries (`libraryfolders.vdf`, `appmanifest_*.acf`) and Epic manifests.
3. `known-games.txt`: file names of well-known online games.

Library files can be written by normal users, and the service runs as SYSTEM. They are therefore used only as names, limited in size, and network paths are ignored.

The service looks at the running processes every two seconds. A game counts as ended when its program has been gone for 10 seconds. Sessions under one minute are not stored.

## Measurement

`ServerFinder` picks the address with the most game traffic of the last seconds. Real-time UDP counts more than web connections, and a change needs a clear lead.

| Source | How | Meaning |
|---|---|---|
| Connection | Windows' own counters of the game's TCP connection (`GetPerTcpConnectionEStats`) | The real round trip. Nothing is sent |
| Ping | Echo request to the same address, on the same route | An estimate. The app says so |
| None | The server is silent, or a proxy is in use | No figure, with the reason |

With the packet engine running, the game's connection ends inside this PC. NEXUS then reads the counters of the connection it opened for the game.

Loss needs at least 20 attempts, and so does P95. Jitter is the mean change between neighbouring samples. Figures of two servers are never mixed.

## Profiles

| Profile | Others: download | Others: upload | Measured every | Left out of the limit |
|---|---|---|---|---|
| Competitive | 15% | 15% | 2 s | Voice chat |
| Casual | 50% | 50% | 5 s | Voice chat |
| Gaming and streaming | 30% | 15% | 3 s | Voice chat, OBS and similar |
| Gaming and downloads | What is left | What is left | 5 s | Voice chat |
| Cloud gaming | 15% | 25% | 2 s | Voice chat |

The game gets high priority, everything else low priority and the share above. This goes through `TrafficModule.SetSource(PolicySource.Gaming, …)`, so user rules and allowances win. It needs Traffic Management and the speed of the line. Without them the app says that nothing is held back, and why.

## Route lab

| Case | Route | Other traffic |
|---|---|---|
| A | Direct | Unlimited |
| B | Direct | Held at the share of the standard profile |
| C | WireGuard | Unlimited |
| D | WireGuard | Held at the share of the standard profile |

Each case is measured on a quiet line and, only after a confirmation that names the size, during a download from `speed.cloudflare.com`. The size is an upper limit. The lab uses its own sockets, bound to one route, and changes no route or tunnel. A tunnel that is not connected is reported as not measured.

A route is called better only when it is at least 5 ms and 10% better, and loses at most one percentage point more.
