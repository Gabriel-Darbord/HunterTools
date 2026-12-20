# HunterTools

Test cheats for your own hunter in Monster Hunter: World (PC, Iceborne game
build 421810, SharpPluginLoader 2.0.0): godmode, infinite stamina, free
flight, freecam, teleport, position readout and copy, monster freeze /
health / kill, monster speed (slow or fast) and hitbox display. Made to test our other
mods (BeTheMonster, MonsterSpawner) without being knocked out or walking
across the map. No monster info overlay on purpose: HunterPie does that.

Everything is local. The game is not told about the flight or teleports, so
in co-op other players may see your hunter jump around. Use it solo or with
friends who know.

## Keys

| Key | Does |
| --- | --- |
| **Insert** | Show/hide the status window (top left; drag it anywhere, the place is remembered) |
| **Ctrl+PgUp/PgDn** | Status window background more/less opaque (10% steps); with **Shift**, the text (down to 30%) |
| **Ctrl+G** | Godmode on/off: your hunter takes no damage (healing still works) |
| **Ctrl+F** | Flight on/off. While flying: **ZQSD** move (camera-relative), **F/V** up/down, **Shift** x3; base speed x0.25 to x20 in F9 |
| **Ctrl+C** | Freecam on/off. **Mouse** look, **ZQSD** move where you look, **F/V** up/down, **Shift** x4, **wheel** speed. Your hunter stays put |
| **Ctrl+N** | Next monster as teleport target (nearest first, wraps) |
| **Ctrl+T** | Teleport next to the target monster (or the nearest one). In freecam: move your hunter to the camera |
| **Ctrl+K** | Save your position |
| **Ctrl+L** | Return to the saved position |
| **Ctrl+P** | Copy your position (`x, y, z`, game units = cm) to the clipboard; in freecam, the camera's |
| **Ctrl+E** | Infinite stamina on/off |
| **Ctrl+R** / **Ctrl+Shift+R** | Your hunter one step slower / faster (all motions, movement included): x0.1, x0.25, x0.5, normal, x1.5, x2, x3, x5, x10, x20, x50; any value from the F9 slider |
| **Ctrl+J** | Freeze/unfreeze the target monster (Ctrl+N's, or the nearest) |
| **Ctrl+H** | Halve the target monster's health (never below 1) |
| **Ctrl+End** | Kill the target monster |
| **Ctrl+Shift+J** / **Ctrl+Shift+End** | Freeze/unfreeze all monsters / kill all monsters |
| **Ctrl+O** / **Ctrl+Shift+O** | Monster weapons (experimental): the target monster fires one shell of the weapon you hold / auto-fire on/off |
| **Hold <** | Free mouse cursor, to click any mod window without the F9 menu (same key in BeTheMonster and MonsterSpawner) |
| **L3+R3** (controller) | Open/close the F9 menu with the controller alone: D-pad or left stick moves, A selects, B goes back (and closes), Y resets a slider, LB/RB fine/fast slider steps, LT/RT page, View+D-pad other windows; the game ignores the controller meanwhile (same in BeTheMonster and MonsterSpawner, [docs/CONTROLLER-MENU.md](docs/CONTROLLER-MENU.md)) |
| **Ctrl+U** | Bullet time on/off: every monster at x0.25, your hunter at normal speed |
| **Ctrl+M** / **Ctrl+Shift+M** | All monsters one step slower / faster: x0.1, x0.25, x0.5, normal, x1.5, x2, x3, x5, x10, x20, x50; any value from the F9 slider |
| **Ctrl+B** | Hitboxes on/off: active collision shapes of monsters (red); your hunter's (blue) from the F9 menu |
| **F9** | SharpPluginLoader's menu, HunterTools section: Hunter (copy, godmode, stamina, infinite ammo, auto fire, fire speed), Monsters (health slider, freeze, kill, next target, freeze all, kill all, bullet time, speed, hitboxes), Saved positions (named, per map, Go/Delete; kept in `%APPDATA%\HunterTools\positions.json`), Damage (your hits: all damage, raw, element, status, stun, part breaking, element of every hit; monster hits on you: all damage taken, damage, element and blights, status, stun; right-click a slider resets it), Monster weapons (experimental: shell, owner, aim, height, ahead, interval, fire, auto-fire), Mantles (no cooldown, never run out), Camera (field of view 50-160%, distance 50-400%), Window, open by default (show, key hints, background and text opacity, reset) |

The hotkeys use the physical keys, so they are the same on AZERTY and
QWERTY. Turning flight off drops your hunter where it is.

## How it works

All damage (0.13.0) multiplies the health a monster loses (All damage) or your hunter loses (All damage taken), whatever the hit: melee, bowgun and bow shots, element, blights. It works in the two health routines HunterTools already hooks for godmode (adjust at +0x1216880, set at +0x1216940, bytes checked): a negative adjust is multiplied, a lowering set has its drop multiplied (not twice when the set comes from an adjust). Monsters are recognised by their health component (monster+0x7670), your hunter by player+0x7630. The per-type sliders below it scale attack data and do not reach shots (projectiles have their own attack data); the loader log says how many hits each scan adjusted. In someone else's session the monsters' health is the host's: whether a guest's scaled hits count there is not known yet.

Fire speed (0.12.0): while the left mouse button is held with a light or heavy bowgun in hand (game in front, no ImGui window using the mouse), hunter speed is multiplied by this factor (1 to 20), so recoil and reload play faster and the gun fires more often; walking is not sped up unless you fire. Anything done while the button is held is sped up too.

Auto fire (0.11.0, reworked in 0.13.3): while the left mouse button is held with a light or heavy bowgun in hand, the game is shown the button released for a moment after each shot, then pressed again. Since 0.13.3 this is done in the game's own mouse data, not with Windows input: SendInput clicks (0.11.0-0.13.2) never reached the gun, since DirectInput merges every mouse and a synthetic release does not end the real mouse's press (only the first shot went off). HunterTools hooks the sMhMouse singleton's update (its virtual function 6, the singleton checked by its DTI name), the same function SharpPluginLoader hooks to keep clicks over its windows from the game, and clears bit 0 of sMhMouse+0x108 (the combat buttons, left button) on release frames, as the loader does. This one address cannot be checked against its instruction bytes: the loader has already hooked it, so it is taken from the checked singleton's own function table, as the loader takes it. Each press is held until a shot is seen (read only, Plugin.Ammo's HunterPie layout, read before Infinite ammo refills: the equipped ammo's loaded count drops, a Wyvernblast is used, or Wyvernsnipe leaves its ready state) or 200 ms of game time pass (200 ms divided by the hunter's speed, so 10 ms at x20); the release then lasts one mouse update and the press comes back on the next (since 0.14.0: 0.13.3's 30 ms release was long enough at x10 and above for the hunter to stand up from Wyvernsnipe's prone pose between shots). While Wyvernheart's rounds go down, the press is kept. The pace follows the gun, recoil, reload and hunter speed. The status row shows the shots seen and the re-presses, or "mouse not seen" if the hook is never called. No releases while the game is in the background, < is held or an ImGui window (F9 menu, a mod window) uses the mouse. Mouse only: a controller's trigger is not repeated.

Infinite ammo (0.10.0) keeps the loaded clip of every ammo type full, so light and heavy bowguns never reload. Layout from HunterPie-legacy (MIT, map 421631, like the mantles): weapon mechanics at `*(*(*(*(*(player+0x98)+0x10)+0x70)+0x18)+0x550)+0x236C`, 40 ammo entries of 0x18 bytes from +0x34 (+0x8 loaded, +0xC total, +0x10 clip size), equipped ammo at +0x454 (+0x8 entry index). All values are read safely and checked before any write; two seconds of unexpected values turn the option off. The pouch count is not changed. Special ammo (0.10.1): light bowgun Wyvernblast regeneration timer (+0x4E0, up to 60 s) held at 59.9 so mines come back at once up to the game's maximum (count +0x4DC); heavy bowgun (type at -0x18) Wyvernheart rounds (-0x14) held at 50, Wyvernsnipe recharge (-0xC, counts up to 80) set to 80 so it ends at once (works: tried by the user on 2026-12-10).

Damage tweaks (0.7.0) scale the attack data of each hit rather than the hunter's stats: every hit the game can deal is an AttackParam in an attack resource reached from an entity's collision component (SharpPluginLoader 2.0.0's `CollisionComponent`, `ObjCollision.AttackParam`, `AttackParamResource`, whose type says whether it holds hunter or monster hits). Your hits come from your hunter's and your weapon's collision; monster hits from every monster present. Fields: Attack and FixedAttack (raw), AttackAttrDamage (element), status buildup (+0x50..+0x74), stun and exhaust, PartBreakRate, ElementType. Resources are shared (all monsters of a species), so originals are kept per hit and every write is original x factor; values the game reloads become the new originals; factors back to 1 and unload restore them. Scanned once a second and at once after a change. Not covered: your status-screen numbers themselves (weapon attack, defense, resistances, skills): no verified source gives their place in memory for this game build. Monster projectiles whose attack data lives only in their shell files may not be scaled.

Monster weapons (0.6.0, experimental) make the target monster fire the shells of the weapon your hunter holds: gunlance shells and Wyvern's Fire, bowgun ammo, bow arrows, phial bursts, whatever that weapon's shell list (`.shll`) holds. Melee swings are not shells and cannot be borrowed this way. Everything goes through SharpPluginLoader 2.0.0's own API: the list is found where SPL's `Player.CreateShell` looks (melee weapons: weapon+0x1D90; bow and bowguns: the hunter's shll array, entity+0x56E8), its type (rShellParamList), shell count and the shell itself are checked, then either **owner: monster** puts the list in a free slot of the monster's shll array (`Entity.RegisterShll`) and fires it with `Entity.CreateShell`, the call monsters use for their own projectiles, or **owner: you** fires it as your own shell from the monster (`Player.CreateShell`). The lists lent to monsters are taken back on unload. Origin: the monster's position raised by Height and pushed forward by Ahead; aim at your hunter's chest or straight ahead. Solo only.

Mantles (0.5.0) use HunterPie-legacy's layout for game build 421631 (Apache-2.0): equipped tool ids at `*(*(*(player+0xC0)+0x8)+0x78)+0x2E8+0x34/0x38`, per-tool float tables at `*(*(*(player+0x80)+0x80)+0x18)+0x460` (cooldown left +0x99C, full +0x9EC; time left +0xA8C, full +0xADC; index id*4). Each value is read safely and checked (full 1 s to 1 h, left between 0 and full) before any write; after two seconds of unexpected values the options turn themselves off.

Camera (0.9.0) changes the main camera only while the game builds its matrices: hooks on the camera's view function (uCamera virtual 34: the eye is moved along the target-to-eye line for the call) and projection function (virtual 35: field of view +0x144 scaled for the call), both set back right after, so the game's camera logic never keeps our values. Virtual 33 (the target-world query used by camera follow) calls the view function itself and is left unchanged. Addresses and instruction bytes come from BeTheMonster's camera evidence (uMhCamera, uInterpolationCamera, uMhSimpleCamera, build 421810) and are checked before hooking; a camera class not in that table is left alone and F9 says why. The hooks exist only while a factor is not 100%. BeTheMonster's camera preview hooks the same functions: with both on, whichever comes second refuses. 0.5.0 to 0.8.0 wrote the fields from OnUpdate, before the game's camera update, which overwrote them: no visible effect. Paused during freecam.

Hunter speed (0.4.0) multiplies the playback speed of your hunter's body animation layer (player+0x468, speed at +0x11C). Movement follows the animation, so walking and running speed up with everything else (attacks, gathering). Since 0.9.2 every motion layer of the component is multiplied, not only the first (the layers are found by their DTI, nAnimation::Layer::MotionLayer, and each one's speed sits at the same distance from its start as +0x11C from the first's). Since 0.9.1 the first layer uses SharpPluginLoader's own speed hold (`AnimationLayer.LockSpeed`, set from OnUpdate and written by the loader right before the layer's update), as the TravelQuick reference mod (MIT) does on the same layer; the hold follows the game's speed (read back after each update) x factor. Until 0.9.0 it was written from `OnEntityAnimationUpdate`: subscribing to that event makes the loader read +0x55B8 of the owner of every animation layer in the game, which crashed the game on 2026-12-06 (AccessViolation in `AnimationLayerComponent.UpdateHook`). A multiplier, not a fixed value, so hitstop and slow motions keep their shape; set back when turned off or on unload. Since 0.8.0 the blend between two motions is shortened by the same factor (its interpolation frames, handed over by `OnEntityAnimation`). While it is on, each new hunter action is logged once (set, id, name) so a later version can offer movement-only speed.

- **Interface**: Dear ImGui (ImGui.NET 1.90) drawn by SharpPluginLoader. The
  status window is a free-floating ImGui window (`Plugin.Window.cs`); the
  controls are a section of SharpPluginLoader's F9 menu (`Plugin.Menu.cs`).
  Opacity, key hints, visibility and window position are saved in
  `%APPDATA%\HunterTools\settings.json` (outside the game folder, so the
  profile manager never sees it).

- **Godmode** (`HealthGuard.cs`): hooks the two game routines that change a
  health value (adjust at +0x1216880, set at +0x1216940), after checking
  their instruction bytes. Only your hunter's health component
  (player+0x7630) is protected: damage is dropped, lowering writes keep the
  current value. Moved from BeTheMonster, which had it as a board checkbox
  until 1.33.
- **Flight** (`FlightMotor.cs`, `Plugin.cs`): lifts the hunter 1 m and puts
  it back on the flight path every frame with the SDK's `Teleport` (model and
  collision position), while its own update keeps running. 0.3.0 paused that
  update instead: the position changed but the visible model and the camera
  did not (game test 2026-12-05), because that update is what refreshes them.
  Expect the falling pose while flying. No collision: you can fly through walls.
- **Freecam** (`Plugin.Freecam.cs`): pauses the game camera's own update
  (`camera.Move = false`) and writes its eye and target every frame, the
  same mechanism as BeTheMonster's direct-control camera (its 1.32 trace
  shows a paused camera keeps the written pose). Mouse movement comes from
  `sMhMouse` +0xFC/+0x100/+0x17C, the fields SharpPluginLoader's renderer
  reads. The hunter is paused meanwhile. Freecam refuses to start while
  another mod (BeTheMonster's direct control) holds the camera, and ends by
  itself if the game takes the camera back.
- **Teleport**: 15 m from the monster on your side, 3 m up.
- **Position** (`Plugin.Menu.cs`): the status window shows it; the copy goes
  through ImGui's clipboard on the render thread.
- **Infinite stamina** (`Plugin.cs`): stamina is set to its max every frame
  in the hunter's vitals component (player+0x7630): stamina +0x12C, max
  +0x130, from HunterPie's `MHWHudStructure` for this game build (the same
  component holds health +0x64 / max +0x60, as in SharpPluginLoader). It
  switches itself off if the max does not look like a stamina value.
- **Monster controls** (`Plugin.Monsters.cs`): freeze is the SDK's
  `Model.Frozen` (pauses all the monster's processing, animations included;
  MonsterSpawner's pause, seen working in game). Health is the SDK's
  `Monster.Health`; kill writes 0, which MonsterSpawner's co-op lab traces
  show followed by the game's own death and destruction callbacks. Speed
  (slow or fast) multiplies the SDK's `Monster.Speed` (1.0 normal) on every monster
  each frame and restores the original values when set back to normal, on
  quest exit and on unload. Hunter speed is not changed.
- **Hitboxes** (`Plugin.Hitboxes.cs`): the active nodes of each entity's
  object-collision component (SDK `Entity.CollisionComponent`, +0x6A8, the
  component a weapon registers its attack `.col` files on), read with
  ReadProcessMemory on the game thread and drawn with SharpPluginLoader's
  primitives (spheres, capsules, oriented boxes; boxes as lines), at most
  256 per frame. This shows attack shapes while they are active, not the
  parts you can hit. Shapes more than 100 m from their owner are counted as
  "far" in the status line and not drawn. One read per node and per
  geometry, at most 600 reads per frame; the status line shows the scan time.
- **Frame readout**: the status window shows the frame time and this
  plugin's own cost per frame; while hitboxes, freecam or flight are on, the
  loader log (`SharpPluginLoader.log`) gets a `[HunterTools] perf:` line
  every 10 s.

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

0.13.1, 2026-12-06: auto fire holds each press until a shot is seen (0.11.1-0.13.0 kept you from firing at all). Not tried in game: hold the left button with normal, rapid and spread ammo, with and without infinite ammo; the status row should count shots.

0.13.0, 2026-12-06: All damage and All damage taken (final health lost, any hit) after x100 raw changed nothing in a joined session. Not tried in game: solo first, then as a guest.

0.21.1, 2026-12-20, from the user's test of 0.21.0 (snipe speed x15, auto fire: "still stands up"; the watcher showed one snipe per hold, the hunter standing up by itself after it, then kneeling 4 s without a second snipe): auto fire holds the press through each snipe and the kneel and re-presses in Wyvernsnipe's kneel (SIT_AIM_IDLE) again, so snipes repeat; **Stay kneeling**: with auto fire on and the button held, the stand-up the game starts after a snipe (IDLE or SIT_AIM_TO_IDLE) is redirected to the kneel (SIT_AIM_IDLE) in the player action hook, as No knockback redirects reactions; logged as "Stay kneeling". Installed 2026-12-20: snipes repeat (about 4-5 a second at x15) but the hunter still stood up between them.

0.21.2, 2026-12-20, from the user's test of 0.21.1: the stand-up was the shot's end animation (SHOOT_SIT_AIM_END), which played before the IDLE that Stay kneeling redirected; Stay kneeling now redirects the shot's end to the kneel too. Installed and tried 2026-12-20: works (repeats kneeling); the Wyvernheart gatling with auto fire also works (about 25-29 shots/s at hunter x50).

0.21.3, 2026-12-20, from the user's play with 0.21.2 ("I still get caught on fire with no afflictions"): blights (fire, water, thunder, ice, dragon) come from a hit's element, not from the status fields No afflictions cleared; with No afflictions on, monster hits and projectiles now have no element (their raw damage stays, their elemental damage goes). Blights from the ground (lava, hot areas) are not hits and are not covered. Not tried in game.

0.21.0, 2026-12-19 (installed 2026-12-20; Wyvernsnipe at x15 still stood up and fired once per hold): **No afflictions** (F9, next to No knockback): incoming hits carry no paralysis, sleep, stun or other buildup, and a paralyse, sleep or stun reaction that still starts is replaced by idle. The damage scan now also covers small monsters (vespoids and the like, found on the game's unit lists, `Plugin.SmallMonsters.cs`), so No afflictions and the damage factors apply to their hits too. **Parts and wounds** (F9, under the target): each part's health and how often it was emptied, Weaken one part or all (health to 1: the next hit breaks it, flinches the monster or cuts the tail; some breaks need it twice), Keep them weak, and the target's open wounds with time left (read only). Scenario verbs `no-affliction`, `weaken-parts all|flinch N|break N`, `keep-parts-weak`. **Find best fire speed / snipe speed** (F9, under the sliders): tries speeds in turn while you hold fire (auto fire turned on) and keeps the lowest one within 3% of the most real bullets a second; it counts the bullets themselves (units of class `uShellPlGunner`, which only exist for shots that went off), so shots lost at too high a speed count against it. Hunter speed multiplies fire speed, so the result is for the hunter speed set at the time. The readout now shows bullets seen per second next to shots per second. Auto fire keeps the button held during Wyvernsnipe: its release after each snipe made the hunter stand up and kneel again (seen live at x15), while a held button repeats snipes kneeling. Auto fire also works with the Wyvernheart gatling: once the button has been held 0.35 s with that gun and no normal shot went off, it keeps the press held until you let go (its re-presses restarted the spin-up, so the gatling never fired: 11 s and 14 s holds, no bullet, recorded 2026-12-20). Weakening was tried live on a Banbaro (head and horn broke on the next hits). Opening wounds is not offered: writing a wound slot as the clutch claw does opened nothing. Not tried in game: the gatling with auto fire on; Find best fire speed with normal, spread and pierce ammo, and Find best snipe speed; Wyvernsnipe with auto fire at x15 and above (should stay kneeling); No afflictions against a vespoid and a Great Girros; the Parts menu itself; small monsters' hits with the damage factors.

0.20.0, 2026-12-18: controller menu (the user plays streamed to the phone with a controller): L3+R3 opens and closes the F9 menu, which is then driven by the controller alone while the game gets a neutral controller; Y resets the highlighted slider. Own copy in `GamepadMenu.cs` and `PadRules.cs`, same in BeTheMonster and MonsterSpawner. Controls, how it works and a 13-step test: [docs/CONTROLLER-MENU.md](docs/CONTROLLER-MENU.md). Not tried in game.

0.19.0, 2026-12-11: scenarios, for staged fights and showcase videos (the user's idea; record only, no step editor, by the user's choice).
- F9 Scenario section, Ctrl+Shift+Y record/stop, Ctrl+Y play/stop, status row. Recording notes each mod action you trigger (keys or F9) with the time since the previous one: target choice (by species, "target Diablos": the nearest one alive on replay), teleport to target, turn me / turn monster, inflict, health percent and numbers, freeze, freeze all, kill, kill all, bullet time, monster and hunter speed (a dragged slider keeps its last value), godmode, stamina, no knockback, monster perks, monster hits give me, freecam on/off. With "Record my position", a place step (position and facing) is added before an action when the hunter moved more than 1.5 m or turned more than 15 degrees; "Replay positions" teleports and turns the hunter there. Toggles are recorded as their resulting state (on/off), so a replay ends the same whatever the starting state.
- Playback runs on the game thread with the same waits after a 3 s countdown; your own moves and attacks are never recorded or played (monster AI would make a replay of them drift at once). Saved as text in %APPDATA%\\HunterTools\\scenarios\\<name>.txt, one step per line ("+1.25 inflict Sleep", dot decimals), editable by hand; unknown lines are skipped and logged.
Not tried in game: all of the above.

0.18.2, 2026-12-11: from the user's request while playing 0.18.1 (only "Next target" to choose a monster; is there a blinded ailment?):
- Target buttons (F9 Monsters): Previous, Next target, Nearest and Game target. Game target is the large monster the game targets (top right of the HUD, followed by the target camera); watched in the running game while the user pinned monsters on the map and switched focus: both changed the same field, +0x148 of a game singleton (HunterPie legacy reads it too). Its address comes from the instruction mov rcx,[rip+disp32] at exe+0x249F4F, bytes checked first (one of 215 that load it); the monster read there must be a living one.
- Turn me toward it and Turn it toward me: yaw only, Model.Rotation (as flight does). Not while flying.
- Flash (blinded) in the monster Inflict row: the monster's flash ailment (id 9, 20 s) with DAMAGE_FLASH or DAMAGE_FLASH_FLY_G.
- "Inflict on me" crashed the game in 0.18.1 (the user's test: paralysis; the Windows event log shows an AccessViolation inside ActionController.DoAction, called from InflictOnHunter): a hit reaction started by hand lacks the data a real hit prepares. Removed. Instead "Monster hits give me" (F9 Hunter): poison, paralysis, sleep, stun, blast or bleeding; every monster hit and projectile carries a buildup of 1000 of it (attack data status fields, same scan as the damage sliders), so the next hit that lands gives it through the game's own rules. No flash for the hunter: attack data has no flash field.
- Monster ailments in 0.18.1 worked on Diablos (the user's log): paralysis and sleep reactions still playing after 5 s with the ailment active. Its +0x70 counts the time spent up from 0 (logged 1.0 after 1 s, 5.0 after 5 s), not the time left: now written 0.
Not tried in game: all of the above.

0.18.1, 2026-12-11: No recoil and Fast reload turned themselves off at once: the safety check refused the ammo table because the last five ammo types (Iceborne's special ammo) hold other numbers, up to 30, in the clip array. Those five are now neither checked nor changed (as before, their ids were never changed). Checked against the running game: 2995 ammo entries change over the 198 sheets; on the user's bowgun Normal 1 goes from recoil id 5 to 0 and reload id 5 to 0 (normal reload: no bowgun has a fast reload for it).
- Snipe speed (F9 Hunter section, under Fire speed; status row): its own speed factor for Wyvernsnipe (SIT_AIM actions), which fire speed leaves alone since its shot went missing at x20. Recorded at x1 with the button held: SHOOT_SIT_AIM 0.5 s, then SIT_AIM_IDLE 0.12 s, about 1.6 snipes a second. Snipes count in the shots-per-second readout and log, to find the highest speed that still fires.
- Ailments (F9): "Inflict" on the target monster (Paralysis, Sleep, Stun, Poison, Tired) and "Inflict on me" (Paralysis, Sleep, Stun). Monster ailment data read in the running game (layout from HunterPie legacy, MIT): monster+0x1BC40 holds 25 ailment pointers, data at pointer+0x148 (owner, active +8, id +0x10, max duration +0x14, buildup +0x30, threshold +0x40, time left +0x70, count +0x78); stamina at +0x1C0F0, max +0x1C0F4. An ailment is marked active with its full duration and the monster sent to its own reaction (DAMAGE_PARALYSE/PARALYZE, DAMAGE_SLEEP, DAMAGE_STUN) with Monster.ForceAction; Tired sets stamina to 0. Buildup, threshold and count are left alone. The log shows the monster's action and the time left 1 s and 5 s later. The hunter is sent to Common::DAMAGE_PARALYSE_L, DAMAGE_SLEEP_DOWN or DAMAGE_STUN.
- Monster perks (F9 Monsters, all monsters, status row): infinite stamina (stamina kept at its maximum, so never tired) and no knockback (flinches, topples, knock-downs and falls from the air replaced by the monster's idle in the monster action hook; ailments, traps, capture, flash, clutch claw and mounting kept). Every replaced reaction is logged (first 40).
Not tried in game: all of the above. Unknown: whether a monster stays paralysed or asleep for the full time when sent there this way, and whether the hunter's ailment actions end by themselves.

0.18.0, 2026-12-11: from the user's test of 0.17.0 (no bullets at fire speed x50; moving actions left out of fire speed took the boost away; damage sliders still missed bowgun shots, the resource hook saw no attack file):
- Fire speed applies to moving again (the user's choice: fast legs with a fast fire rate); only Wyvernsnipe is left out.
- Fire speed: at x50 the user saw casings fly out but no bullet and no damage (the frame that spawns the bullet is skipped), while x20 fired fine. The slider keeps x50 but warns above x20, and a shots-per-second readout (F9 under the slider, the window's Fire speed row, and the log every 2 s while firing, with the ammo slot and options) is there to find where each ammo starts losing bullets. Shots per second cannot pass about 30: one shot per click, a click needs a frame pressed and a frame released, and the game runs at 60 frames a second (measured). Wyvernsnipe (SIT_AIM) is left at the hunter speed. Leaving moving actions out of fire speed (tried the same day) also took the fire rate boost away, so firing speeds up the legs again, as the user prefers.
- No recoil and Fast reload: the bowgun ammo table (common\\equip\\shell_table, rShellTable) read in the running game: 198 ammo sheets, each with clip size, recoil id and reload id per ammo type (39 bytes each at +0x8, +0x2F, +0x56; the clip sizes matched the equipped bowgun). Meanings from MHW-Editor's lookups (Synthlight). Each ammo gets the lowest recoil of the same kind (normal, cluster, rapid fire) and the fastest reload that some bowgun already uses for that ammo; auto-reload, Wyvern and sticky rapid fire are kept; originals written back when off. If a shot still kicks, re-equip the bowgun (the sheet may be read when equipping).
- Damage sliders reach shots and projectiles: the damage scan also follows each shell of the shell lists of your hunter (the 8 slots at entity+0x56E8 and a melee weapon's list at +0x1D90) and of the monsters to its collision resource (shell +0x198, checked by the vtable of the entity's own collision resources) and that resource's attack data (+0xB8, shell types only). Read in the running game: the hunter's shells share hm\\common\\shell\\collision\\object (97 hits, PlayerShell). Until now only melee hits were in reach, so for a bowgun Raw, Element and Status did nothing, and monster fireballs kept their damage and knockback. Not known yet: whether bowgun ammo damage comes from this data. (Catching attack files through the resource hook, tried first, saw none.)
Not tried in game: fire speed at x20 to x40 per ammo with the readout, No recoil and Fast reload (re-equip if a shot still kicks), Raw x10 on bowgun damage numbers.

0.17.0, 2026-12-11: from the user's tests of 0.16.0 (normal ammo now fires faster; Wyvernsnipe still misbehaves; still knocked down by Pink Rathian; the pouch total still went down):
- No knockback also replaces every hit reaction the game starts on your hunter (flinches, knock-downs, launches, wind, tremor, roar, mud, wall and ground slams, the lying poses) with idle, through SharpPluginLoader's player action hook. Grabs, paralysis, sleep, stun and guard reactions are kept. The log lists each reaction replaced (first 40).
- Infinite ammo (pouch never goes down) and Infinite clip (no reload, the old option) are separate. Infinite ammo writes back drops of the ammo totals and of the ammo pouch while a bowgun is drawn; special ammo (Wyvernblast, Wyvernheart, Wyvernsnipe) is refilled by Infinite ammo.
- All damage: unchanged in the end. The user saw the usual damage numbers and thought it did nothing, but at x0 no monster lost health: it scales the health lost, not the numbers shown (they come from the hit itself). The menu now says so and warns near x0, and the log records each change. (A per-frame version written the same afternoon was dropped before release: it would have scaled damage twice.)
- Hitboxes showed nothing: the shape data of each collision geometry starts at +0x20, not +0x10 (read in the running game: the hunter's body capsule, ends at +0x20 and +0x30, radius +0x40; spheres centre +0x20, radius +0x2C), so every shape was rejected. Your hunter is now scanned before the monsters, which used up the read budget.
- Monster health can be set to exact numbers: current and maximum (1 to 10 000 000) in the F9 Monsters section, filled in from the target, with Set numbers and Read.
Not tried in game: all of the above; check that the pouch count stays put, that crafting and the item box still work with the weapon sheathed, and that a cancelled knock-down leaves the hunter able to move.

0.16.0, 2026-12-11: hunter speed (and fire speed) use the game's own per-frame speed request, player+0xE180: in the hunter's update (exe+0x1F637A0) it multiplies the speed of every animation layer and every motion slot, then is reset to 1.0. Found by reading the running game's code (read only) and recording the bowgun while firing: the hunter's action only switched between WP_12::AIM_IDLE and AIM_TO_IDLE (set 3, ids 67 and 66); the shots themselves start no action of their own, so the shot and recoil motions play on a partial layer or a motion slot the old method (one slot held per layer) never changed, which would explain why fire speed did nothing to the fire rate. To be confirmed in game. The three instructions that use the field are checked before use. Not tried in game: fire speed x2 and x5 with normal ammo, Wyvernsnipe, walking and sprint transitions at x3.

0.15.0, 2026-12-11: No knockback (F9 Hunter section, status row): monster hits keep their damage but their knockback type (AttackParam+0xA0) becomes NoKnock (39), so no flinch, trip, launch, push, roar, wind or tremor reaction; grabs are kept. Same scan and restore rules as the damage tweaks (monster attack data, once a second). Hunter speed stays x1 during the capture net (Common::SLINGER_MUSHI_AMI_*), which hung the game above x1 (2026-12-11). Hunter actions are now also logged while fire speed is active, to find what paces a bowgun. Found in game on 2026-12-11: fire speed does not change a bowgun's fire rate (only the walk while the button is held), and Wyvernsnipe at high speed loops its animation without the shot going off (probably a frame event skipped at that speed). Not tried in game: No knockback, the net at x2.

0.14.0, 2026-12-10: every slider takes a typed value (double-click, or ImGui's Ctrl+click; same in BeTheMonster and MonsterSpawner, `Slider.cs`) and resets on right-click; Reset buttons per section and "Reset all" (options off, sliders at default; saved positions and the window look are kept). Auto fire: one-update release and a press timeout in game time, Wyvernblast and Wyvernsnipe shots detected. Not tried in game: Wyvernsnipe with fire speed x10 to x20 and auto fire, double-click typing.

0.13.3, 2026-12-08: auto fire works in the game's mouse data (sMhMouse+0x108) instead of SendInput, which only ever let the first shot go off. Not tried in game: hold the left button with a bowgun; the status row should count shots and re-presses ("mouse not seen" means the hook is not called).

0.13.2, 2026-12-06: hold < frees the cursor again: an invisible full-screen window behind all others (shared by the three mods) makes SharpPluginLoader's mouse hook stop the re-centring at the right moment of the frame. 0.12.1-0.13.1 wrote the flag from the render thread, too late: the cursor stayed in place.

0.12.1, 2026-12-06: hold < for a free mouse cursor (`FreeCursor.cs`, same behaviour in BeTheMonster and MonsterSpawner). The cursor-centring flag Gui+0x147A8 is set only after the instruction that reads it (exe+0x4898F0) is checked. Auto fire and fire speed pause while < is held.

0.12.0, 2026-12-06: fire speed (F9 Hunter section, status row). Not tried in game: check the fire rate at x2 and x5, with and without auto fire.

0.11.1, 2026-12-06: auto fire has no set rate: it presses on every other game frame, so it fires as fast as the gun allows. Hunter speed shortens recoil and reload, so it raises the fire rate.

0.11.0, 2026-12-06: auto fire (F9 Hunter section, rate slider, status row). Not tried in game: check that holding the left button keeps a bowgun firing, the rate that suits each ammo, and that menus opened with the button held do not get clicked.

0.10.1, 2026-12-06: the option is called Infinite ammo and covers special ammo (Wyvernblast, Wyvernheart, Wyvernsnipe). Not tried in game: check each special ammo, the Wyvernsnipe recharge especially (the direction of its timer is read from HunterPie's display code).

0.10.0, 2026-12-06: bottomless bowgun clip (F9 Hunter section, status row). Not tried in game: check that the clip stays full while firing, and whether the pouch count still drops per shot (then the pouch would still run out).

0.9.2, 2026-12-06: hunter speed applies to every motion layer of the hunter, not only the body layer (aim strafing plays on another layer). The layers are found by type once (the loader log says `Hunter speed: N motion layers at ...`); if they are not found, only the body layer changes and the log says so. Not tried in game.

0.9.1, 2026-12-06: crash fix. The game closed about 8 s after the hunter loaded (AccessViolation in SharpPluginLoader's animation-layer update hook). HunterTools no longer subscribes to `OnEntityAnimationUpdate`, whose subscription made the loader read deep into every animated object; hunter speed uses the loader's speed hold instead.

0.9.0, 2026-12-06: camera field of view and distance work through the camera's matrix functions (see How it works); distance up to 400%. Not tried in game: check in the hub and on a quest that both sliders show, and whether the Camera section reports a refused function.

0.8.0, 2026-12-06: speeds past x3. Hunter and monster speed go up to x50 (Ctrl+R/Ctrl+M ladder adds x5, x10, x20, x50; the F9 radio rows became logarithmic sliders, Ctrl+click types a value, right-click sets normal) and flight gets a base speed factor (x0.25 to x20, Shift still x3 on top). Hunter speed also divides the blend between two motions (SharpPluginLoader's `OnEntityAnimation` interpolation frames), which the layer speed left at normal: walk into sprint was the visible case. Not tried in game at these values: very high animation speeds may skip hit frames or let the hunter clip through the ground.

0.7.1, 2026-12-05: damage sliders go from x0 to x100 (logarithmic, so x0.5 to x2 stays easy to set; Ctrl+click a slider to type a value).

0.7.0, 2026-12-05: damage tweaks (F9 Damage section, status row). Not tried in game: check that x2 raw doubles your damage numbers, that damage taken x0 stops monster hits hurting, and which monster attacks (projectiles?) stay unchanged.

0.6.0, 2026-12-05: monster weapons (Ctrl+O, Ctrl+Shift+O, F9 section, status row). Not tried in game. The questions: does a hunter shell owned by a monster spawn at all, and does it hurt you (owner: monster)? With owner: you it should behave like your own shot, hitting monsters. If the game crashes on Ctrl+O with owner: monster, say which weapon and shell number; owner: you is the fallback. The offsets come from SPL's source at commit c60337d, which matches the 2.0.0 Core we compile against for every member used (the build would fail otherwise), but the field offsets themselves are SPL's, not re-checked here.

0.5.0, 2026-12-05: named saved positions per map, bullet time (Ctrl+U), freeze/kill all (Ctrl+Shift+J/End), mantle cooldown and duration options, camera field of view and distance (experimental). The offline checks now fail the build when a check fails (before, they only printed FAIL). Nothing of 0.5.0 tried in game yet: watch whether mantles come back at once and stay on, whether the camera sliders change the view at all, and whether kill all ends a quest cleanly.

0.4.0, 2026-12-05: hunter speed (Ctrl+R, F9 Hunter section, status window row). Not tried in game: watch whether running really covers ground faster and whether weapon motions behave; the log lines `hunter action at x...` are wanted for a movement-only option.

0.3.4, 2026-12-05: monster names with accents (French game: "Vaal Hazak Fléau") are shown correctly. SharpPluginLoader decodes the game's UTF-8 names with the Windows code page (still so in 3.1.0); HunterTools re-decodes them (`ToolRules.RepairAnsiUtf8`, covered by the checks).

0.3.3, 2026-12-05: the status window has a close button (X), like the
other mods' windows; it hides the window like Insert.

0.3.2, 2026-12-05: the F9 section "Status window" is now "Window" and opens
by default, like the matching sections of BeTheMonster 1.35 and
MonsterSpawner 0.5.3. Otherwise as 0.3.1.

0.3.1, 2026-12-05, after the first game test of 0.3.0:
- flight moved the position but not the visible hunter or the camera: the
  hunter's update now keeps running (see How it works);
- hitboxes drew a sphere at the hunter's feet in Seliana (so shapes are in
  world space); the hunter's own shapes are now off by default;
- the game became very laggy during freecam with hitboxes on, and stayed so
  for the few seconds before quitting. Cause not known: the hitbox scan is
  now capped and timed, and the frame readout and perf log will show
  whether this plugin is the cost.

0.3.0, 2026-12-05: adds position copy, infinite stamina, monster freeze /
health / kill, monster speed (slow, and fast since the same day), hitboxes
and the F9 menu. Built and
offline-checked, not yet tried in game (nor is 0.2.0). In the BeTheMonster
and MonsterSpawner profiles.

Unknowns to check in game:
- hitboxes: whether a monster's attack shapes live in this component;
- the lag seen with freecam and hitboxes;
- whether `Monster.Speed` changes a monster's animations and movement, and
  how its AI copes at x2-x3;
- whether killing a large monster this way ends a hunt quest normally;
- flight with the hunter's update running: its pose, and whether landing
  or the game's own movement fights the flight path.
