# Third-party components

| Component | Version | Used for | Licence |
|---|---|---|---|
| [Wintun](https://www.wintun.net/) | 0.14.1 | Virtual adapter for split tunnelling and proxies | Prebuilt Binaries License, `licenses/wintun.txt` |
| [WireGuardNT](https://git.zx2c4.com/wireguard-nt/about/) | 1.1 | WireGuard tunnels | Prebuilt Binaries License, `licenses/wireguard-nt.txt` |
| [.NET](https://github.com/dotnet/runtime) and WPF | 10 | Runtime | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | see project file | Database access | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | transitive | SQLite binding | Apache 2.0 |
| [SQLite](https://sqlite.org/) | transitive | Database | Public domain |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8 | View models | MIT |
| [Inno Setup](https://jrsoftware.org/isinfo.php) | 6.7 | Installer | Inno Setup License |
| [DB-IP Lite](https://db-ip.com) | December 2026 | Country of an address. IP Geolocation by DB-IP | CC BY 4.0 |
| [IPtoASN](https://iptoasn.com/) | December 2026 | Owner of a network | Public domain (PDDL 1.0) |
| [IEEE registration authority lists](https://standards.ieee.org/products-programs/regauth/) | June 2026, from the Debian package `ieee-data` 20260625 | Names of device makers | Public listing. IEEE asserts no copyright in it |

Downloaded by NEXUS after the user turns them on. They are not part of the package:

| Data | Used for | Terms |
|---|---|---|
| [HaGeZi DNS Blocklists](https://github.com/hagezi/dns-blocklists) | Blocked sites, ad blocker in Chrome | GPL-3.0 |
| [EasyList and EasyPrivacy](https://easylist.to/) | Ad blocker in Chrome | GPL-3.0 or CC BY-SA 3.0 |
| [Liste AR](https://easylist.to/pages/other-supplementary-filter-lists-and-easylist-variants.html) | Ad blocker in Chrome, Arabic sites | See the head of the file |
| [DROP lists](https://www.spamhaus.org/drop/) | Blocked networks. © The Spamhaus Project. The notice and date in the file are kept | [Terms](https://www.spamhaus.org/drop/terms/) |

Both driver libraries are the unmodified, signed files from their authors. NEXUS checks their SHA-256 before loading them.
WireGuard is a registered trademark of Jason A. Donenfeld. NEXUS is not affiliated with or endorsed by the WireGuard project.
