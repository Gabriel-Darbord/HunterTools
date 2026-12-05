# HunterTools

Test cheats for your own hunter in Monster Hunter: World (PC, Iceborne game
build 421810, SharpPluginLoader 2.0.0): godmode, free flight, teleport to a
monster, and save/return position. Made to test our other mods
(BeTheMonster, MonsterSpawner) without being knocked out or walking across
the map.

Everything is local. The game is not told about the flight or teleports, so
in co-op other players may see your hunter jump around. Use it solo or with
friends who know.

## Keys

| Key | Does |
| --- | --- |
| **Insert** | Show/hide the status window (top left) |
| **Ctrl+G** | Godmode on/off: your hunter takes no damage (healing still works) |
| **Ctrl+F** | Flight on/off. While flying: **ZQSD** move (camera-relative), **F/V** up/down, **Shift** faster |
| **Ctrl+N** | Next monster as teleport target (nearest first, wraps) |
| **Ctrl+T** | Teleport next to the target monster (or the nearest one) |
| **Ctrl+K** | Save your position |
| **Ctrl+L** | Return to the saved position |

The hotkeys use the physical keys, so they are the same on AZERTY and
QWERTY. Turning flight off drops your hunter where it is.

## How it works

- **Godmode** (`HealthGuard.cs`): hooks the two game routines that change a
  health value (adjust at +0x1216880, set at +0x1216940), after checking
  their instruction bytes. Only your hunter's health component
  (player+0x7630) is protected: damage is dropped, lowering writes keep the
  current value. Moved from BeTheMonster, which had it as a board checkbox
  until 1.33.
- **Flight** (`FlightMotor.cs`, `Plugin.cs`): pauses the hunter's own update
  (`Move = false`, so no input or gravity) and moves it every frame with the
  SDK's `Teleport`, which writes both the model and the collision position.
  `Move` is restored when flight ends, when the hunter changes (stage change)
  and on unload. There is no collision: you can fly through walls.
- **Teleport**: 15 m from the monster on your side, 3 m up.

## Build

```powershell
.\Build.cmd
```

Builds with the repository's own .NET 8 SDK (`.tools\dotnet`), runs the
offline checks (`tools\Checks`) and stages
`artifacts\package\nativePC\plugins\CSharp\HunterTools\HunterTools.dll`
with `artifacts\package\manifest.json` and the pointer
`artifacts\package.json`.

First-time setup (both folders are git-ignored):

- `.tools\dotnet`: any .NET 8 SDK (8.0.4xx) copied here.
- `vendor\spl-2.0.0`: compile references from the SharpPluginLoader 2.0.0
  release, checked against the hashes in `references.lock.json`.

`reference\` holds read-only clones of other open-source SharpPluginLoader
projects used for reading; see `references.lock.json`.

## Status

0.1.0, 2026-12-05: built and offline-checked, not yet tried in game.
Unknowns: whether the camera follows a hunter whose update is paused, and
how the game reacts to a hunter standing in mid-air when flight ends
(expected: it falls).
