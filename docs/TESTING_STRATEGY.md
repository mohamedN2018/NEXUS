# Testing strategy

Commands are in [BUILDING.md](BUILDING.md#tests).

| Level | What it proves | Where |
|---|---|---|
| Unit | Decisions: rules, arbiter, allowances, diagnosis, privacy report, recommendations. Parsers with broken input | `tests/Nexus.Tests` |
| Integration | Engine and shaper against an in-memory network, the service as a real process, live DNS | `tests/Nexus.Tests` |
| System | Behaviour in Windows: firewall, DNS, tunnels, limits, crash recovery | `tests/Nexus.SystemTests` |
| Interface | Every page and dialog of the real window at six sizes, in both languages and themes: nothing cut off, every control named, the open page marked. Contrast, search, and that a report holds no addresses or names. Settings changed in quick succession are all saved, whatever cuts a tunnel asks first, and new colours lose nothing that was typed. The speed of the taskbar with its menu and the calendar. `--bar 5` shows it on the real taskbar for some seconds and checks place, cost, hovering, a lost window and a refusal. `--explorer` changes the theme, hides the taskbar, opens a full screen and restarts Explorer twice, which closes open folder windows. The network tools run against this PC itself; `--internet` tries them on the real line | `tests/Nexus.UiTests`, `build/ui-test.sh` |
| Supply chain | Known weaknesses, secrets in files and history, licences, signed drivers, list of parts | `build/security.ps1` |
| Installer | Install, upgrade, crash and uninstall leave Windows as it was | `build/installer-test.ps1` |
| By hand | Pictures of the interface test. Chrome extension in real Chrome | Before each release |

## Rules

- Logic that decides something is a pure function in `Nexus.Domain`, so that it can be tested without a network.
- Every system test compares DNS and routes before and after. A difference is a failure, also if the test itself passed.
- Before a release, the system tests run against the program files of the package. A development build has its files in other places, and has shown a fault that the package does not have.
- A test that ends a service suddenly also ends its network trace. Two forgotten ones were enough to stop the traffic counts of every later service.
- Limits are measured with real traffic, not read back from the settings.
- `TranslationTests` fails when a text is missing in one of the 100 languages, a value or button name got lost in a translation, an entry is no longer used, or a page, setting or risky change has no explanation.
- Tests that need load use servers on this PC, or a public speed test with a fixed amount of data. No test scans or loads the systems of others.
- Tests that measure time run alone, after all others. Before the first test, the test program loads all its files and opens one connection to 1.1.1.1, because a virus scanner can hold new files, and the first connection of a new program, for many seconds.
- A test that lacks a condition outside of NEXUS reports SKIP with the reason. A skipped test proves nothing.
- The interface test shows the program to itself. It says nothing about whether people understand it, and nobody has tested with a screen reader yet.
- Something that is only covered by unit tests is called **Unverified** in the [feature matrix](FEATURE_MATRIX.md).

## Not covered

They are listed under **Not tested** in the [architecture document](ARCHITECTURE.md#known-limitations).
