# Nexus Mods page: Speed Load

Text for the Nexus Mods page. Paste each block into the matching field. The description is BBCode,
which Nexus's editor accepts in its BBCode/source mode.

**Name:** Speed Load
**Version:** 1.0.0
**Category:** Utilities
**Requirements:** BepInEx 5 (off-site: https://github.com/BepInEx/BepInEx/releases — `BepInEx_win_x64_5.4.23.x.zip`)
**File:** `dist/SpeedLoad-1.0.0.zip`, built by `scripts/package.sh speed_load`

## Summary (brief overview, 350 chars max)

Loads your world more than twice as fast. On a large world, loading went from 48 s to 21 s, with no change to gameplay or saves. A BepInEx plugin, with each speed-up configurable.

## Description

```bbcode
[size=5][b]Speed Load[/b][/size]

Makes loading a world much faster. On a large test world (144 chunks, ~27,000 entities):

[list]
[*][b]Without the mod:[/b] ~48 s
[*][b]With the mod:[/b] ~27 s
[*][b]With the mod, from the second load on:[/b] ~21 s (terrain texture cache, see below)
[/list]

Gameplay, saves and multiplayer are unchanged. The mod only changes [i]how[/i] the game does its loading work, not what it loads.

[size=4][b]What it does[/b][/size]

Most loading time isn't spent working. The game waits on fixed timers, redraws a static loading screen every frame, and loads the same data many times over. Speed Load:

[list]
[*]Shortens three fixed 2-second waits at the end of loading
[*]Does more loading work per frame, and turns off vsync and the frame cap while loading
[*]Only redraws the loading screen when the progress bar moves
[*]Loads each kind of object once per load instead of once for every object in the world
[*]Skips a duplicate biome-blending pass
[*]Processes several terrain chunks per frame instead of one
[*]Builds more trees at once while loading
[*]Reads and parses the save files on background threads
[*]Caches terrain textures between sessions (see below)
[/list]

Your frame cap, vsync and other settings are restored as soon as loading finishes.

[size=4][b]Terrain texture cache[/b][/size]

The game recomputes the terrain textures for the whole world on every load. With the cache, they're saved whenever the game saves and reused on the next load for every part of the world that hasn't changed.

[list]
[*][b]Location:[/b] [font=Courier New]BepInEx/cache/SpeedLoad/[/font] in the game folder, so Steam Cloud doesn't sync it
[*][b]Size:[/b] about 250 MB per world
[*][b]Always safe to delete.[/b] Out-of-date parts (e.g. after playing without the mod or on another PC) are recomputed.
[/list]

[size=4][b]Installation[/b][/size]

[list=1]
[*]Install [url=https://github.com/BepInEx/BepInEx/releases]BepInEx 5[/url] ([font=Courier New]BepInEx_win_x64_5.4.23.x.zip[/font]): unzip it into the Wildmender game folder, next to [font=Courier New]Wildmender_win64.exe[/font].
[*][b]Linux / Steam Deck only:[/b] in Steam, right-click Wildmender → Properties → Launch Options, and enter:
[code]WINEDLLOVERRIDES="winhttp=n,b" %command%[/code]
[*]Start the game once and quit, so BepInEx creates its folders.
[*]Unzip this mod into the game folder. You should end up with [font=Courier New]BepInEx/plugins/SpeedLoad/SpeedLoad.dll[/font].
[/list]

To uninstall, delete the [font=Courier New]BepInEx/plugins/SpeedLoad[/font] folder (and [font=Courier New]BepInEx/cache/SpeedLoad[/font] if you like).

[size=4][b]Configuration[/b][/size]

After the first run, the settings are in [font=Courier New]BepInEx/config/com.thetrav.wildmender.speedload.cfg[/font]. Every speed-up can be turned off on its own. [font=Courier New]Enabled = false[/font] turns them all off, so you can compare with the original game. The defaults are what was measured above.

[size=4][b]Multiplayer[/b][/size]

Optional per player. The host gets the full speed-up. Players joining a host receive the world over the network, which this mod only speeds up a little. Nobody else in the game needs to have it.

[size=4][b]Compatibility[/b][/size]

[list]
[*]Tested with the Steam version of Wildmender (December 2026), BepInEx 5.4.23, on Linux (Proton). It should work the same on Windows.
[*]Doesn't touch save files.
[*]If a game update breaks part of the mod, that part switches itself off (with an error in [font=Courier New]BepInEx/LogOutput.log[/font]) and the rest keeps working. Please report it in the comments with the log.
[/list]
```

## Permissions (suggested)

- Upload to other sites: ask first
- Modify / use assets: yes, with credit
- Convert to other games: no
- Use in paid mods: no
