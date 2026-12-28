# Navigation

`ShellVm.Sections` in `src/Nexus.App/Shell.cs` defines the sections. Several pages in one section become tabs.

| Section | Pages | State shown |
|---|---|---|
| Overview | Dashboard | – |
| Network Monitor | Live connections, Chrome Requests | Per-program measurement works |
| Privacy & VPN | Local VPN, DNS Protection | Privacy mode, tunnel failure |
| Traffic Management | Limits, priorities, line speed | Engine and rules |
| Gaming Accelerator | Gaming, Route Lab | A game runs, or detection is off |
| Data Usage | Usage, allowances | Counting, allowance used up, allowance not applied |
| Application Control | Applications, Firewall, VPN-only | Windows Filtering Platform works |
| Device Manager | LAN Devices | Ready |
| Diagnostics & Tools | Websites, Smart Connectivity | Ready |
| Reports & History | History | History is kept or off |
| Settings | Settings | – |

Added with their features: Security Center, Network Intelligence, Gateway Management.

## Rules

- The state comes from the service (`DashboardSnapshot.Features`), never from the app. A module reports its own in `IServiceModule.Features()`.
- A section appears only when its feature works.
- New pages go to the end of `ShellVm.Pages`, because `Nexus.exe --page <n>` uses the position.
- Every text needs an entry in `Assets/ar.json`. `TranslationTests` fails without it, also for messages of the service.
- Paths, addresses, speeds and charts stay left to right in the Arabic layout. Use the `Ltr` style.
