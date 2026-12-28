# Network security

What NEXUS trusts, what it changes in Windows, and how those changes are contained. Privacy is covered in [PRIVACY_MODEL.md](PRIVACY_MODEL.md), the server in [GATEWAY.md](GATEWAY.md).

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

1. Kill switch and VPN-only programs
2. Firewall rules of the user
3. Used-up allowances that block
4. Speed rules of the user for a program
5. Gaming Accelerator, then Network Intelligence

The limits of allowances and of the whole PC apply in addition to 4 and 5.

## Control panel

- Only `https`, with normal certificate checks and without following redirects.
- Every request of this PC is signed with a key that never leaves it. The panel refuses repeated and old requests.
- While the kill switch is on, only the NEXUS service may reach the panel, at one address and port. Without this exception a dead gateway could never be replaced.
- Settings from the panel are checked before use. They can name a gateway and an address for this PC, and nothing else.
- A panel cannot turn off the kill switch or change your rules. If it removes this PC, traffic stays blocked until you decide.

## Known gap

The kill switch fails open: if the service crashes, traffic uses the normal connection until Windows restarts it, normally after a second.
