# Product audit

State of version 1.3.0 on 2026-12-28, and what version 1.4 does about it. Measured on the development PC (Windows 11, Intel i5-14600K). Threats and security risks are in the [threat model](THREAT_MODEL.md).

## A. Product

NEXUS is a working product with one user, not a prototype. All 14 sections do real work, and [the feature matrix](FEATURE_MATRIX.md) names the few that are not proven on a real network.

| | State |
|---|---|
| Complete | Monitoring, encrypted DNS, firewall, WireGuard and proxies, kill switch, limits per program, allowances, gaming measurements, security checks, website repair, portable copy |
| Written, not proven in reality | Priorities, folder and whole-PC limits, automatic action of Network Intelligence, browsing through a remote WireGuard server |
| Not in use | Gateway and control panel: tested in Docker only. The owner's server is on the same line as the PC, so a tunnel would hide nothing |
| Missing | Explanations in the app, preview of effects, first-run help, system theme, search, automatic updates, code signing |

**The gap is not in functions. It is in how well a person can understand and trust them.**

## B. Architecture

| Good, keep | Fragile | Action |
|---|---|---|
| One service with rights, one window without. Decisions in `Nexus.Domain`, free of Windows calls. No circular references between projects | `NexusCore` (661 lines) holds settings, rules, modes and the main loop | Leave. New features are modules already, and splitting it now risks the network code without a gain for users |
| One place decides on speeds (`PolicyArbiter`). Network Intelligence only submits wishes | Pages are found by their position (`OpenPage(6)`) | Kept, because the service sends positions too. New code uses types |
| Every lasting change to Windows is written down before it is made | 1,068 lines of markup in `Pages.xaml`, with sizes written into each page | Shared styles and panels, page by page |
| 347 automatic tests, 14 system tests | No test of the interface | New: `tests/Nexus.UiTests` |

## C. Security

An independent review of the code found 1 high, 3 medium and 4 low risks, and nothing critical. The high one was in the portable copy of 1.3.0: programs without rights could have become administrator. All eight are listed with their state in the [threat model](THREAT_MODEL.md#risk-register).

`dotnet list package --vulnerable` reports no known weakness in any package.

## D. Interface

| # | Finding | Priority | State |
|---|---|---|---|
| U1 | **Jumps between pages can end on an empty page.** "Limit speed…", "Fix Connection", and links in alerts and recommendations. Found by the new interface test | High | Fixed |
| U2 | Private DNS, kill switch and tunnel modes change the connection without saying what will happen | High | Fixed: preview of effects |
| U3 | "Turn Private DNS on or off" does not say what is on now | High | Fixed |
| U4 | 14 entries in one flat list. On a 720p screen, Settings is below the edge | Medium | Fixed: groups, narrow bar, Settings always visible |
| U5 | The overview shows 15 equal figures and does not answer "am I protected?" | Medium | Fixed |
| U6 | If the service is not running, the portable copy tells the user to start a Windows service that does not exist there | Medium | Fixed |
| U7 | Errors say what failed, but not whether protection and internet still work | Medium | Fixed |
| U8 | Empty tables look broken | Medium | Fixed |
| U9 | Settings without explanation, standard value or way back | Medium | Fixed |
| U10 | In Arabic, "231 KB" is shown as "KB 231" | Medium | Fixed |

## E. Window sizes

Measured with `build/ui-test.sh`: every page, six sizes, two languages.

| # | Finding | Priority | State |
|---|---|---|---|
| R1 | The smallest window (980 × 620) does not fit on 1920 × 1080 at 200 % or 1366 × 768 at 125 % scaling | High | Fixed: 800 × 480 |
| R2 | The overview always has five columns, so its labels are cut in a narrow window | Medium | Fixed: columns follow the width |
| R3 | Table headings are cut, mostly in Arabic | Medium | Fixed: less important columns make room |
| R4 | The navigation always takes 220 units | Medium | Fixed: can be narrow, and is by itself in a small window |

## F. Can users understand it?

Before 1.4 nothing in the app explained these: the four modes, kill switch, allowlist mode, packet engine, priorities, blocklists, packet size, route lab, automation level, elevation lock, "resent packets". Each page now has an explanation with the same ten questions, and each disruptive change has a preview. See the [design system](DESIGN_SYSTEM.md#explaining-features).

## Accessibility

| # | Finding | Priority | State |
|---|---|---|---|
| X1 | 38 input fields and boxes have no name for screen readers | High | Fixed, tested |
| X2 | Fixed colours ignore the contrast themes of Windows | Medium | Fixed, colours not yet checked by eye in a contrast theme |
| X3 | No keyboard way to search, help or the sections | Low | Fixed: Ctrl+K, F1, Ctrl+B |

States differ in shape and text as well as colour, already before 1.4.

## Performance

Version 1.3.0, window open, 30 seconds:

| Process | Processor (one core) | Private memory |
|---|---|---|
| Service | 3.1 % | 52 MB |
| Window | 0.3 % | 260 MB |

The packet engine reaches 529 to 1,241 Mbit/s and adds 0.3 to 0.5 ms ([details](PROJECT_STATUS.md)). There is no urgent bottleneck. Targets for 1.4: not above these values by more than a tenth.

## G. Priorities

| Priority | What | Why |
|---|---|---|
| Critical | – | |
| High | Security F1, U1 to U3, R1, X1 | Rights for foreign programs; functions that seem broken; changes to the connection without warning; window or fields that some people cannot use |
| Medium | Security F2 to F4, U4 to U10, R2 to R4, X2 | Need a special situation, or slow people down without stopping them |
| Low | Security F5 to F8, X3 | Small effect, or not in use yet |
| Later | Code signing, automatic updates, page positions, splitting `Pages.xaml` | Need a certificate or a public place for releases, or have no effect for users |

## H. Safe to do, and what needs a decision

**Safe:** everything above. No existing function, command, setting or stored data changes its meaning.

**Needs the owner's decision first:**

- Anything on the server, and publishing the panel or gateway.
- Buying a certificate for signing. Without it, Windows warns at the first start.
- Automatic updates: they need signing and a place for releases that the program can read without a password.
- Checks on GitHub (Actions, Dependabot): they use the owner's account and send e-mails. `build/security.ps1` does the same checks locally.

## Where the requested documents are

| Asked for | Here |
|---|---|
| System design, data flow, modules and their dependencies, error handling | [ARCHITECTURE.md](ARCHITECTURE.md) |
| Security architecture | [THREAT_MODEL.md](THREAT_MODEL.md), [NETWORK_SECURITY.md](NETWORK_SECURITY.md) |
| Interface, navigation, preview of effects, window sizes | [DESIGN_SYSTEM.md](DESIGN_SYSTEM.md), [UI_NAVIGATION.md](UI_NAVIGATION.md) |
| API reference | [API_REFERENCE.md](API_REFERENCE.md) |
| Tests | [TESTING_STRATEGY.md](TESTING_STRATEGY.md) |
| Release readiness, results | [PROJECT_STATUS.md](PROJECT_STATUS.md) |
