# Contributing

Reports, translations and code are welcome.

## Report a problem

Open an issue with the version, what you did, what you expected and what happened. **Settings → Report for support** gives the state of NEXUS without addresses, sites or names. Weaknesses go [another way](SECURITY.md).

## Correct a translation

English and Arabic are the source. The other 98 languages were translated by a machine, and no native speaker has checked them, so there will be mistakes.

1. Open `src/Nexus.App/Assets/lang/<code>.json`, for example `de.json`. The part `ui` holds the English text and its translation. The part `guide` holds the explanations, and its English texts are in `Assets/guide.json` under the same name.
2. Change only the translation. Leave `{0}` and names such as `{Turn on}` as they are: the program fills them in.
3. Send a pull request, or open an issue with the wrong and the right text.

A new language needs its file and one line in `Loc.cs`. `TranslationTests` names every text that is missing.

## Change the code

1. [Build NEXUS](docs/BUILDING.md) and read the [architecture](docs/ARCHITECTURE.md).
2. Open an issue before a large change.
3. Run the unit tests and the interface test. Run the system tests too if you touch the firewall, DNS, tunnels or the packet engine.

What every change keeps:

- Windows' network settings are never left broken, also not after a crash.
- Whatever cuts connections starts switched off, and shows its effects first.
- No invented figures: an unknown value is shown as unknown.
- No telemetry, no decryption of HTTPS, no secrets in logs.
- Every text exists in every language. `TranslationTests` checks it. If you do not speak them, write English and say so in the pull request.
- New pages follow the [design system](docs/DESIGN_SYSTEM.md).

Contributions are under the [Apache License 2.0](LICENSE).
