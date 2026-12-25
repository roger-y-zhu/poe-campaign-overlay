# PoE Campaign Guide Overlay

A small always-on-top overlay telling you where to go and what to do next in the Path of Exile 1 and 2 campaigns. It reads area changes from the game's `Client.txt` and advances by itself. It does not read game memory, inject into the game or change game files.

![The overlay in game, above the skill bar](docs/images/in-game.jpg)

![The guide advancing as new areas appear](docs/images/auto-advance.gif)

## Install

**[Download PoECampaignGuide.exe](https://github.com/roger-y-zhu/poe-campaign-overlay/releases/latest/download/PoECampaignGuide.exe)** (Windows 10 and 11, 77 KB, nothing to install)

1. Put it in a folder of its own. It keeps your progress in a `data` folder beside it.
2. Set the game to **Windowed Fullscreen** (or Windowed).
3. Double-click it. It is not code-signed, so Windows may warn you the first time: choose **More info → Run anyway**.

To build it yourself instead, download the source and run `powershell -ExecutionPolicy Bypass -File build.ps1`.

## Use

| Action | Button | Hotkey |
|---|---|---|
| Show / hide | | Ctrl+Alt+H |
| Previous / next step | `<` `>` | Ctrl+Alt+Left / Right |
| Catch up to your current area | `»` | Ctrl+Alt+F |
| Menu | `≡` | |
| Move | drag anywhere but a button | |

`◆` is an objective, `◇` an optional one, and small indented lines are hints. Grey text is what comes next. Clicks on the panel do not reach the game, so keep it somewhere you don't click.

## Menu

![Settings menu](docs/images/menu.png)

- **Game:** Auto, PoE1 or PoE2. Each keeps its own progress.
- **New league:** **On** is for your first character of a league, with no gear: the route includes stops for things like vendors, flasks and trials. **Off** is for a later character that can gear up from your stash: it leaves those out.
- **Optional objectives:** side content you can skip, such as extra bosses and loot. Turning it off keeps the steps that give passive skill points.
- **Bandit** (PoE1): Kill all, Alira, Kraityn or Oak. Set it before Act 2.
- **Text size, Opacity, Upcoming pages.**
- **Reset progress:** use this for a new character. It is not detected.
- **Select Client.txt:** only needed if the title shows `· manual`. The file is in the game's `logs` folder.
- **Import / Export guide:** [change the route](docs/editing-guides.md).

## Problems

- **Overlay not visible:** exclusive Fullscreen covers overlays. Use Windowed Fullscreen. While the game is set to Fullscreen, the overlay says so and moves to your other monitor if you have one.
- **"You are past this step":** you did areas in a different order from the guide. Press `»` to catch up, or carry on if you still want what this step lists.
- **Hotkeys do nothing:** if the game runs as administrator, run the overlay as administrator too.
- **Console or GeForce NOW:** there is no local log, so step through with `<` `>`.
- A game patch can make the route out of date.

## Credits

The route, guide data, area data and icons come from the Act-Tracker of [**Exile UI**](https://github.com/Lailloken/Exile-UI) by **Lailloken** and its contributors, used under the MIT licence. If you want the full toolkit, use theirs. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Path of Exile and its artwork belong to Grinding Gear Games. This project is not affiliated with or endorsed by them.

## Licence

[MIT](LICENSE) for the code in this repository; third-party data and art keep their own terms.
