# Building NEXUS

You need Windows 11 x64, the .NET 10 SDK and Inno Setup 6. Install both normally, or unpack them into `.tools\dotnet` and `.tools\inno`, which the scripts check first.

```powershell
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

This checks the parts (`build\security.ps1`), runs the unit tests, publishes the app and the service, and writes the setup program `dist\NEXUS-Setup.exe` the portable copy `dist\NEXUS-Portable.zip` and, with the update key, `dist\NEXUS-update.json`. The version is in `Directory.Build.props`, `build\build.ps1`, `build\security.ps1` and `installer\nexus.iss`. Use `-Version 1.2.3` for another one and `-SkipTests` to package only.

## Tests

| Suite | Command | Needs |
|---|---|---|
| Unit and integration | `dotnet test tests\Nexus.Tests` | Internet for the live DNS tests |
| Interface | `dotnet build tests\Nexus.UiTests`, then `bash build/ui-test.sh`. Pictures with `--shots <folder>` | Git Bash, about two minutes |
| Parts and secrets | `powershell -File build\security.ps1` | Internet, for nuget.org |
| System | `powershell -File build\system-tests.ps1 -LineMbit 25` with the real download speed of the line | Administrator rights (one UAC prompt) |
| Installer | `powershell -File build\installer-test.ps1` | Administrator rights, and NEXUS not installed |

The system tests use the real Windows filtering platform, DNS settings and tunnel drivers. They interrupt this PC's network for a few seconds at a time, take about ten minutes, and compare the network configuration before and after every test. Run only some of them with `-Filter "split,firewall"`. Before a release, run them against the finished package with `-Service .artifacts\publish\Nexus.Service.exe`. Results are in `.artifacts\system\report.txt`. A line saying that a probe was cut off is normal with Avast: its firewall ends the first connection of an unknown program to each new port, and the test tries again.

The installer test installs `dist\NEXUS-Setup.exe`, upgrades it (from an older version with `-From <old setup program>`, which also compares CPU and memory), kills the service three times, uninstalls it while Private DNS is on, and checks that DNS, routes, firewall rules and root certificates are unchanged. Results are in `.artifacts\installer\report.txt`.

## Packages

`packages.lock.json` beside each project holds the exact version and hash of every package, and the build stops when one differs. To take newer versions, run `dotnet restore Nexus.slnx --force-evaluate`, look at the changes in the lock files, and run all tests.

`build\make-icons.ps1` is only needed after a change of the logo.

## Country and network data

`src\Nexus.Engine.Browser\geo.nxg` is built from two open data sets. Renew it before a release:

1. Download the CSV of [DB-IP Country Lite](https://db-ip.com/db/download/ip-to-country-lite) and `ip2asn-combined.tsv.gz` from [IPtoASN](https://iptoasn.com/).
2. Run `node build/geo.mjs dbip-country-lite-2026-12.csv.gz ip2asn-combined.tsv.gz 2026-12`.

## Names of device makers

`src\Nexus.Engine.Monitoring\oui.txt.gz` comes from the public lists of IEEE (`oui`, `mam`, `oui36` as CSV or from the Debian package `ieee-data`). `build/oui.mjs` says at its top how to use it.

## Pictures

`Nexus.UiTests.exe --sample --shots <folder>` makes pictures with invented data. Each one says so in the corner. Never publish pictures of a real PC: they show its programs and addresses.

## Build on GitHub

`.github/workflows/build.yml` runs `build\build.ps1` for every pull request and every push to `main` or a branch `v…`, and keeps the packages for 30 days under **Actions**. It has neither the update key nor a certificate, so it makes no `NEXUS-update.json`. The state of code signing is in [CODE_SIGNING.md](CODE_SIGNING.md).

## Signing

`build\sign.ps1` signs all programs of NEXUS and the setup program. It needs a code signing certificate in the store of Windows and its thumbprint in `NEXUS_SIGN_THUMBPRINT`. Without one, the build works and says NOT SIGNED.

## Update file

Installed copies install only a setup program that `NEXUS-update.json` describes and the update key has signed. `build\sign-update.ps1` explains at its top how to make, back up and restore the key. **Without the key, installed copies can never update themselves again**, so keep a backup outside this PC.

A release needs the tag `v1.2.3` and these files: `NEXUS-Setup.exe`, `NEXUS-update.json`, `NEXUS-Portable.zip`, `NEXUS-sbom.json`. Upload all of them before the release becomes public.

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
| `--update-feed http://127.0.0.1:<port>/` | Takes updates from this PC, for tests. Other addresses are ignored, and the signature is checked as always |
| `--verbose` | Logs every connection that passes the packet engine |
| `--restore` | Undoes all recorded network changes and exits |
| `--portable`, `--portable-worker` | Used by the portable copy |
| `--install`, `--uninstall`, `--stop` | Used by the setup program |
