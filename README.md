# PoE Campaign Guide Overlay

[![tests](https://github.com/roger-y-zhu/poe-campaign-overlay/actions/workflows/test.yml/badge.svg)](https://github.com/roger-y-zhu/poe-campaign-overlay/actions/workflows/test.yml)
![Windows](https://img.shields.io/badge/platform-Windows-blue)
![Size](https://img.shields.io/badge/exe-77%20KB-blue)
[![MIT](https://img.shields.io/badge/licence-MIT-green)](LICENSE)

A small always-on-top overlay telling you where to go and what to do next in the Path of Exile 1 and 2 campaigns. It reads area changes from the game's `Client.txt` and advances by itself. It does not read game memory, inject into the game or change game files.

![The overlay in game, above the skill bar](docs/images/in-game.jpg)

![The guide advancing as new areas appear in Client.txt](docs/images/auto-advance.gif)

- Follows both campaigns, with league-start, optional objective and bandit routes
- Current step in full, upcoming steps greyed, icons for waypoints, quests and bosses
- Never takes keyboard focus from the game, and can be dragged wherever it is out of the way
- One 77 KB `.exe`, nothing to install: it uses the .NET Framework that ships with Windows 10 and 11

| Overlay | Settings menu (`≡`) |
|---|---|
| ![Overlay with two upcoming pages](docs/images/overlay.png) | ![Settings menu](docs/images/menu.png) |

## Install and run

Download with **Code → Download ZIP** and unzip, or `git clone` this repository.

1. Build it once, using the C# compiler already in Windows:
   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```
2. Run the game in **Windowed** or **Windowed Fullscreen**.
3. Double-click `PoECampaignGuide.exe`. You can move it anywhere you can write to; it keeps its settings in a `data` folder beside it.

The game and its log are detected while the game is running. If the title bar says `· manual`, no log was found: use **≡ → Select Client.txt…** (it is in the `logs` folder of the game's install).

## Controls

| Action | Button | Hotkey |
|---|---|---|
| Show / hide | | Ctrl+Alt+H |
| Previous / next step | `<` `>` | Ctrl+Alt+Left / Right |
| Fast-forward to your current area | `»` | Ctrl+Alt+F |
| Menu | `≡` | |
| Move | drag anywhere but a button | |

The panel takes the mouse, so clicks on it do not reach the game: drag it somewhere you do not click.

**Reading the panel:** `◆` is an objective, `◇` an optional one, indented smaller lines are hints for the objective above. Grey text below the divider is what comes next. Icons stand for waypoints, portals, quests, bosses and rewards, and arrows give the direction.

## Menu

- **Game:** Auto, PoE1 or PoE2. Each keeps its own progress.
- **New league:** On shows the league-start route, Off the route for a later character.
- **Optional objectives:** show or hide.
- **Bandit** (PoE1): Kill all, Alira, Kraityn or Oak.
- **Text size, Opacity, Upcoming pages.**
- **Reset progress:** use this when you start a new character. It is not detected.
- **Import / Export / Restore default guide.**

## Progress

A step advances when you enter the area named in its last main objective. Town trips and revisits of other areas do nothing. Progress is saved in `data/state.json` and survives restarts. If you were in a different area when the overlay was closed, only that last area is applied, so use `»` or `>` to catch up. `»` searches forward from the current step for one that leads to your area and jumps to the step after it.

## Settings

`data/config.json` is created on first save. **Quit the overlay before editing it**, or your edit is overwritten. It holds the menu choices plus:

- `hotkeys`: for example `"toggle": "Ctrl+Shift+F9"` (letters, digits, F-keys, arrows)
- `width`: panel width in pixels
- `x`, `y`: position
- `log_poe1`, `log_poe2`: log path (set to `""` to return to auto-detection)

## Editing guides

Use **Export guide**, edit the JSON, then **Import guide**. The imported copy lives in `data/poe1_guide.json` or `data/poe2_guide.json`, the previous one is kept as `.bak`, and the built-in defaults are never touched. The defaults are built from `guides/` by `build.ps1`.

A guide is a list of acts, each a list of pages. A page is a list of lines, or a conditional page:

```json
[
  [
    ["kill arena:hillock , enter areaid1_1_town"],
    {"condition": ["league-start", "yes"], "lines": ["..."]},
    {"condition": ["bandit", ["oak"]], "lines": ["..."]}
  ]
]
```

| Markup | Meaning |
|---|---|
| `areaid<id>` | Area name. The last one on a non-hint line advances the page. Ids are in `guides/areas_*.json` |
| `(hint)__` | Hint line |
| `optional:` | Hidden when optional objectives are off |
| `leaguestart:` / `twinkrun:` | Only with New league on / off |
| `(img:waypoint)`, `(img:0)` to `(img:7)` | Icons; numbers are arrows ↑↗→↘↓↙←↖ |
| `arena:name`, `(quest:item)`, `<quest>` | Boss, quest item, quest colours |
| `(color:ff00ff)` | Colour one word |
| `_` | Space that keeps words together |
| ` ;` | Comment to end of line |

## Limitations

- Exclusive fullscreen hides the overlay.
- If the game runs as administrator, hotkeys may not work unless the overlay does too.
- If another program owns a hotkey, the overlay says so; change it in the config.
- GeForce NOW and consoles have no local log: use `<` `>`.
- The zone layout images from Exile UI are not included.
- Guides only change when you import a new one; a game patch can make them out of date.
- The PoE1 side has only been tried with simulated log entries, not the real game.

## Credits

The route, guide data, area data and icons come from the Act-Tracker of [**Exile UI**](https://github.com/Lailloken/Exile-UI) by **Lailloken** and its contributors, used under the MIT licence. If you want the full toolkit, use theirs. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Path of Exile and its artwork belong to Grinding Gear Games. This project is not affiliated with or endorsed by them.

## Licence

[MIT](LICENSE) for the code in this repository; third-party data and art keep their own terms.

## Tests

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
```
