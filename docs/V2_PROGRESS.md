# Version 2.0: state of the work

Paused on 2026-12-29. This branch (`v2-work`) is **unfinished and has not been built or tested**. `main` is still the released 1.4.0.

## Decisions

- Free and open source, Apache-2.0. Repository becomes public only at the end, after the owner confirms.
- Look: calm Windows 11 (Fluent, Mica), light and dark. The red of the logo marks, it never shows a state.
- New: ask before the first connection and internet lock, privacy levels and countries, stronger protection, automatic modes.
- Everything that cuts connections or changes DNS starts switched off and shows its effects first.
- No connection to any server and no personal data. The gateway and its panel are kept on the branch `server-gateway` and in v1.4.0.
- Signing: Certum Open Source Code Signing in the Cloud, 49 EUR on 2026-12-29. It needs a public project and forbids selling the program. Ask Certum first whether Egyptian documents are accepted. Order: 2.0.0 unsigned, certificate, 2.0.1 signed.

## Phase 1, preparing for the public: in progress

Done in the source, not built:

- Removed: `server/`, `Nexus.Engine.ControlPlane`, `ControlModule`, `GatewayVm`, `Gateway.xaml`, `Domain/ControlPlane.cs`, their tests and documents, the kill switch exception for the panel, managed profiles.
- `PageId` in `Nexus.Domain` replaces page numbers in findings, advice, settings and links.
- Menu of 8 sections in `Shell.cs`: Home, Programs, Privacy, Protection, Speed, Usage, Tools, Settings. `SectionVm` has no group any more and shows the most serious state of its pages. `ShellVm.PageStatus` is the state of the open page.
- Private addresses in `InfrastructureTests` replaced with documentation addresses.

Next steps, in this order:

1. `MainWindow.xaml`: remove the group headings of the menu, bind the state beside the title to `PageStatus`, hide `Trail` when it is null.
2. `App.xaml.cs`: read `--page` as `PageId` (a number still works).
3. At the start of the service, delete what an old gateway left: secrets `control-device` and `control-admin`, document `control/current`. Old managed profiles become ordinary WireGuard profiles.
4. `guide.json`: remove `pages/Gateway`, `pages/VpnDevices`, `impacts/gateway.*`, `impacts/device.revoke`, `settings/gateway`. Rewrite texts that name old sections, for example "DNS Protection" or "Gateway Management".
5. `ar.json`: remove unused texts, add the new section names. Several pairs stand on one line, so never delete whole lines.
6. `TranslationTests`: the search for `SectionVm("…", "…"` no longer matches `new("Home", …)`.
7. `dotnet restore` to renew the four lock files, then the whole build, unit tests and interface test.
8. Documents that still name the gateway: ARCHITECTURE, BUILDING, FEATURE_MATRIX, NETWORK_SECURITY, PRIVACY_MODEL, PRODUCT_AUDIT, PROJECT_STATUS, TESTING_STRATEGY, THREAT_MODEL, UI_NAVIGATION, USER-GUIDE, README.
9. LICENSE, PRIVACY, SECURITY, CONTRIBUTING, manufacturer names from the IEEE registry, personal data check in `build/security.ps1`, `Pages.xaml` into one file per page, new pictures without real programs.

## Phases 2 to 8: not started

2 design · 3 ask before the first connection, internet lock · 4 privacy levels, countries, who talks to whom · 5 new device, router change, dangerous addresses, changed file, new open port · 6 modes, backup of settings · 7 signing, setup program, notice of new versions · 8 package for the portfolio website

What was found for them:

- Ask: `FirewallPolicy.Ask` can work like `AllowlistOnly` in `FilterCompiler.Rules`. The question comes from `FirewallEngine.OnDrop`. Without a kernel driver the first attempt fails and the program tries again.
- Countries: `Wfp.Add` has room for 6 conditions and 96 bytes, so address ranges need another way. Measure the time before a limit is chosen.
- DNS lists cover the whole PC, because Windows asks for all programs. Per program only countries, addresses and ports are possible.
- Dangerous addresses: check the licence of the list first.

## Package for the portfolio website

Fields of a project there, for each language: `title` (200), `slug`, `client_name`, `project_date`, `project_url`, `short_description` (300), `overview`, `challenge`, `solution`, `result`, `cover_image`, `gallery_images` (list), `video_url`, `technologies` (list), `project_duration`, `team_size`, `meta_title` (200), `meta_description` (500), and features with `feature_title`, `feature_description`, `feature_icon`, `order`. Pictures there are WebP in 800 and 1600 wide. Only the package is made here; another agent changes the website.
