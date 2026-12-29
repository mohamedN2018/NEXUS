# Threat model

Who could misuse NEXUS, what stops them, and what remains. How NEXUS changes Windows and undoes it is in [NETWORK_SECURITY.md](NETWORK_SECURITY.md).

No program is free of weaknesses. This list holds what is known, and is updated with every review.

## What is worth protecting

| Asset | Where |
|---|---|
| Rights of the service (SYSTEM, or administrator in the portable copy) | Service process |
| Tunnel keys, proxy passwords | Data folder, encrypted with DPAPI |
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
| | A false DNS provider or list source | HTTPS with normal certificate checks, never turned off |
| Tampering | Program files or data are replaced | Program Files, and in the portable copy a protected folder. Data for administrators only; foreign files are not trusted |
| | A driver is replaced | Hash check with the file held open |
| | An allowed program is replaced by another file | Publisher and SHA-256 are remembered. Any other file asks again |
| | A settings file from somebody else weakens the protection | It is shown before it is used, needs an administrator, and passes the same checks as the window. It cannot contain tunnels |
| | A false update is installed with all rights | ECDSA signature with a key outside the repository, SHA-256 of the setup program, download folder for administrators only, no older versions |
| | A filter list contains harmful code | Lists are data. Only selectors and address patterns are taken, and code in them is left out |
| Repudiation | Nobody knows who changed a rule | History of changes on the PC |
| Information disclosure | History or keys are read | Folder rights, DPAPI, no secrets in answers or logs |
| Denial of service | The pipe is filled | Limits for size, connections per user and silent connections |
| | A broken or harmful list cuts the PC off | Size limits, basic domains and private addresses are never blocked, exceptions, a pause button |
| | A program floods the user with questions | One question for each program, at most 20 open |
| | A broken answer stops the service | Limits in every parser, restart by Windows |
| Elevation of privilege | A program uses the service for its aims | Fixed commands with checked values, no free program calls, no paths to other computers |

## Risk register

All were found in test versions before 1.0.0 and are fixed.

| # | Finding | Severity | Likelihood | Fix | Verified by |
|---|---|---|---|---|---|
| F1 | Portable copy: a program without rights replaces a file in `app`, and the part with rights runs it | High | Medium | The part with rights runs from a copy in `Data\program` that only administrators can change | Unit, system test "portable" |
| F2 | Files that somebody planted in the data folder before the first start were trusted | Medium | Low | Links are removed, permissions reset, a foreign journal is put aside. Setup moves a foreign folder away | System test "portable" |
| F3 | The window did not check who owns the pipe | Medium | Low | Owner must be Windows or the administrators | Unit, system |
| F4 | Setup allowed a folder that every user can change | Medium | Low | Only folders in Program Files | Installer test |
| F5 | One user could take all 16 connections | Low | Low | 32 connections, 8 per user, silent ones end after 10 seconds | Unit |
| F6 | Paths to other computers made the service sign in there | Low | Low | Only paths with a drive letter | Unit |

## What remains

- **The first start of the portable copy trusts its folder.** A program that changes the files *before* you open NEXUS gets the rights you grant at the prompt. The files are not signed, so Windows cannot notice. Keep the folder where only you can write; the installed version does not have this problem.
- **In the portable copy, stored keys are encrypted for your account.** Programs of your account that can read the database could decrypt them. The folder permissions are what keeps them out.
- By default, programs that run under an administrator account can send commands to NEXUS without a prompt. **Lock changes** in the settings closes this in the installed version.
- All blocks, also the kill switch and the internet lock, end if the service crashes, until it runs again.
- Asking works for each program file. A harmful program can use an allowed one, for example a browser or PowerShell, to get out.
- The router alert compares hardware addresses. It notices a simple redirection in the network, not every kind.
- Files are not code-signed.
- Whoever gets both the update key and the GitHub account of the publisher could offer a harmful update. The key is only on the PC of the publisher and in its backup.
- The Chrome extension may read every page. A mistake in it would weigh more than one in a filter for site names.
