# Wildmender Mods

BepInEx 5 / Harmony mods for Wildmender (Unity 2021.3.27f1, Mono, Windows build under Proton).
Each mod is a separate plugin in its own folder under `mods/`:

| Folder | Plugin | What it does |
|---|---|---|
| `mods/buildable_springs` | `BuildableSprings` | Spring Seed item that plants a new spirit spring |
| `mods/buildable_teleporters` | `BuildableTeleporters` | Gate Seed item that builds a restored travel gate |
| `mods/buildable_houses` | `BuildableHouses` | House Seed item that builds an intact house, with a resident ghost |
| `mods/restore_villages` | `RestoreVillages` | Planned: restore ruined villages and bring them to life (see its PLAN.md) |
| `mods/fix_cutscene` | `FixCutscene` | Cutscene diagnostics (the black intro turned out to be intentional) |
| `mods/speed_load` | `SpeedLoad` | Faster world loading |
| `mods/no_social` | `NoSocial` | Removes social media links, Discord buttons and Discord Rich Presence |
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

Once Naia's altar (the tiger god) is restored, it offers a recipe that crafts a Spring Seed. By default it
costs the same as restoring a broken spirit spring; the cost can be changed under `[NaiaAltar]`.

## buildable_teleporters

**Gate Seed.** Every player who joins a world after the first starts with a Gate Seed (the first player's
starting spring already has a gate). Building it creates a restored travel gate (`Structures/SigilGate`)
that joins the network of gates, named after the player who built it ("Alice's Gate", "Alice's Second Gate").
Player gates are marked in their saved entity state, so they never self-destruct the way world gates do when
they overlap map geometry. Like world gates, they can't be moved once built.

Once Gleb's altar (the bee god) is restored, it offers a recipe that crafts a Gate Seed. By default it costs
the same as repairing a broken gate; the cost can be changed under `[GlebAltar]` in
`com.thetrav.wildmender.buildableteleporters.cfg`. Every player must run the mod (items and altar recipes are
matched by position over the network). The item is always registered after the Spring Seed, whatever order
the mods load in. Debug options: `GiveGateToFirstPlayer`, `GiveGateHotkey`.

Gates stay upright and can only be placed on roughly flat ground: the ground under 80% of the gate's
footprint must vary by no more than 0.75 m (`[Placement]` settings).

## buildable_houses

**House Seed.** Builds an intact two-storey desert house. The model (`Ruins/home`) is in the game but never
placed by the world generator, and it has no entity component, so the mod copies it at start-up into a hidden
template with a `StaticWorldEntityBehaviour` added and serves it from the virtual path `BuildableHouses/Home`.
Every player needs the mod to load these houses.

- **Placement:** upright, on ground that varies by no more than 2 m under 80% of the footprint. When the house
  is built, the host moves sand so the ground meets the floor (within 0.1 m) and blends it out over 2 m.
  Sand can't be dug below bedrock. All under `[Placement]`.
- **Residents:** when a house is first built, a ghost (picked from `GhostPrefabs`) moves in 5 m in front of it.
  Residents have no memory to give and never fade away or leave at dusk. Like all ghosts, they only appear at night.
- Houses and residents are marked in their saved entity state (`BuildableHouses.PlayerHouse`, `BuildableHouses.Resident`).
- There is no way to get a House Seed in normal play yet; `GiveHouseHotkey` gives one for testing.

## fix_cutscene

Cutscenes are rendered in-engine (scripted camera shots plus a black fade overlay), not video.
With `CutsceneDiagnostics = true` in `com.thetrav.wildmender.fixcutscene.cfg`, the camera and fade state are logged during
cutscenes. During a cutscene, F9 forces the fade off, F10 toggles post-processing and F11 toggles the upscaler.

## speed_load

Speeds up loading a world as host. On a test world (144 chunks, ~27k entities), loading went from **~48 s
to ~26.6 s**, and to **~20.8 s** when the texture cache is valid. All settings are in the
`[Speedup]` section of `BepInEx/config/com.thetrav.wildmender.speedload.cfg`, and each can be switched off
on its own. `Enabled = false` turns every speed-up off, to measure the original game.

| Setting | What it does |
|---|---|
| `FixedWaitSeconds` | Caps the three fixed 2 s waits at the end of loading |
| `WorkBudgetSeconds` | Work per frame for the time-sliced loading steps (game: 15–25 ms) |
| `UncapFrameRateWhileLoading` | Turns off vsync and the 30 fps loading cap while loading |
| `SkipRenderingWhileLoading`, `RenderHeartbeatSeconds` | Only draws a loading-screen frame when the progress bar moves, plus a heartbeat |
| `CachePrefabsWhileLoading` | Loads each entity prefab once per load instead of once per entity |
| `SkipEarlyBiomeBlend` | Skips the first of two identical biome-blending passes |
| `BatchChunksPerFrame` | Processes several chunks per frame in the soil/navmesh and texturing phases |
| `BoostTreeBuildingWhileLoading`, `TreeConcurrency`, `TreeWorkSeconds` | Builds more procedural trees at once while loading |
| `ParallelChunkParsing` | Reads and parses all chunk files on background threads |
| `CacheTerrainTextures` | Reuses terrain textures computed in an earlier session (see below) |

The values the game uses for play (frame cap, vsync, tree budget) are restored once loading finishes.

**Texture cache.** The game recomputes every chunk's terrain textures on each load. With the cache on, the
textures are written to `BepInEx/cache/SpeedLoad/<world>/` whenever the game saves. On the next load they
are reused for every chunk whose save file hasn't changed since.
- **Size:** about 1.8 MB per chunk, so ~250 MB per world.
- **Location:** the game folder, not the save folder, so Steam Cloud doesn't sync it.
- **Stale entries:** a chunk saved without the mod or on another PC is simply recomputed.
- **Cost:** a load without a valid cache is ~1.4 s slower, from copying the textures into the cache.
- **Resetting:** deleting the folder is always safe.

**Multiplayer.** Most speed-ups patch the host's load-from-save path, so they don't change what guests
receive. A guest's game receives the world from the host over the network through a separate path
(`WorldController.WaitForClientLoading`). That path polls for chunks every 2 s and waits a fixed 4 s, and
is not optimised yet. Only the general settings (frame cap, rendering, prefab cache, trees) also apply
there. Guests don't need this mod, though it doesn't hurt.

## skip_splash

Skips the start-up logo sequence and the 5 s autosave notice, so the game goes straight to the main menu.
Each can be switched back on in `com.thetrav.wildmender.skipsplash.cfg` (`SkipLogos`, `SkipAutosaveNotice`).
A "Made with Unity" screen, if shown, is drawn by the engine before any mod loads, so a mod can't skip it.

## no_social

Removes the game's links to platforms outside the game. It hides:
- the social media icons and the "Join Discord" button on the title screen
- any other button that opens a web page (each one hidden is logged with its URL)
- the "Join Discord" button in the quit dialog
- the Help buttons (title screen and pause menu), which open the FAQ website

It also stops the game connecting to Discord for Rich Presence. Each part can be switched back on in
`com.thetrav.wildmender.nosocial.cfg`. Bug reports and the multiplayer servers are left alone.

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
# Procedural trees and plants live in a separate assembly:
DOTNET_ROLL_FORWARD=Major ilspycmd -p -o decompiled/ProceduralPlants ~/.local/share/Steam/steamapps/common/Wildmender/Wildmender_win64_Data/Managed/ProceduralPlants.dll
```

`decompiled/` is git-ignored. Do not commit or redistribute game code.

## Notes

- The game uses Photon for multiplayer. Changes to gameplay state need every player to run the mod (or host-only logic).
  `buildable_springs`, `buildable_teleporters` and `buildable_houses` must be installed for everyone; `speed_load`, `skip_splash`, `no_social` and `fix_cutscene` are optional per player.
- Game logs: `BepInEx/LogOutput.log` (mods) and, under Proton,
  `~/.local/share/Steam/steamapps/compatdata/1599330/pfx/drive_c/users/steamuser/AppData/LocalLow/Muse Games/Wildmender/Player.log` (Unity).
  Saves are in `worlds/` next to `Player.log`.
- `Assembly-CSharp` is referenced publicized, so private members are accessible at compile time.

## Releasing a mod

`scripts/package.sh <mod folder>` (e.g. `scripts/package.sh speed_load`) builds the mod in Release and writes
`dist/<AssemblyName>-<Version>.zip`, laid out to unzip into the game folder. Bump `<Version>` in the mod's
csproj first. Nexus Mods page text lives in the mod's `NEXUS.md`.

## License

MIT, see [LICENSE](LICENSE). This covers the mods' own code only; Wildmender and its assets belong to Muse Games.
