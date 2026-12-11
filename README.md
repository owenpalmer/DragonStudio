# DragonStudio

A dragon designer inside School of Dragons: paint a dragon's colours and resize its parts, species by species, with
the parts picked by hand on each dragon's mesh. A BepInEx mod; no standalone app.

Status: **development boot** and **bone scaling** in the dev scene (`PLAN.md` has the decisions, the architecture,
what's known about the game's dragons, and the build order). Nothing is applied to dragons in the game yet.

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
| hover the dragon | it blends into its default pose (the rig's bind pose: wings spread, jaw open) |
| click empty space | back to the animation |
| drag a bone | up: bigger, down: smaller (a quarter of the screen height doubles or halves it); the bone and everything attached |
| Shift + drag a bone | only that bone's own skin: what's beyond keeps its size and place |
| R / Ctrl+R | reset the bone under the mouse / every bone |
| M | mirroring on / off (on at start): a drag or reset on one side does the same to the other |
| right drag, or left drag off the bones | orbit |
| middle drag / wheel / F | pan / zoom / frame the dragon |
| Space / Backspace | next / previous animation (the clip name goes to the BepInEx log) |

The scenario is `client-mods/SodDev/scenarios/dragon-studio.cs` (`// launch: -dragonstudio`, `// login: no`).
`sod go dragon-studio` in a game launched without the flag fails at once and says to restart.

**Time to the scene** (2026-12-10, quiet machine): the Nadder animates **15 s after the game process starts**
(17 s after `play-dev.sh` is run: Wine needs about 2 s to create the process), against about 37 s to the hub with a
remembered login. Of those 15 s: 4 s before Unity's clock starts, plugins at 8 s, `ProductStartup` ready at 13.7 s,
the dev scene's own work 1.3 s (pet types, the Nadder bundle, its animations). The plugin logs these milestones on
the "ready" line. A busy machine doubles all of it (a runaway VS Code search at 10 cores gave 47 s, and the desktop's
"Not Responding" dialog while Unity started).

## Bone scaling (`BoneEditor.cs`)

Every bone the mesh is weighted to (47 on the Nadder) is drawn over the dragon, faint while it animates. In the rig a
bone is a joint transform, and the stretch of body towards its child joints is what it moves, so each is drawn as a
tapered kite from its joint to each child joint (Blender style), or as a short stub along the bone before it when it has
none (toes, wing tips, eyes, the tail tip). The whole kite is the handle; where kites meet, the one starting at that
joint wins. The lit bone shows a ring as big as its scale and up / down arrows. Sides are paired by name (`_L_` /
`_R_`: 17 pairs on the Nadder, from the eyelids to the toes); while mirroring, the twin lights up too and gets the
same factor as the bone being dragged.

**Feet on the ground:** with any bone scaled, each frame poses the dragon twice, without the scales and with them,
and finds the lowest point of the legs' skin both times (the vertices weighted mostly to a bone named `Leg...` or one
below it: 520 on the Nadder, skinned by hand from the bone matrices and bind poses). The ground plane moves by the
difference, so longer legs lower the ground instead of lifting the dragon, and the camera keeps its framing. The dragon
itself stays where its animation puts it. The difference has two parts: the design's (the same measure in the default
pose, redone whenever a factor changes, applied at once, so a drag moves the ground with it) and the animation's (what
each frame adds to that). The animation's part bobs with every step (6 cm on Walk, 20 cm on Run with long legs), so it
goes through two exponential stages of 0.35 s: 4 and 6 mm are left.

The design
is two factors per bone, `scale` (the bone and its subtree, like the game's growth-stage bones) and `own` (its children
get the inverse, uniform scale and position, so only the bone's own skin changes), saved after every change to
`BepInEx/config/DragonStudio/<Species>.json` and loaded on every build, so hot reloads and restarts keep it.

The animations key every joint's scale, so the pose is rebuilt every frame in the plugin's LateUpdate (after the
legacy animation, before skinning): a transform value that differs from what we wrote last frame is what the
animation wrote this frame (the base); one that doesn't is an unanimated bone, whose base stays. The base is blended
towards the default pose (the prefab's own transforms), then the factors go on top. Hovering is a ray test against
the skinned meshes baked in their current pose; bones are picked on screen (within 7 px of a kite's axis). Drawing: GL triangles in pixel space
after the camera renders (`Hidden/Internal-Colored`, no depth test); labels and the help line: IMGUI.

The plugin component has three hooks (`LateUpdateHook`, `GuiHook`, `PostRenderHook`) that every build plugs into
(`Hooks.Set`), since a hot-reloaded build can't add MonoBehaviours. The hooks themselves only change with a restart.
The game's own cursor is a UI widget whose manager isn't in the dev scene, so the scene shows the system cursor.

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
  Per-frame work runs in the plugin's hooks; loading runs as a coroutine on the plugin component.
- `BoneEditor.cs`: bone display, default pose on hover, drag to scale, the design file.
- `PLAN.md`: the project brief.
- `Directory.Build.props`: game, Unity and BepInEx references (shared settings, copied from the other mods);
  `DragonStudio.csproj` adds the Unity modules for animation, bundles, audio, AI, physics and IMGUI.
