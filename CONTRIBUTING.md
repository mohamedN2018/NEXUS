# Contributing

Reports, translations and code are welcome.

## Report a problem

Open an issue with the version, what you did, what you expected and what happened. **Settings → Report for support** gives the state of NEXUS without addresses, sites or names. Weaknesses go [another way](SECURITY.md).

## Change the code

1. [Build NEXUS](docs/BUILDING.md) and read the [architecture](docs/ARCHITECTURE.md).
2. Open an issue before a large change.
3. Run the unit tests and the interface test. Run the system tests too if you touch the firewall, DNS, tunnels or the packet engine.

What every change keeps:

- Windows' network settings are never left broken, also not after a crash.
- Whatever cuts connections starts switched off, and shows its effects first.
- No invented figures: an unknown value is shown as unknown.
- No telemetry, no decryption of HTTPS, no secrets in logs.
- Every text exists in English and Arabic. `TranslationTests` checks it.
- New pages follow the [design system](docs/DESIGN_SYSTEM.md).

Contributions are under the [Apache License 2.0](LICENSE).
