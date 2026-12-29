# Network security

What NEXUS trusts, what it changes in Windows, and how those changes are contained. Privacy is covered in [PRIVACY_MODEL.md](PRIVACY_MODEL.md).

## Boundaries

| From | To | Protection |
|---|---|---|
| App, any signed-in user | Service (SYSTEM) | Local pipe. The app checks that Windows or an administrator owns it. Remote callers are refused, one user gets at most 8 of 32 connections, reading needs an interactive user, changes need an administrator, frames are limited to 1 MB and validated |
| Chrome | App | Native messaging and a pipe that belongs to the same user. The bridge checks its owner |
| Network | Service | Local DNS proxy on 127.0.0.1 only. The packet engine reads headers, SNI and HTTP Host, never content |
| Internet | Service | Encrypted DNS and blocklists over HTTPS with normal certificate validation |

By default a program that runs under an administrator account can command the service without elevation. **Lock changes** in the settings closes this.

## What NEXUS never does

It installs no root certificate, decrypts no HTTPS, injects no code, and changes no rule of Windows Firewall. It loads only the signed WireGuard and Wintun drivers, after a hash check and consent.

## Changes to Windows

| Change | How it ends |
|---|---|
| Filters in the Windows Filtering Platform | With the service process (dynamic session) |
| Wintun and WireGuard adapters, their addresses and routes | With the service process |
| DNS servers of the adapters | Journal, undone at stop, at the next start, by recovery or at uninstall |
| Host route to a WireGuard server | Journal, as above |

Details: [ARCHITECTURE.md](ARCHITECTURE.md#never-leave-the-network-broken).

## Order of decisions

Every group can block, and none can allow what another one blocks. A connection needs a yes from all:

1. Internet lock
2. Kill switch, protection against DNS and IPv6 leaks, VPN-only programs
3. Used-up allowances that block
4. Blocked countries and dangerous networks, unless the address is an exception
5. A mode that refuses connections from other devices
6. Rules of the user, then the policy: allow, ask, or only listed programs

For speed, the rule of the user for a program goes first, then the gaming mode, then Network Intelligence. The limits of allowances and of the whole PC apply in addition.

## Known gap

All blocks fail open, also the kill switch and the internet lock: if the service crashes, traffic uses the normal connection until Windows restarts it, normally after a second.
