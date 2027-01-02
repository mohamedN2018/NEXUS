# Design system

How the window of NEXUS is built, so that a new page looks and behaves like the others. The sections of the program are in [UI_NAVIGATION.md](UI_NAVIGATION.md).

## Principles

1. **The first question comes first.** Does the internet work, am I protected, is something wrong. Details come after that.
2. **No invented figures.** An unknown value is a dash. An estimate says so.
3. **No surprise.** A change that cuts connections, blocks something or shows data to somebody else is explained before it is made.
4. **Never by colour alone.** A state has a symbol, a word and a colour.
5. **Clear at a glance.** Large figures for what matters, one main thing on each page, and the red of the logo on the section that is open. No moving decoration. The chart moves because its data does.

## Colours

The window has the colours of the logo: black, silver and one red. Only states have other colours.

`Theme.Tokens` in `src/Nexus.App/Theme.cs` holds every colour under the name of its job. Pages use `{DynamicResource NxMuted}` and never a colour value.

| Token | Job |
|---|---|
| `NxPage`, `NxNav`, `NxCard`, `NxRaised` | Surfaces, from back to front |
| `NxLine`, `NxSel` | Borders, selected row |
| `NxInk`, `NxMuted` | Text, secondary text |
| `NxAccent`, `NxOnAccent` | The one main button of a card, and the text on it. The red of the logo. **Allow** in the question window is silver, because red there would read as no |
| `NxLink` | Links. Silver and underlined, because red text stands for a problem |
| `NxTile` … `NxTile5`, `NxOnTile` | Ground of a symbol or of the letter of a program, and what stands on it |
| `NxBrand` | The metal red of the logo: the open section, and the symbol above its pages |
| `NxMark` | A lighter red for thin marks: the place you are at, and a link under the mouse |
| `NxOn` | Something is switched on. Red like the logo and not green, because on is not the same as good. The place of the knob says the same |
| `NxGood`, `NxWarn`, `NxBad` | States, always with symbol and word |
| `NxDown`, `NxUp` | Download and upload in charts: red and silver, which also differ in brightness |

The user chooses dark, light, or the same as Windows. A contrast theme of Windows always wins and brings its own colours.

Text reaches a contrast of at least 4.5 : 1 on every surface, and marks 3 : 1. The interface test calculates this from the tokens.

## Background

Plain colours: the menu a step darker than the page, cards a step lighter. The title bar has the colour of the menu. A picture of the desktop never shines through, so text has the same contrast on every PC.

## Home

One sentence says how things are, with one button for the next step. The speed now and its chart come next, then the four switches, the busiest programs, the devices, the events and the rest of the figures. A new feature gets a place here only if most people need it every week.

## Parts

| Part | Use |
|---|---|
| `Card`, `Head`, `Note` | One topic, its title, its explanation |
| `l:TilePanel MinTile="165"` | Equal tiles. The number of columns follows the width |
| `l:AppIcon` | The icon of a program from its own file, or a tile with its first letter. Never read from another computer |
| `l:ShareBar` | A part of the largest value, in one or two colours |
| `Tile`, `TileIcon` | A symbol on a ground of its own |
| `MainTable` | A table that fills a page and is a card itself. Inside a card a table has no ground |
| `Tick`, `CellBox`, `PillEntry` | Tick, number and filter for a dense table. Only the live speed has rows of 34; others have 42 |
| `RuleSign` | One kind of rule in a fixed place, so that it is found by its place and its symbol, not by colour |
| `DataGrid` | `l:Table.Drop="3"` lets a column make room when the window is narrow, highest number first. A right click on the headings brings it back. `l:Table.Empty` says what an empty table means and what to do |
| `Banner` | Message at the top of the page. An error also says whether the internet and the protection still work |
| `Confirm(…)`, `Preview(…)` in `PageVm` | A question, and the preview of effects. Never `MessageBox`: it ignores language, colours and direction |
| Switch (`ToggleSwitch` style) | On or off with effect at once. A choice of several is a list of radio buttons, each with one sentence |
| `l:Focus` | Where the keyboard goes when a dialog opens |

The logo is in `logo/`. `build/make-icons.ps1` makes the program icon and the picture in the window from it. Up to 40 pixels the icon is a simple shield, because the details of the logo cannot be seen there.

## Window sizes

The smallest window is 800 × 480 units. That is a screen of 1920 × 1080 at 200 percent, with the taskbar. Two steps change the layout:

| Below | Effect |
|---|---|
| 1080 units wide | The menu shows symbols only, and help lies over the page |
| 720 units high | Group titles become lines, and the page description is left out |

`build/ui-test.sh` opens every page at six sizes from 960 × 500 to 3440 × 1400, in both languages, and reports each text that is cut off.

## Explaining features

Long explanations are in `src/Nexus.App/Assets/guide.json`, both languages side by side.

| Part | Content |
|---|---|
| `pages` | Ten answers for each page: what it is, what it does, how it works, what it affects, what it needs, risks and limits, how to turn it on and off, how to see that it works, what to do if not. The first one stands under the title of the page. **F1** shows all |
| `impacts` | For each change with consequences: what changes, why, who notices it, open connections, speed, privacy, the way back |
| `settings` | Name, meaning and effect of each setting |
| `welcome` | First steps |

- `{Turn on}` stands for the label of that name, so an explanation always names a button as it is called in the chosen language.
- An empty answer is not shown. Do not write an answer for the sake of it.
- `TranslationTests` checks that every page, change and setting is explained in every language, and that every label exists.

## Settings

Each row in `SettingsVm` shows its name, meaning, effect, present value, standard value and a way back. A value is saved at once. If the service refuses it, the row shows the old value again and the page says why. Levels: **Basic** for most people, **Advanced** for the rest, **Expert** for what can lock somebody out. The search ignores levels.

## Languages

- Short texts: the English text is the key, the Arabic one is in `Assets/ar.json`. Formal Arabic, `Windows` and names of protocols in Latin letters.
- The other 98 languages are in `Assets/lang/<code>.json`, and in the folder `lang` beside the program: `ui` by the English text, `guide` by page, name and number of the answer. A text that is missing appears in English. The list of languages is `Language.All` in `Loc.cs`.
- German and Ukrainian words are long. Lists of words get `MinWidth`, never `Width`, and captions wrap. Check with `Nexus.UiTests.exe --sample --lang uk`.
- The window is mirrored in languages written from right to left (`Language.Rtl`). Paths, addresses, speeds and charts are not: use the style `Ltr` or `Loc.Ltr`.

## Keyboard and screen readers

- **Ctrl+K** search, **F1** explanation, **Ctrl+1** to **Ctrl+8** sections, **Ctrl+B** menu, **Ctrl** with **+**, **−**, **0** or the wheel text size, **Esc** closes what is open.
- An input takes its name from the text above it. A button with only a symbol needs `AutomationProperties.Name`, which is also its tooltip.
- The interface test reports every control without a name. It does not replace a person with a screen reader, and nobody has tested that yet.
