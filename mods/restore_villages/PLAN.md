# Restore Villages — plan

Bring the ruined villages back to life: players restore ruined houses, ghosts move in, and villages
produce, need and trade goods with each other, so the world feels lived in rather than only rewilded.

Status: **planning**. The mod is an empty plugin so far.

## What the game already gives us

**Buildings**
- Ruined houses placed by the world generator: `Ruins/home_broken_1`, `_1_tree`, `_2`, `_3` and `Ruins/broken_home`.
  Their roots carry `ItemDropper` (scrap that respawns), chest spawn points and a `NetworkedObject`.
- An intact desert house, `Ruins/home`. It isn't placed by the generator and is only a model; `buildable_houses`
  already wraps it as an entity (`BuildableHouses/Home`).
- Repairable canyon houses, `Ruins/home_repairable_poison` (`CanyonsRepairablePoisonStructure` + an upgrade chain).
  Destroying the poison rocks clears the fog, and a "fix building" recipe swaps in an intact, furnished
  `canyon_house`. This is the game's own "restore a house" mechanic, and a good model to copy.
- Wagons, `Wagon_01` / `Wagon_01_Mountains`, placed along roads with random cargo. The mesh is an intact covered
  wagon (wheels, shafts, canopy frame, no canvas); the abandoned look comes from texture and placement.

**People**
- Wandering ghosts (`Ghosts/<adept|artisan|elder|gardener|hermit|...>`, class `WanderingGhost`): a home position,
  wandering within a range of it, speech, and an offerings crafting station. They are visible only at night
  (global `_HideSpirits` shader value).
- `buildable_houses` already keeps resident ghosts: no memory to give, never fade, never deleted at dusk.

**Systems**
- Crafting stations and recipe lists (altars, graves, ghost offerings). Clients ask the host to craft by recipe name
  plus index, so recipe lists must be built the same way on every machine.
- Upgrade chains (gates, springs, canyon houses): restore and upgrade recipes recorded in a structure's `Upgrades`.
- Simulation (see "Simulation" below): the whole map is loaded and simulated all the time, at lower frequency far
  from players, with correct elapsed time, plus clock events (dawn, dusk, ...) everywhere.
- Saved per-entity state (`WorldEntity.State`): extra keys survive saves and travel with the entity to other players.

## Core ideas

1. **Village.** A cluster of ruined houses (and nearby wagons). Villages are found at world load by clustering
   ruined house entities: houses within ~60 m of each other belong to one village. Each village gets a stable ID
   (its lowest house entity ID) and a generated name.
2. **Village Heart.** A placeable item, like the Spring Seed, built near a village to "claim" it for restoration.
   It's the village's crafting station: its recipe list offers restoring each ruined house in range, and later
   trade and village upgrades. This avoids having to add interactions to every ruin.
3. **Restoring a house.** A recipe at the heart (costs resources, essence and maybe time). On completion the host
   replaces the ruined house entity with an intact house (`BuildableHouses/Home`, or the canyon house in the
   canyons) at the same position and rotation, flattening the ground as `buildable_houses` does. A resident ghost
   moves in.
4. **Village life.** Each restored village has a small economy, kept as data on the host:
   - population (restored houses × residents)
   - production per day, chosen by the residents' kinds (gardener → food, artisan → tools/crafted goods,
     scholar → memories/essence, ...)
   - needs per day (water, food)
   - stock, capped by storage
   - mood/prosperity: grows when needs are met, unlocks more houses, recipes and visitors.
5. **Trade between villages.** A daily trade step moves surplus stock along routes between restored villages
   (and gates). Trade is just numbers changing. When a player is near a route, a wagon is shown travelling it.
6. **Trading with players.** The village heart (or a trader ghost) offers recipes that exchange player items for
   village stock, with prices from supply and demand.

## Technical approach

- **Host-side manager** (`VillageManager`): discovers villages, runs the economy on clock events (hourly or at
  dawn, via `SimulationClock.Schedule`), and owns all decisions. Clients only show results.
- **State lives on entities.** Village data (stock, population, mood) is serialised into the Village Heart's
  `WorldEntity.State`; per-house data (restored, resident IDs) on the house entities. No separate save files, so it
  works with Steam Cloud and multiplayer for free.
- **Simulation cost.** Because the economy is plain data on clock events, distant villages cost almost nothing.
  Entities (ghosts, wagons) are only spawned or animated where it's visible. The game's own distance-based update
  rates don't affect it.
- **Multiplayer.** Every player needs the mod (new items, recipes and the house prefab). Recipe lists must be built
  identically on all machines (derive them from synced entity state, never from host-only data).
- **Save compatibility.** All IDs and state keys get a `RestoreVillages.` prefix. Removing the mod should leave a
  loadable world: hearts and houses then fall back to plain entities.
- **Shared code** with `buildable_houses` (house prefab, flattening, resident ghosts): either depend on that mod
  (BepInDependency) or move the shared parts into a small shared library project.

## Simulation reference

The whole map (12 × 12 chunks of 256 m) stays loaded. Each chunk's detail level is set by its distance to the
nearest player, and updates are passed the elapsed game time:

| Detail | Distance | Entity updates every | ≈ real time | Soil | Water |
|---|---|---|---|---|---|
| Full | ≤ 256 m | 7.5 game min | ~4.5 s | 3.75 game min | every tick |
| Limited | ≤ 512 m | 1 game hour | ~36 s | 30 game min | every 2nd tick |
| Minimal | further | 2 game hours | ~72 s | 1 game hour | every 4th tick |

A game day is ~14.4 real minutes (timescale 100). Creature decision-making slows 2–4× with distance. Weather and
ground detail only run at Full detail. Clock events fire everywhere. Code: `WorldChunkBehaviour.ChunkIntervalUpdate`,
`ChunkUnscaledUpdate`, `WorldController` (LOD by distance), `SimulationClock`.

## Milestones

1. **Find villages.** Cluster the ruined houses at world load and log them (count, positions, house types).
   Optionally show them as map markers. *Check: does clustering match what you see in game?*
2. **Village Heart + restoring houses.** Heart item and recipe list; restoring swaps a ruined house for an intact
   one, flattens the ground and moves a resident in. Decide how hearts are obtained (altar recipe, workbench, or
   found in ruins).
3. **Village economy.** Population, production, needs and stock, updated daily; status shown at the heart
   (examine text or recipe descriptions).
4. **Trading with players.** Exchange recipes at the heart or with a trader ghost.
5. **Trade between villages.** Daily trade along routes; visible wagons on roads near players.
6. **Polish.** Day-time visibility for residents (shader work), furniture and props in restored houses, a canvas
   cover or new texture for wagons, more house types.

## Open questions

- How are Village Hearts obtained, and what does restoring a house cost?
- Should residents give memories again (for example one every few days) once the village is thriving?
- Should restored villages affect the world, e.g. greening nearby land, shielding against wraiths or storms?
- Do villages need players at all once restored, or can they decline when their needs aren't met?
- Day-time visibility of ghosts: needed for villages to feel alive, or is a night-time ghost village the right tone?
