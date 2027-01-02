# Code signing

**State: the programs of NEXUS are not signed yet.** SmartScreen therefore warns before the first start. Until this changes, compare the SHA-256 of your download with the one in the release notes.

## What protects a download today

| Check | What it shows |
|---|---|
| SHA-256 in the notes of each release | Your file is the one that was published |
| `NEXUS-update.json`, signed with the update key of the publisher | **Update now** installs only what this key has signed. An installed copy checks that by itself |
| [Build](../.github/workflows/build.yml) on GitHub | Every change is built and tested from the source alone, on a fresh computer |
| Record of origin for the packages of that build | `gh attestation verify NEXUS-Setup.exe --repo mohamedN2018/NEXUS` names the commit and the build they come from. This is for packages from **Actions**. The files of a release are built on the PC of the publisher |

None of these removes the warning of SmartScreen. Only a certificate from an authority that Windows trusts can do that, and a new one also needs some time until Windows knows it.

## Plan

NEXUS intends to apply to the [SignPath Foundation](https://signpath.org/), which signs open source programs without cost. The foundation decides whether it accepts a project. Nothing here is signed by it today.

What it asks for, and where NEXUS stands:

| Condition | State |
|---|---|
| Licence approved by the OSI, for all own parts | [Apache 2.0](../LICENSE) |
| Parts by others named, with their licences | [THIRD-PARTY.md](THIRD-PARTY.md) |
| Built automatically from the public source | [build.yml](../.github/workflows/build.yml) |
| Says what it changes on the PC, and can be removed completely | [Privacy](../PRIVACY.md), [user guide](USER-GUIDE.md), setup program |
| Two-factor sign-in for everybody who can change the source or approve a signature | To be confirmed by the owner |
| Application | Not sent yet. Only the owner can send it |

After an acceptance, the build sends its programs to SignPath, and each release needs the approval of the owner.

## Policy

- **Who changes the source and approves signatures:** the owner of this repository, [mohamedN2018](https://github.com/mohamedN2018). Changes by others come in through a pull request that the owner has read.
- **What is signed:** only programs built from this repository. WireGuard and Wintun keep the signatures of their makers.
- **Privacy:** NEXUS sends no usage data. What leaves the PC, and when, is in [PRIVACY.md](../PRIVACY.md).
- **Report a misuse** of the name or a signature: see [SECURITY.md](../SECURITY.md).
