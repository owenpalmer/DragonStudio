# DragonStudio

A dragon designer inside School of Dragons: paint a dragon's colours and resize its parts, species by species, with
the parts picked by hand on each dragon's mesh. A BepInEx mod; no standalone app.

Status: **development boot** (build-order step 1 in `PLAN.md`). The editor itself isn't started yet. `PLAN.md` has
the decisions, the architecture, what's known about the game's dragons, and the build order.

## Dev boot

A hidden launch option, `-dragonstudio` on the game's command line: the game starts as usual until its config, main
bundle and startup data are ready (`ProductStartup.pIsReady`), and then, instead of the login screen, opens an empty
scene with the adult Deadly Nadder (animation set Full, 41 clips, standing idle), three lights, a 1 m checker ground
and an orbiting camera. Without the flag the plugin patches nothing for it and the game starts normally.

```bash
. /mnt/shared/SoDOff/env.sh
sod restart dragon-studio        # build, deploy, relaunch with -dragonstudio, wait for the Nadder
sod reload DragonStudio          # hot-swap a new build: the scene is rebuilt with the new code (about a second)
cd /mnt/shared/SoDOff && ./play-dev.sh -dragonstudio      # the same boot by hand
```

| Input | |
|---|---|
| left or right drag | orbit (left will go to the editor's tools later) |
| middle drag | pan |
| wheel | zoom |
| F | frame the dragon |
| Space / Backspace | next / previous animation (the clip name goes to the BepInEx log) |

The scenario is `client-mods/SodDev/scenarios/dragon-studio.cs` (`// launch: -dragonstudio`, `// login: no`).
`sod go dragon-studio` in a game launched without the flag fails at once and says to restart.

**Time to the scene** (2026-12-10, quiet machine): the Nadder animates **15 s after the game process starts**
(17 s after `play-dev.sh` is run: Wine needs about 2 s to create the process), against about 37 s to the hub with a
remembered login. Of those 15 s: 4 s before Unity's clock starts, plugins at 8 s, `ProductStartup` ready at 13.7 s,
the dev scene's own work 1.3 s (pet types, the Nadder bundle, its animations). The plugin logs these milestones on
the "ready" line. A busy machine doubles all of it (a runaway VS Code search at 10 cores gave 47 s, and the desktop's
"Not Responding" dialog while Unity started).

## How the dragon is made

The way the store's 3D preview makes one (`KAUIStoreChoose3D.CreatePet`): the pet types come from
`RS_DATA/PfSanctuaryDataDO.unity3d` (loaded like the profile screen does, when not there yet), a stand-in
`RaisedPetData` (`CreateCustomizedPetData`: type, stage, the stage's prefab, no colours, never saved), and
`SanctuaryPetItemData` loads the prefab bundle and the animation bundle through `RsResourceManager`. The game's
`OnAllDownloaded` needs `SanctuaryManager.pInstance`, which only exists in game levels, so `StudioPetItemData`
overrides it with the same steps (instantiate, hand over the animation bundles, `SanctuaryPet.Init`). Once the
clips are in, the pet's own behaviours (AI, following the avatar, meters) are switched off and the Animation
component plays on its own.

## Layout

- `Plugin.cs`: the plugin, the Mods tab switch hooks, `Patches.Install` (idempotent; in the dev scene it rebuilds the
  scene), `HotReload.Run`.
- `DevBoot.cs`: the `-dragonstudio` flag and the `UiStartup.LoadFirstScene` patch.
- `DevScene.cs`: the scene (stage, camera, dragon, animation switching, boot timeline) and `StudioPetItemData`.
  Per-frame work runs as coroutines on the plugin component BepInEx loaded, since hot-reloaded builds can't add
  MonoBehaviours.
- `PLAN.md`: the project brief.
- `Directory.Build.props`: game, Unity and BepInEx references (shared settings, copied from the other mods);
  `DragonStudio.csproj` adds the Unity modules for animation, bundles, audio, AI and physics.
