# Wildmender Mods

BepInEx 5 / Harmony mods for Wildmender (Unity 2021.3.27f1, Mono, Windows build under Proton).
Each mod is a separate plugin in its own folder under `mods/`:

| Folder | Plugin | What it does |
|---|---|---|
| `mods/buildable_springs` | `BuildableSprings` | Spring Seed item that plants a new spirit spring |
| `mods/fix_cutscene` | `FixCutscene` | Cutscene diagnostics (the black intro turned out to be intentional) |
| `mods/speed_load` | `SpeedLoad` | Faster world loading, plus a load-time profiler |
| `mods/skip_splash` | `SkipSplash` | Go straight to the main menu: skips the start-up logos and autosave notice |

### Adding a mod

Create `mods/<name>/<Name>.csproj` with just the mod-specific properties (copy an existing one), and add
it to the solution with `dotnet sln add`. The shared build settings, package and game references, and the deploy
step come from `Directory.Build.props` and `Directory.Build.targets` at the repo root.

## buildable_springs

**Spring Seed.** Every player who joins a world after the first starts with a Spring Seed. Building it
anywhere creates a restored spirit spring with the starting spring's upgrade tiers (water,
5+ expansions, wellstones) and a pool of starting water. Every player must run the mod: the item
is appended to the game's item list, and the network uses item IDs.

Settings live in `BepInEx/config/com.thetrav.wildmender.buildablesprings.cfg`: number of seeds, starting
water, the spring prefab, and debug options (`GiveSeedToFirstPlayer`, `GiveSeedHotkey`).
In a new world the tutorial circle freezes the game clock, so the starting water appears only once
the circle is broken.
The item's internal ID stays `MultiTree_SpringSeed` (from the old project name), because saves store it.

## fix_cutscene

Cutscenes are rendered in-engine (scripted camera shots plus a black fade overlay), not video.
With `CutsceneDiagnostics = true` in `com.thetrav.wildmender.fixcutscene.cfg`, the camera and fade state are logged during
cutscenes. During a cutscene, F9 forces the fade off, F10 toggles post-processing and F11 toggles the upscaler.

## One-time setup

1. **.NET SDK** (build only): `sudo dnf install dotnet-sdk-8.0`
2. **BepInEx 5 (win x64)**: unzip `BepInEx_win_x64_5.4.23.x.zip` from
   https://github.com/BepInEx/BepInEx/releases into the game folder
   (`~/.local/share/Steam/steamapps/common/Wildmender`), next to `Wildmender_win64.exe`.
3. **Proton launch option** (Steam → Wildmender → Properties → Launch Options):
   `WINEDLLOVERRIDES="winhttp=n,b" %command%`
4. Launch the game once so BepInEx creates `BepInEx/plugins`, `BepInEx/config`, and `BepInEx/LogOutput.log`.
   Optional: set `Enabled = true` under `[Logging.Console]` in `BepInEx/config/BepInEx.cfg` for a live log window.

## Build

```
dotnet build -c Release   # from the repo root: builds every mod (WildmenderMods.sln)
```

If BepInEx is installed, each mod's DLL is copied to `BepInEx/plugins/<AssemblyName>/` automatically.
To build a single mod: `dotnet build mods/buildable_springs`.
Non-default game path: create `GamePath.props.user` at the repo root:

```xml
<Project><PropertyGroup><GameDir>/path/to/Wildmender</GameDir></PropertyGroup></Project>
```

## Exploring the game code

```
dotnet tool install -g ilspycmd --version 8.2.0.7535   # newer versions need a newer SDK
DOTNET_ROLL_FORWARD=Major ilspycmd -p -o decompiled ~/.local/share/Steam/steamapps/common/Wildmender/Wildmender_win64_Data/Managed/Assembly-CSharp.dll
```

`decompiled/` is git-ignored. Do not commit or redistribute game code.

## Notes

- The game uses Photon for multiplayer. Changes to gameplay state probably need every player to run the mod (or host-only logic).
- `Assembly-CSharp` is referenced publicized, so private members are accessible at compile time.
