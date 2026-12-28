# Navigation

`ShellVm.Sections` in `src/Nexus.App/Shell.cs` defines groups and sections. Several pages in one section become tabs. Colours, parts and texts are in the [design system](DESIGN_SYSTEM.md).

| Group | Section | Pages | State shown |
|---|---|---|---|
| Home | Overview | Dashboard | – |
| Network | Network Monitor | Live connections, Chrome Requests | Per-program measurement works |
| | Diagnostics & Tools | Websites, Smart Connectivity | Ready |
| Protection | Privacy & VPN | Local VPN, DNS Protection, Privacy report | Privacy mode, tunnel failure |
| | Application Control | Applications, Firewall, VPN-only | Windows Filtering Platform works |
| | Security Center | Security status, Network exposure, Blocklists | Open alerts, or a check that found a problem |
| Performance | Gaming Accelerator | Gaming, Route Lab | A game runs, or detection is off |
| | Traffic Management | Limits, priorities, line speed | Engine and rules |
| Data | Data Usage | Usage, allowances | Counting, allowance used up, allowance not applied |
| | Reports & History | History | History is kept or off |
| Management | Network Intelligence | Network Intelligence | Manual level, or an action is in force |
| | Device Manager | LAN Devices, VPN Devices | Ready |
| | Gateway Management | Gateway | Registration, approval, contact with the panel, used-up allowance |
| System | Settings | Settings | – |

Settings, the state of the internet and the protection stand at the bottom of the menu and are visible in every window size.

## Other ways to a page

- **Search (Ctrl+K)** finds pages, settings and explanations by any word, in both languages at once. A setting opens in the settings and is marked.
- **Links** in alerts, recommendations and previews open the page that is meant.
- `Nexus.exe --page <n>` opens a page by its position in `ShellVm.Pages`.

## Rules

- The state comes from the service (`DashboardSnapshot.Features`), never from the app. A module reports its own in `IServiceModule.Features()`.
- A section appears only when its feature works.
- New pages go to the end of `ShellVm.Pages`, because `--page` and the service use the position.
- A new page needs its ten answers in `Assets/guide.json` ([why](DESIGN_SYSTEM.md#explaining-features)).
- Every text needs an entry in `Assets/ar.json`. `TranslationTests` fails without it, also for messages of the service.
- Paths, addresses, speeds and charts stay left to right in the Arabic layout. Use the `Ltr` style.
