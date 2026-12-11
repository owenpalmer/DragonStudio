# Dragon Studio

A dragon designer inside School of Dragons (SoDOff), as a BepInEx mod. Open the studio from your dragon's page in the
journal and reshape your dragon, add spikes to it, recolour it, give it your own textures and watch its animations.
Back in the game, your dragon wears the design: beside you, in the journal and while you ride it.

**For now: the Broad Wing (adult) Deadly Nadder only.** The design is **only on your computer**: other players see
your dragon as it always was, and nothing is sent to the server.

![The studio: Shape, Bones tab](docs/shape-bones.webp)

## Features

- **A Studio button** on the journal's dragon page (next to Stats) for a Broad Wing Deadly Nadder. It opens the studio
  over the game; **Back to game** closes it. The game keeps running underneath.
- **Shape: Bones**: drag the dragon's bones longer or shorter and scroll them thicker or thinner. Controls (Left leg,
  Right leg, Tail, Head, eyes, ...) resize a whole region at once, within limits (a control ×0.5 to ×2). Add your own
  controls, switch them on and off, reset one or all. Mirror (on by default) does the same to the other side.
- **Shape: Parts**: drag spikes onto the dragon (cut from the Nadder's own mesh, so they look like its own). Move them
  over the skin, make them longer or shorter with the arrow at the tip, scroll the selected one bigger or smaller,
  delete them. **Mirror left / right** (or M) gives the selected one a twin on the other side, edited with it: on for
  parts you drag in, off for the dragon's own spikes. Parts follow the animation.
- **The dragon's own tail spikes are parts too**: click one to select it, then move it, size it, lengthen it or
  delete it like a spike you added. Left and right spikes that match are twins.
- **Make your own parts**: **Add new part** on the Parts tab, point at the dragon (what the bone under the mouse moves
  lights up: the upper arm lights the whole wing), click, and the part stands on a ball, playing the dragon's
  animations. Name it, choose how much body comes with it and how deep it sits, **Save part**. It's a new shape
  to drag on: a second pair of wings flaps with the first, a second pair of legs walks with the first.
- **Which way a part points** (Selected part): **Points along the skin** (it stands out of the skin, as spikes do)
  or **Keeps its angle** (a part you made keeps the angle it had on the dragon: legs hang down wherever you put
  them). Parts you made keep their angle, spikes point along the skin.
- **Moves with the other side** (Selected part): a part you cut from a left or right bone moves like the opposite
  side, mirrored. Legs added in front then step with the opposite back legs, a trot.

![Shape, Parts tab: a selected spike and its twin, with its arrows](docs/shape-parts.webp)

- **Texture**: the Skin, Pattern and Details colours with the game's own palette, and your own PNG images for the
  Detail, Mask and Normal maps. Copies of the originals are written to the Textures folder to start from, and the
  dragon updates as soon as you save the image in your image editor. **Use default** goes back to the game's own.

![Texture: the colours and a replaced Detail map](docs/texture.webp)

- **Animations**: every animation of the dragon by category (Idle, Ground, Flight, Actions, Moods), looped or once.

![Animations](docs/animations.webp)

- **Help**: the **?** button in the bottom right lists every mouse move and key.
- **In the game**: your Broad Wing Deadly Nadders wear the design wherever the game shows them: beside you, in the
  journal's preview and while you ride (the rider sits on the reshaped back, and longer legs keep the feet on the
  ground).
- Saved automatically, per species, as you go.
- Built from the game's own widgets, so it looks like part of the game.
- Works with [ModSettings](https://github.com/owenpalmer/ModSettings) if you have it: Dragon Studio can be switched off
  and on from its Mods tab without restarting. Not required.

![The design in the game](docs/in-game.jpg)

## Install

You need the SoDOff School of Dragons client on Windows (or Linux with Wine).

1. **BepInEx 5 (x86)**, if you don't have it yet: download `BepInEx_win_x86_5.4.23.x.zip` from
   [BepInEx's releases](https://github.com/BepInEx/BepInEx/releases) (the **x86** one: the game is 32-bit) and unzip it
   into the game's folder, the one with `DOMain.exe` in it. Start the game once and close it: BepInEx makes its
   folders (`BepInEx/plugins`, `BepInEx/config`).
   On Linux with Wine, also set the `winhttp` DLL override to "native, builtin" (`winecfg` → Libraries), or BepInEx
   won't load.
2. Download **`DragonStudio.dll`** from this repository's [Releases](../../releases) and put it in
   `BepInEx/plugins/` in the game's folder.
3. Start the game. To check it loaded: `BepInEx/LogOutput.log` (and the game's `Player.log`) has
   `Loading [Dragon Studio 0.1.0]`.

**Uninstall**: delete `BepInEx/plugins/DragonStudio.dll`. Your designs stay in `BepInEx/config/DragonStudio/`.

## Use

1. Have a Broad Wing (adult) Deadly Nadder as your active dragon. Open the **journal**, go to **Dragons** and pick it.
2. Click **Studio** (left of Stats). The studio opens with your dragon.

   ![The Studio button on the journal's dragon page](docs/journal.jpg)

3. Pick a mode at the top: **Shape** (with the **Bones** and **Parts** tabs), **Texture** or **Animations**. The **?**
   in the bottom right explains the mouse and keys.
4. **Back to game** (top right): your Nadder wears the design.

The camera: right drag orbits, middle drag pans, the wheel zooms, F focuses on the selected bone or part (nothing
selected: the whole dragon). The camera centres on the space right of the sidebar, not the whole screen.

## Your files

Everything is in `BepInEx/config/DragonStudio/` in the game's folder:

- `DeadlyNadder.json` (shape), `DeadlyNadder.parts.json` (parts), `DeadlyNadder.paint.json` (colours and images),
  `DeadlyNadder.part-shapes.json` (the parts you made), `controls/DeadlyNadder.json` (your own controls).
- `Textures/`: your images, and copies of the dragon's original Detail, Mask and Normal maps to paint over.

Copy the folder to keep a backup or to move your design to another computer. Delete the files to start over.

## Limitations

- **Only you see it.** Other players see your dragon as the game made it, and the design isn't saved to your account
  or the server. That's on purpose for now: it can't make dragons look different (or bigger) to anyone else.
- Only the Broad Wing (adult) Deadly Nadder; other species and stages are left alone. More species are planned.
- One design per species: all your Broad Wing Nadders wear the same one.
- A part you made can't be deleted from the studio yet: save another with the same name to replace it, or remove it
  from `DeadlyNadder.part-shapes.json`.
- PC only (BepInEx doesn't run on the Android client).

## Building from source

With the .NET SDK (6 or later), against your own game folder:

```bash
dotnet build -c Release -p:GameDir="C:/Games/School of Dragons" -p:BepInExDir="C:/Games/School of Dragons/BepInEx"
```

The DLL is `bin/Release/DragonStudio.dll`. GitHub builds it the same way on every push (the **Build** workflow,
`.github/workflows/build.yml`, against the SoDOff client and BepInEx downloaded from where players get them), and a
version tag puts it on the Releases page. `DEVELOPMENT.md` explains how each piece works, `PLAN.md` the plan and
what's known about the game's dragons.

## License

MIT (see `LICENSE`). School of Dragons and its assets belong to their owners; this repository contains none of them.
