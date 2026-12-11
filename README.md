# DragonStudio

A dragon designer inside School of Dragons: paint a dragon's colours and resize its parts, species by species, with
the parts picked by hand on each dragon's mesh. A BepInEx mod; no standalone app.

Status: **project skeleton**. The plugin loads and hot-reloads, nothing else yet. `PLAN.md` has the decisions, the
architecture, what's known about the game's dragons, and the build order (first: a development boot straight into a
one-dragon scene).

## Use

```bash
. /mnt/shared/SoDOff/env.sh
sod reload DragonStudio      # build and hot-swap into the running dev client
sod restart                  # build, deploy and relaunch (needed once to install it)
```

## Layout

- `Plugin.cs`: the plugin, the Mods tab switch hooks, `Patches.Install` (idempotent), `HotReload.Run`.
- `PLAN.md`: the project brief.
- `Directory.Build.props`: game, Unity and BepInEx references (shared settings, copied from the other mods).
