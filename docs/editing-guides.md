# Editing guides

Use **Export guide**, edit the JSON, then **Import guide**. The imported copy lives in `data/poe1_guide.json` or `data/poe2_guide.json`, the previous one is kept as `.bak`, and the built-in defaults are never touched. The defaults are built from `../guides/` by `build.ps1`.

A guide is a list of acts, each a list of pages. A page is a list of lines, or a conditional page (at least one page must be unconditional):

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
| `areaid<id>` | Area name. The last one on a non-hint line advances the page. Ids are in `../guides/areas_*.json` |
| `(hint)__` | Hint line |
| `optional:` | Hidden when optional objectives are off |
| `leaguestart:` / `twinkrun:` | Only with New league on / off |
| `(img:waypoint)`, `(img:0)` to `(img:7)` | Icons; numbers are arrows ↑↗→↘↓↙←↖ |
| `arena:name`, `(quest:item)`, `<quest>` | Boss, quest item, quest colours |
| `(color:ff00ff)` | Colour one word |
| `_` | Space that keeps words together |
| ` ;` | Comment to end of line |
