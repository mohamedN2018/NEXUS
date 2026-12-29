# Traffic management

Code: `src/Nexus.Domain/Policy.cs` (rules and `PolicyArbiter`), `src/Nexus.Engine.Vpn/BandwidthShaper.cs` and `TunStack.cs` (engine), `src/Nexus.Service/TrafficModule.cs`.

## Why a packet engine

Windows has no interface that limits downloads per program. With Traffic Management on, a Wintun adapter takes the default route and the service passes every connection on. A limit makes the sender slow down and loses nothing.

Without the switch the engine does not run for speed limits, and costs nothing. Turning it on or off cuts open connections once, so no feature does this by itself.

## Rules

A rule has a target (program, folder, this PC), limits for download and upload, a priority, optional hours and days, and an optional end. A boost is a rule with an end.

It can be narrowed to sites, addresses, ports, and TCP or UDP. It can give the limit to each connection on its own instead of to all together. **Full speed** takes its connections out of every wider limit.

**Speed → Live speed** makes the same rules: a number in the row of a program limits the program, and one in the row of a connection limits that site for that program.

`PolicyArbiter` decides for each program:

1. The user's most exact rule counts: a rule for certain sites, addresses or ports before one without, then program before folder.
2. Without one, the gaming mode counts, then [Network Intelligence](NANI_DESIGN.md).
3. The limits for this PC and of used-up allowances apply in addition.

## Line speed

Priorities need the speed of the line. NEXUS then sends at most 95 percent of it, so that the queue does not build up in the router, where nobody can order it. High priority goes first, and every class keeps at least 5 percent.

Measured on a line of 20 Mbit/s with eight downloads: 30 to 140 ms of extra delay without Traffic Management, none with it. A figure that is too high removes this effect. Network Intelligence notices that and says so.

## Performance

| Measured inside one PC | Result |
|---|---|
| Download through the engine | 411 to 1241 Mbit/s |
| Limit of 50 and 5 Mbit/s | 49.7 to 49.8 and 4.99 to 5.00 Mbit/s |

On a line faster than about 500 Mbit/s the engine can become the limit.

## Limits

- Only this PC, and only traffic to the internet. The local network is not limited.
- IPv4 only, so IPv6 is blocked for limited programs.
- The site of a connection comes from the start of the connection or from DNS. A connection that hides it (Encrypted Client Hello) can miss a rule for a site.
- Other programs that limit speed see engine traffic twice, for example NetLimiter.
- More under [Known limitations](ARCHITECTURE.md#known-limitations).
