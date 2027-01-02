# Navigation

`ShellVm.Sections` in `src/Nexus.App/Shell.cs` defines the sections. Several pages in one section become tabs. Colours, parts and texts are in the [design system](DESIGN_SYSTEM.md).

| Section | Pages (name for `--page`) |
|---|---|
| Home | Home (`Overview`) |
| Programs | Applications (`Apps`), Firewall (`Firewall`), Who talks to whom (`Talks`), Live connections (`Connections`), VPN-only (`VpnOnly`) |
| Privacy | Blocklists (`Blocklists`), Privacy report (`Privacy`), Chrome Requests (`Requests`), DNS Protection (`Dns`), Local VPN (`Vpn`) |
| Protection | Security status (`Security`), Countries and addresses (`Countries`), Network exposure (`Exposure`) |
| Speed | Live speed (`Activity`), Traffic Management (`Traffic`), Gaming (`Gaming`), Route Lab (`RouteLab`), Network Intelligence (`Advice`) |
| Usage | Data Usage (`Usage`), History (`History`) |
| Network | LAN Devices (`Lan`), Network tools (`NetTools`), Smart Connectivity (`Smart`), Websites (`Sites`) |
| Settings | Settings (`Settings`), Modes (`Modes`), About NEXUS (`About`) |

Settings, the state of the internet and the protection stand at the bottom of the menu and are visible in every window size. A section shows the most serious state of its pages.

## Other ways to a page

- **Search (Ctrl+K)** finds pages, settings and explanations by any word, in both languages at once. A setting opens in the settings and is marked.
- **The logo** opens About NEXUS: what the program does, who benefits, what comes next.
- **Ctrl+1** to **Ctrl+8** open a section.
- **A program on Home** opens its details under Applications.
- **Links** in alerts, recommendations and previews open the page that is meant.
- **The icon next to the clock** opens NEXUS, locks the internet, changes the mode, and shows or hides the speed.
- **The speed on the taskbar** opens the live speed with a double-click, and has a menu.
- `Nexus.exe --page Firewall` opens a page by its name in `PageId`.

## Rules

- The state comes from the service (`DashboardSnapshot.Features`), never from the app. A module reports its own in `IServiceModule.Features()`.
- A page appears only when its feature works.
- `PageId` in `Nexus.Domain` holds the pages. Existing values never change, and new pages go to its end and to the end of `ShellVm.Pages`. The order of the menu is free.
- A new page needs its ten answers in `Assets/guide.json` ([why](DESIGN_SYSTEM.md#explaining-features)).
- Every text needs an entry in `Assets/ar.json`. `TranslationTests` fails without it, also for messages of the service.
- Paths, addresses, speeds and charts stay left to right in layouts from right to left. Use the `Ltr` style.
