# Threat model

Who could misuse NEXUS, what stops them, and what remains. How NEXUS changes Windows and undoes it is in [NETWORK_SECURITY.md](NETWORK_SECURITY.md).

No program is free of weaknesses. This list holds what is known, and is updated with every review.

## What is worth protecting

| Asset | Where |
|---|---|
| Rights of the service (SYSTEM, or administrator in the portable copy) | Service process |
| Tunnel keys, proxy passwords, token and key for the panel | Data folder, encrypted with DPAPI |
| History of connections, DNS questions and programs | Data folder |
| Chrome requests | Memory of the window |
| Network settings of Windows | Windows, with the originals in the journal |

## Boundaries and attackers

```
other computers ──► service: DNS answers, packets, lists        attacker: website, network
other accounts  ──► pipe, folders                               attacker: another user of the PC
programs of the user without rights ──► pipe, portable folder   attacker: malware without administrator rights
window (no rights) ──► pipe ──► service (all rights)
```

Out of scope: somebody who is administrator already, and physical access to an open PC.

## Threats (STRIDE)

| | Threat | Protection |
|---|---|---|
| Spoofing | A false service receives passwords | The window checks the owner of the pipe before it sends anything |
| | A false caller commands the service | Windows names the caller, and changes need an administrator |
| | A false panel or DNS provider | HTTPS with normal certificate checks, never turned off |
| Tampering | Program files or data are replaced | Program Files, and in the portable copy a protected folder. Data for administrators only; foreign files are not trusted |
| | A driver is replaced | Hash check with the file held open |
| Repudiation | Nobody knows who changed a rule | History of changes on the PC, event list in the panel |
| Information disclosure | History or keys are read | Folder rights, DPAPI, no secrets in answers or logs |
| Denial of service | The pipe is filled | Limits for size, connections per user and silent connections |
| | A broken answer stops the service | Limits in every parser, restart by Windows |
| Elevation of privilege | A program uses the service for its aims | Fixed commands with checked values, no free program calls, no paths to other computers |

## Risk register

F1 to F8 come from the review of 2026-12-28.

| # | Finding in 1.3.0 | Severity | Likelihood | Fix in 1.4 | Verified by |
|---|---|---|---|---|---|
| F1 | Portable copy: a program without rights replaces a file in `app`, and the part with rights runs it | High | Medium | The part with rights runs from a copy in `Data\program` that only administrators can change | Unit, system test "portable" |
| F2 | Files that somebody planted in the data folder before the first start were trusted | Medium | Low | Links are removed, permissions reset, a foreign journal is put aside. Setup moves a foreign folder away | System test "portable" |
| F3 | The window did not check who owns the pipe | Medium | Low | Owner must be Windows or the administrators | Unit, system |
| F4 | Setup allowed a folder that every user can change | Medium | Low | Only folders in Program Files | Not tested yet, because 1.4 has no setup program |
| F5 | One user could take all 16 connections | Low | Low | 32 connections, 8 per user, silent ones end after 10 seconds | Unit |
| F6 | Paths to other computers made the service sign in there | Low | Low | Only paths with a drive letter | Unit |
| F7 | Other containers on the server can reach the panel past Traefik and invent addresses | Low | Low | Not fixed, described in the configuration. Not deployed | – |
| F8 | Panel: the right to change was enough to create codes and policies | Low | Low | Creating needs the right to create | Server test |

## What remains

- **The first start of the portable copy trusts its folder.** A program that changes the files *before* you open NEXUS gets the rights you grant at the prompt. The files are not signed, so Windows cannot notice. Keep the folder where only you can write; the installed version does not have this problem.
- **In the portable copy, stored keys are encrypted for your account.** Programs of your account that can read the database could decrypt them. The folder permissions are what keeps them out.
- By default, programs that run under an administrator account can send commands to NEXUS without a prompt. **Require administrator elevation for every change** closes this in the installed version.
- The kill switch fails open if the service crashes.
- Files are not signed.
