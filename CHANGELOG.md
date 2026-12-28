# Changelog

Each version's section is its release notes on the Releases page.

## 0.3.0

- **Designs tab** on your dragon's page in the journal, under Saddles, Skins and Glow: New design, Original and your
  designs for that dragon; click one and the dragon wears it. **Each dragon wears its own**: two Nadders can look
  different. **Edit in Studio** and **New design** open the studio; **Back to game** comes back to the tab. It replaces
  the journal's Studio button, and picking what's worn in **My Designs**.
- A design worn by a whole model before is still worn by each of those dragons.
- Switching designs no longer stalls the game for a moment.

Install: put **both** `DragonStudio.dll` and `SodUi.dll` (below) into `BepInEx/plugins/`. Details in the README.

## 0.2.0

- **My Designs** (top bar: Designs): every design you made, for any dragon, with its picture; rename, edit, wear in
  game (one per dragon model), duplicate, delete. **New design** picks the dragon in the dragon browser.
- Your old files became a design each, worn, the first time.
- **Texture** shows what you click: the body, a part (its own colours) or a decal; the decals to drag on stay on the
  right.
- The side panels fold away (the arrow on their inner edge, or Tab) when they're in the way, mode by mode.
- **Decals**: shapes or your own PNGs dragged onto the dragon and painted on its skin; moved, sized, turned, faded,
  coloured.
- **Mushrooms**: a new shape to drag onto the dragon, placed, sized and mirrored like a spike, its cap, spots and stem
  coloured in Texture.
- A part's **Size** slider is in Texture too, and parts can be made smaller than before.
- The dragon holds still in Texture, as in Shape.
- **The scene**: New Berk's round stone slab on grass, under a sky, in place of the grey squares.
- **Animations** is now **Preview**; in a flight animation the floor drops a few metres, so the dragon flies over it.
- **Record GIF** (Preview): one loop of the animation as a seamless GIF under Discord's 10 MB, then a **Share** window
  (the Settings window's look) playing it, with **Copy image to clipboard** to paste it in Discord.
- Animations always loop (the Loop switch is gone).
- Decals follow the mouse smoothly (painted on the graphics card); the wheel zooms over them too.

Install: put **both** `DragonStudio.dll` and `SodUi.dll` (below; new since 0.1.0, the studio doesn't load without it)
into `BepInEx/plugins/`. Details in the README.

## 0.1.0

The first release: the studio for the Broad Wing (adult) Deadly Nadder.

- **Shape**: bones longer, shorter, thicker or thinner; controls that resize a region (×0.5 to ×2); mirrored by
  default.
- **Parts**: spikes from the Nadder's own mesh, placed on the skin, moved, lengthened, sized, mirrored.
- **Texture**: Skin, Pattern and Details colours; your own Detail, Mask and Normal images, updated live as you save
  them.
- **Animations**: every animation by category, looped or once.
- A **?** button with every mouse move and key.
- Your Broad Wing Nadders wear the design in the game: beside you, in the journal, while you ride.

**Only you see it**: other players see your dragon as the game made it, and nothing is saved to the server.

Install: BepInEx 5 (x86) in the game's folder, then `DragonStudio.dll` (below) into `BepInEx/plugins/`. Details in
the README.
