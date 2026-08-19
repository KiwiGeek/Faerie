# Feature Backlog

**Tracked on [GitHub Issues](https://github.com/KiwiGeek/Faerie/issues).** This file is an index; detail lives in each issue body.

Filter by label:

| Label | Meaning |
| --- | --- |
| [`engine`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Aengine+is%3Aopen) | Faerie core engine |
| [`zork1`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Azork1+is%3Aopen) | Zork I sample port fidelity |
| [`avalonia`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Aavalonia+is%3Aopen) | Avalonia front end |
| [`console`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Aconsole+is%3Aopen) | Console front end |
| [`deficiency`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Adeficiency+is%3Aopen) | Genuine engine gap |
| [`convenience`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Aconvenience+is%3Aopen) | Engine helper (doable today, worth first-class API) |
| [`content`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Acontent+is%3Aopen) | Sample content — engine is sufficient |
| [`parser`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Aparser+is%3Aopen) | Parser and command language |
| [`world-model`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Aworld-model+is%3Aopen) | Rooms, things, exits |
| [`systems`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Asystems+is%3Aopen) | Daemons, scoring, combat, timers |
| [`presentation`](https://github.com/KiwiGeek/Faerie/issues?q=label%3Apresentation+is%3Aopen) | Terminal UI, graphics, sound |

Title prefixes: **ENGINE:**, **ZORK1:**, **AVALONIA:**, **CONSOLE:**

When an issue is closed, trim the matching `ZorkSimplifications` entry and `ENGINE-LIMIT` comments in the Zork sample (see `AGENTS.md`).

---

## Naming — resolved: **Faerie**

The project is named **Faerie** — a nod to **F**luent **A**dventure **E**ngine ("FAE"). Tagline: *the Fluent Adventure Engine*. NuGet/package layout:

- `Faerie` — the engine / core (UI-agnostic; emits through the `Faerie.Presentation.ITerminal` abstraction).
- `Faerie.Terminal` — shared, UI-agnostic terminal model (`TerminalBuffer`, the character-cell framebuffer);
  implements `ITerminal` and is reused by every front end.
- `Faerie.Terminal.Avalonia` — the Avalonia "fake terminal" front end. Borderless by default: the whole
  window is the character grid, with window controls drawn in the TUI (macOS traffic lights top-left;
  minimize/maximize/close top-right on Windows/Linux), drag-to-move, edge/corner resize, and cell-snapped
  sizing so there is no black border except when maximized/fullscreen/OS-snapped
  ([#116](https://github.com/KiwiGeek/Faerie/issues/116)). Windows Aero Snap (keyboard, drag-to-edge,
  Win11 Snap Layouts) works with the TUI chrome ([#124](https://github.com/KiwiGeek/Faerie/issues/124)).
  Opt out with `.WithTuiWindowChrome(false)`.
- `Faerie.Terminal.Headless` — script replay and transcript logging, no UI ([#69](https://github.com/KiwiGeek/Faerie/issues/69)); published on NuGet for third-party games and test harnesses.
- `Faerie.Terminal.Console` — planned stdout/console front end ([#43](https://github.com/KiwiGeek/Faerie/issues/43)).
- `Faerie.Samples.Zork`, `Faerie.Samples.HauntedHouse`, `Faerie.Tests` — not published.

The bare `Faerie` id is the engine (Serilog/Polly-style discoverability); front ends are `Faerie.Terminal.*`.
Sample apps keep short `AssemblyName`s (`Zork`, `HauntedHouse`) so the avares font URIs (`avares://Zork/...`)
stay stable.

---

## Open issues (by area)

### ENGINE — parser ([#19](https://github.com/KiwiGeek/Faerie/issues/19))

Optional Infocom verb bundle.

### ENGINE — world model ([#4](https://github.com/KiwiGeek/Faerie/issues/4)–[#6](https://github.com/KiwiGeek/Faerie/issues/6), [#8](https://github.com/KiwiGeek/Faerie/issues/8)–[#9](https://github.com/KiwiGeek/Faerie/issues/9))

Encumbrance; vehicles and water rooms; paired mirrors; pass-through exits.

### ENGINE — systems ([#10](https://github.com/KiwiGeek/Faerie/issues/10)–[#21](https://github.com/KiwiGeek/Faerie/issues/21))

Scope queries; schedulers; NPC helpers; hazards; scoring; death hooks; soft-death; optional combat module; mood/fluids; random encounters.

### ZORK1 — port fidelity ([open `zork1` issues](https://github.com/KiwiGeek/Faerie/issues?q=label%3Azork1+is%3Aopen))

Infocom behaviors simplified in the sample. Each issue cross-links related ENGINE work where applicable.
See `src/Faerie.Samples.Zork/AGENTS.md` for agent guidance and `ZorkSimplifications` / `ENGINE-LIMIT` markers in source.

### AVALONIA — presentation ([#40](https://github.com/KiwiGeek/Faerie/issues/40)–[#42](https://github.com/KiwiGeek/Faerie/issues/42))

Save/load browser; **location stills** (in-transcript pictures + optional chroma-keyed overlay + lightbox); sound/music.

### CONSOLE ([#43](https://github.com/KiwiGeek/Faerie/issues/43))

`Faerie.Terminal.Console` front end.
