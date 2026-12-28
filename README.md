# Dragon Studio

A dragon designer inside School of Dragons (SoDOff), as a BepInEx mod. Open the studio from the **Designs** tab on
your dragon's page in the journal and reshape your dragon, add spikes to it, recolour it, give it your own textures and
watch its animations. Back in the game, your dragon wears the design: beside you, in the journal and while you ride it.

**Made on the Broad Wing (adult) Deadly Nadder**: the studio opens every dragon model the game has (each species'
Baby, Broad Wing and Titan Wing), but its tools are only tried on the Nadder so far. The design is **only on your
computer**: other players see your dragon as it always was, and nothing is sent to the server.

## Features

- **A Designs tab** on the journal's dragon page, under Saddles, Skins and Glow, for a Baby, Broad Wing or Titan Wing
  dragon (a Short Wing shows its Broad Wing's model, smaller: not yet). Its grid: **New design**, **Original** (the
  dragon as the game made it) and your designs for that dragon's model. Click one and the dragon wears it, at once;
  **each dragon wears its own** (two Nadders can look different). Under the grid, the worn one (its dragon, when you
  last edited it, its colours) and **Edit in Studio**. **New design** asks whether to start from the original look or
  a copy of the worn design, then opens the studio on it. The studio opens in place of the level you're in (the level
  is unloaded while you design: nothing of it runs or plays behind the studio); **Back to game** loads the level
  again, with its usual loading screen, puts you back where you stood and opens the journal on that dragon's Designs
  tab, the design worn.
- **Designs** (top bar): **My Designs**, every design you made, for any dragon, the latest edited first, in the
  store's look. Each card has the design's picture (taken when you leave it in the studio), its name and its dragon;
  **In game** marks the ones a dragon of yours wears (which one wears what is picked on the dragon's Designs tab).
  **Show** narrows the list to one kind of dragon. On the right, the picked design: its name (type to rename it),
  **Edit** (opens it in the studio; double-clicking its card too), **Duplicate** and **Delete** (click twice; a dragon
  wearing it goes back to its original look). Esc or the red X closes it. The studio opens on the design you had
  last.
- **New design** (the first card in My Designs): the dragon browser, every dragon model in the game found the way the
  store finds dragons: class tabs (**All Dragons** lists the ones you have designs for first), a card with each
  species' portrait (drawn once, in the pose the game photographs it in, then kept), and on the right the picked one
  in 3D (drag to turn it), its **Baby**, **Broad Wing** and **Titan Wing** (the ones it has a model of its own for)
  and **Start design**, which makes a design for that model and opens it in the studio.
- **Shape**: bones, controls and parts in one mode, the dragon holding still. Point at the dragon: the control that
  moves the skin under the mouse lights up, and a part under the mouse too; click to select it. The bones that aren't
  in a control are picked where they're drawn, with **Show bones** (under **Advanced**). The panel on the left then shows what it is, its values as sliders (length, thickness,
  size), its options and actions, and it gets handles, the same for everything: an **arrow at its end** for its
  length, a **ring** for its thickness, a **ball** for size, **four arrows** to move a part. A handle lights up when
  the mouse is near it; then drag it. The wheel on the selection does thickness or size. A line along the bottom says what the mouse and keys do with it.
- **Controls** (Left leg, Right leg, Tail, Head, eyes, ...) reshape a whole region at once: longer, thicker, or
  bigger (size within limits, ×0.5 to ×2).
  Double-click one for its own bones (Esc backs out): only they can be picked then, and the rest of the dragon greys
  out. Make a bone a control, switch controls on and off in the list under **Advanced** on the right, reset one or
  all. **Mirror left / right** (on by default, or M) does the same to the other side.
- **Making a control** (**Add new control** under **Advanced**, or **Choose its bones** on a control): click the bone
  it starts at (its driver), Next, then click the bones it acts on, or another control's bones to make that control
  part of this one (a leg's foot). Three dropdowns say how its bones follow its length, thickness and size: **on its
  own** (each bone in its own frame), **scales** (grows evenly), **with the driver** (stretched as one piece, like a
  head), or **not at all** / **keeps its size**. A control inside it follows the same way its own dropdowns say: a
  foot set to scale with thickness gets bigger as the leg thickens. The sliders try it out and are put back on Done.
- **Parts**: drag shapes from the library on the right onto the dragon (spikes cut from the Nadder's own mesh, so they
  look like its own, mushrooms, and the parts you make). Move them over the skin with their arrows, make them longer or
  shorter (a wing or tail you made grows along its own bones), bigger or smaller, delete them. They sit on the body, not on
  the spikes already there. **Mirror left / right** gives the selected one a twin on the other side, edited with it: on
  for parts you drag in, off for the dragon's own spikes. Parts follow the animation and stay on the skin when you
  reshape the dragon (a thinner tail takes its spikes in with it).
- **The dragon's own tail spikes are parts too**: click one to select it, then move it, size it, lengthen it or
  delete it like a spike you added. Left and right spikes that match are twins. Only spikes: other loose pieces of
  the tail's skin (the Monstrous Nightmare's fin, which three bones bend) stay in the skin.
- **Make your own parts**: **New part** in the shape library, point at the dragon (what the bone under the mouse moves
  lights up: the upper arm lights the whole wing), click, and the part stands on a ball, playing the dragon's
  animations. Name it, choose how much body comes with it and how deep it sits, **Save part**. It's a new shape
  to drag on: a second pair of wings flaps with the first, a second pair of legs walks with the first.
- **Which way a part points** (the selected part's **Points**): **Along the skin** (it stands out of it, as spikes do)
  or **Keeps its angle** (a part you made keeps the angle it had on the dragon: legs hang down wherever you put
  them). Parts you made keep their angle, spikes point along the skin.
- **Moves with the other side** (the selected part's option): a part you cut from a left or right bone moves like the opposite
  side, mirrored. Legs added in front then step with the opposite back legs, a trot.

- **Texture**: the Skin, Pattern and Details colours with the game's own palette, and your own PNG images for the
  Detail, Mask and Normal maps. Copies of the originals are written to the Textures folder to start from, and the
  dragon updates as soon as you save the image in your image editor. **Use default** goes back to the game's own.
  The panel shows what you click: the **body** (all that), a **part** (its **Size**, its own colours, or the body's
  again with **Same as the body**; a mushroom has a **Cap**, **Spots** and **Stem** colour, and **Original colours**)
  or a **decal** (below); off the dragon, nothing. The decals to drag on are on the right. The
  dragon holds still here, as in Shape.
- **Decals**: drag a shape (spot, ring, stripes, star, scales, claws) or your own PNG onto the dragon and it's
  painted on the skin, where it lands. Drag it to move it; **Size** sizes it; **Turn** turns
  it; **Opacity** fades it; it takes the colour you pick (a PNG's white takes it; its transparency is kept).
  **Delete** or **Remove** takes it off.
- **The scene**: the round stone slab from under New Berk's plaza fountain, on grass, under a sky. The slab's shape
  is read from the game's files the first time the studio opens (a few seconds, once).

- **Preview**: every animation of the dragon by category (Idle, Ground, Flight, Actions, Moods), looping. In a
  flight animation the floor fades away and comes back a few metres lower, so the dragon flies over it.
  **Record GIF** makes a GIF of one whole loop of the animation that loops seamlessly (what's between the panels,
  without them), small enough for Discord (under 10 MB), keeps it in `GIFs/` and opens **Share**: the GIF playing and
  **Copy image to clipboard** (then Ctrl+V in Discord shares it). Nothing is copied unless that's clicked.

- **Help**: the **?** button in the top bar lists every mouse move and key.
- **In the game**: each dragon wears the design picked on its Designs tab wherever the game shows it: beside you, in the
  journal's preview and while you ride (the rider sits on the reshaped back, and longer legs keep the feet on the
  ground).
- Saved automatically, per design, as you go.
- Built from the game's own widgets, so it looks like part of the game.
- Works with [ModSettings](https://github.com/owenpalmer/ModSettings) if you have it: Dragon Studio can be switched off
  and on from its Mods tab without restarting. Not required.

## Install

You need the SoDOff School of Dragons client on Windows (or Linux with Wine).

1. **BepInEx 5 (x86)**, if you don't have it yet: download `BepInEx_win_x86_5.4.23.x.zip` from
   [BepInEx's releases](https://github.com/BepInEx/BepInEx/releases) (the **x86** one: the game is 32-bit) and unzip it
   into the game's folder, the one with `DOMain.exe` in it. Start the game once and close it: BepInEx makes its
   folders (`BepInEx/plugins`, `BepInEx/config`).
   On Linux with Wine, also set the `winhttp` DLL override to "native, builtin" (`winecfg` → Libraries), or BepInEx
   won't load.
2. Download **`DragonStudio.dll`** and **`SodUi.dll`** (the UI library it lays out its bar and panels with) from this
   repository's [Releases](../../releases) and put both in `BepInEx/plugins/` in the game's folder. Without SodUi,
   BepInEx skips Dragon Studio (its log says a dependency is missing).
3. Start the game. To check it loaded: `BepInEx/LogOutput.log` (and the game's `Player.log`) has
   `Loading [Dragon Studio 0.3.0]`.

**Uninstall**: delete `BepInEx/plugins/DragonStudio.dll` (and `SodUi.dll`, if no other mod uses it). Your designs stay
in `BepInEx/config/DragonStudio/`.

## Use

1. Have a Baby, Broad Wing or Titan Wing dragon as your active dragon. Open the **journal**, go to **Dragons** (or
   right-click your dragon: **Customize**) and pick the **Designs** tab, the pencil under Glow.
2. Click **New design**, or a design and then **Edit in Studio**. The studio opens with your dragon.
3. Pick a mode in the top bar: **Shape**, **Texture** or **Preview**. The **?** (top right) explains the mouse and
   keys. **Advanced** (folded, at the bottom of the right panel) has the controls list and **Show bones**, which draws
   the bones that aren't controls.
4. **Designs** (top bar) lists all your designs: open another, or start a new one for any dragon (even one you don't
   have).
5. **Back to game** (top right): you're back on your dragon's Designs tab, wearing the design. Click another card
   there to change what it wears, or **Original** for its own look.

The camera: right drag orbits, Shift + right drag (or middle drag) and W A S D pan, the wheel zooms, F focuses on the
selection (nothing selected: the whole dragon). It centres on the space between the panels, not the whole screen.
The arrow in the middle of a panel's inner edge folds the panel away (and brings it back from the screen's edge);
**Tab** hides or shows both. Each mode keeps its own: panels hidden in Texture are still there in Shape.

## Your files

Everything is in `BepInEx/config/DragonStudio/` in the game's folder:

- `designs/`: a folder per design (named for when it was made): `design.json` (its name and dragon), `shape.json`,
  `parts.json` (with each part's own colours), `paint.json` (colours and images), `decals.json` and `picture.png`.
- `worn.txt`: which design each of your dragons wears in the game (by its pet id; the lines per dragon model are from
  before, when every dragon of a model wore the same one, and still count for a dragon without its own line).
  `last.txt`: the design the studio opens.
- Per dragon model, shared by its designs: `DeadlyNadder.part-shapes.json` (the parts you made with New part) and
  `controls/DeadlyNadder.json` (your own controls). That's the Broad Wing's; a Baby's or Titan Wing's are named
  `DeadlyNadder-Baby...`, `DeadlyNadder-Titan...`.
- `deleted/`: designs you deleted (not used; delete the folder to free the space).
- `portraits/`: the dragon browser's pictures (delete them to have them drawn again).
- `GIFs/`: the GIFs you recorded.
- `backdrop/platform.mesh`: the floor's slab, read from the game (delete it to have it read again).
- `Textures/`: your images, and copies of the dragon's original Detail, Mask and Normal maps to paint over.

Copy the folder to keep a backup or to move your designs to another computer. The files from before designs
(`DeadlyNadder.json`, `.parts.json`, `.paint.json`) became a design each, worn, the first time this version ran.

## Limitations

- **Only you see it.** Other players see your dragon as the game made it, and the design isn't saved to your account
  or the server. That's on purpose for now: it can't make dragons look different (or bigger) to anyone else.
- The tools are made and tried on the Broad Wing Deadly Nadder; on other rigs some may not work yet. Short Wing
  (and child) dragons are left alone.
- The journal's dragon page only shows your active dragon, so that's the one whose Designs tab you see; make another
  dragon active to dress it.
- A design is for one model: a dragon that grows up (Broad Wing to Titan Wing) looks as the game made it until you
  pick or make a design for its new model.
- A part you made can't be deleted from the studio yet: save another with the same name to replace it, or remove it
  from `DeadlyNadder.part-shapes.json`.
- PC only (BepInEx doesn't run on the Android client).

## Building from source

With the .NET SDK (6 or later), against your own game folder, and [SodUi](https://github.com/owenpalmer/SodUi) beside
this repository:

```bash
git clone https://github.com/owenpalmer/SodUi ../SodUi
dotnet build -c Release -p:GameDir="C:/Games/School of Dragons" -p:BepInExDir="C:/Games/School of Dragons/BepInEx"
```

The DLLs are `bin/Release/DragonStudio.dll` and `../SodUi/bin/Release/SodUi.dll`. GitHub builds them the same way on
every push (the **Build** workflow, `.github/workflows/build.yml`, against the SoDOff client and BepInEx downloaded from
where players get them), and a version tag puts them on the Releases page. `DEVELOPMENT.md` explains how each piece
works, `PLAN.md` the plan and what's known about the game's dragons.

## License

MIT (see `LICENSE`). School of Dragons and its assets belong to their owners; this repository contains none of them.
