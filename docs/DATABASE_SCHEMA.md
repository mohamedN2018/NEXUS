# Database schema

SQLite, `C:\ProgramData\NEXUS\nexus.db`, WAL mode. Code: `src/Nexus.Infrastructure/SqliteRepository.cs`. The version is in `PRAGMA user_version`, now **2**.

| Table | Key | Content | Since |
|---|---|---|---|
| `document` | kind, id | Settings and objects as JSON | 1 |
| `secret` | id | DPAPI-encrypted keys and passwords | 1 |
| `connection`, `dns`, `blocked` | – (index on `at`) | History | 1 |
| `site_check` | – (index on host, at) | Results of website checks | 1 |
| `notification`, `audit` | – | Messages, and changes with their time | 1 |
| `usage` | hour | Total bytes per hour | 1 |
| `app_usage` | hour, app | Bytes per hour and program | 2 |
| `record` | – (index on kind, at) | Time series as JSON | 2 |

`at` is in Unix milliseconds, `hour` is the start of the hour in the same form.

Kinds in `document`: `rule`, `profile`, `routing`, `override`, `app`, `device`, `traffic`, `traffic-peak`, `quota`, `quota-state`, `game`, `gaming`, `blocklist`, `blocklist-stamp`, `security-alert`, `intelligence`, `automation-action`, `advice-silent`, `addresses`, `situations`, `program` (publisher and SHA-256 of allowed programs), `lock`, `network`, `open-port`, `site`, `imported-usage` (days from the file of another program, never mixed with `app_usage`) and `settings`. Kinds in `record`: `device-event` (a watched device came or left), `game-session`, `route-lab`, `network-period`, `situation-trace`.

## Upgrades

- An upgrade only adds tables. Before it, the file is copied to `nexus.db.v1.bak`.
- A database from a newer NEXUS is refused and stays unchanged.
- New fields in JSON have defaults, and unknown ones are ignored, so most features need no new version.

## Retention

History and time series are deleted after the number of days in Settings, and their tables have an upper number of rows. Usage totals are kept for 366 days.
