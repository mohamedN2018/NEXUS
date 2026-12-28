# Building NEXUS

You need Windows 11 x64, the .NET 10 SDK and Inno Setup 6. Install both normally, or unpack them into `.tools\dotnet` and `.tools\inno`, which the scripts check first.

```powershell
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

This checks the parts (`build\security.ps1`), runs the unit tests, publishes the app and the service, and writes the setup program `dist\NEXUS.exe` and the portable copy `dist\NEXUS-Portable.zip`. Use `-Version 1.2.3` to set the version and `-SkipTests` to package only.

## Tests

| Suite | Command | Needs |
|---|---|---|
| Unit and integration | `dotnet test tests\Nexus.Tests` | Internet for the live DNS tests |
| Interface | `dotnet build tests\Nexus.UiTests`, then `bash build/ui-test.sh`. Pictures with `--shots <folder>` | Git Bash, half a minute |
| Parts and secrets | `powershell -File build\security.ps1` | Internet, for nuget.org |
| System | `powershell -File build\system-tests.ps1` | Administrator rights (one UAC prompt) |
| Installer | `powershell -File build\installer-test.ps1` | Administrator rights, and NEXUS not installed |
| Panel | `sh server/control/test.sh` | Docker |
| Gateway | `cd server/gateway/tests`, then `python -m unittest -v` | Docker, Python 3.11 |
| Whole server | `cd server/tests`, then `python -m unittest -v` | Docker, Python 3.11, three minutes |
| Windows with the server | See below | Docker, administrator rights |

The last one starts the panel and two gateways on this PC, reachable at 127.0.0.1 only. The PC has no internet for about a minute, because the test gateways have none:

```powershell
python server\tests\windows.py up .artifacts\system
powershell -File build\system-tests.ps1 -Filter "managed gateway"
python server\tests\windows.py down
```

The system tests use the real Windows filtering platform, DNS settings and tunnel drivers. They interrupt this PC's network for a few seconds at a time, take about ten minutes, and compare the network configuration before and after every test. Run only some of them with `-Filter "split,firewall"`. Before a release, run them against the finished package with `-Service .artifacts\publish\Nexus.Service.exe`. Results are in `.artifacts\system\report.txt`. A line saying that a probe was cut off is normal with Avast: its firewall ends the first connection of an unknown program to each new port, and the test tries again.

The installer test installs `dist\NEXUS.exe`, upgrades it (from an older version with `-From old\NEXUS.exe`, which also compares CPU and memory), kills the service three times, uninstalls it while Private DNS is on, and checks that DNS, routes, firewall rules and root certificates are unchanged. Results are in `.artifacts\installer\report.txt`.

## Packages

`packages.lock.json` beside each project holds the exact version and hash of every package, and the build stops when one differs. To take newer versions, run `dotnet restore Nexus.slnx --force-evaluate`, look at the changes in the lock files, and run all tests.

`build\make-icons.ps1` is only needed after a change of the logo.

## Country and network data

`src\Nexus.Engine.Browser\geo.nxg` is built from two open data sets. Renew it before a release:

1. Download the CSV of [DB-IP Country Lite](https://db-ip.com/db/download/ip-to-country-lite) and `ip2asn-combined.tsv.gz` from [IPtoASN](https://iptoasn.com/).
2. Run `node build/geo.mjs dbip-country-lite-2026-12.csv.gz ip2asn-combined.tsv.gz 2026-12`.

## Running without installing

```powershell
dotnet build Nexus.slnx
.\src\Nexus.Service\bin\x64\Debug\net10.0-windows10.0.22000.0\Nexus.Service.exe --data C:\Temp\nexus --pipe nexus-dev
.\src\Nexus.App\bin\Debug\net10.0-windows10.0.22000.0\Nexus.exe --pipe nexus-dev
```

Without administrator rights the service still lists connections, checks websites and compares DNS providers. The app says which features are missing.

| Service option | Effect |
|---|---|
| `--data <folder>` | Uses another data folder |
| `--pipe <name>` | Uses another pipe name |
| `--verbose` | Logs every connection that passes the packet engine |
| `--panel-ca <file>` | Trusts this certificate authority for a control panel, for tests |
| `--restore` | Undoes all recorded network changes and exits |
| `--portable`, `--portable-worker` | Used by the portable copy |
| `--install`, `--uninstall`, `--stop` | Used by the setup program |
