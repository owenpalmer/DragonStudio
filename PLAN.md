# DragonStudio: plan

A dragon designer **inside School of Dragons**: paint a dragon's colours and resize its parts, species by species.
This file is the project brief: the decisions taken, the architecture, what's known about the game, and the build
order. Keep it current as things get decided or found.

## Decisions (from the user, 2026-12-10)

- **Fully integrated into SoD** as a BepInEx mod. No standalone app, and **not a web app**.
- **Fast development boot:** a launch option that loads one scene (a dragon, lights, a camera, the editor) instead
  of going through login, the profile screen and the hub.
- **Start basic:** paint colours on the dragon and change the scale of certain parts.
- **Dragon by dragon**, and **the user picks which parts of the mesh make up each part** (head, horns, crest,
  belly, wing membrane, …). Automatic guesses (bone weights, mesh islands) can be a starting point for a selection,
  never the authority.
- **Bones before vertices** (2026-12-10): start with scaling bones, Spore / Tiny Glade style: every bone shown, drag a
  joint's arrows to scale it, the dragon in its default pose while the mouse is on it and back to its idle after a
  click on empty space. Hand-picked vertex parts come after.
- **Controls, not raw bones** (2026-12-10): many bones exist only for the animations (the Nadder's head has 18:
  jaw, tongue, cheeks, nostrils, eyelids, spikes), and scaling them one by one isn't useful. What a player wants is
  "make the head bigger". So the Shape panel can **add a control**: pick a bone (e.g. `Head_Scale`), and it stands
  for everything under it. The bones under it are hidden from the player, and changing the control scales the
  whole branch together (as the first, joint-scale version did). Controls nest and compose: a Head control can hold
  Eye controls (`Eye_L_Scale` / `Eye_R_Scale` are inside `Head_Scale`), and only the bones under no deeper
  control are folded into it. Beyond that, each species gets **region controls** that its bones don't give:
  spine length, eye position, horn length, teeth length / width, nostril size… made from added bones or shape
  keys over chosen vertices.
- **Controls are data, shipped with the mod**, not edits to the model: a per-species file of what to do to which
  bones (by name), so anyone can contribute controls that make a species easier to design, and designs refer to
  controls by name.
- Gameplay idea for later: an **expansion pack** where the player finds a **new species as an egg** and, at
  hatching, customizes what that species looks like.
- Why not Spore as the interface: every feature needed reverse engineering a 2008 binary, and its output (a
  high-poly metaball mesh with free-form anatomy) is the wrong kind of mesh for SoD. That work stays in
  `spore-mods/` (SporeMesh, SkinShaper), paused.

## Architecture

One plugin, three layers.

### 1. Data (small JSON files)

- **Species map** (one per dragon model, made by the user in the editor's authoring mode):
  - the model: bundle and mesh name (e.g. `dwdeadlynadderdo`), plus a fingerprint of the mesh (vertex count,
    a hash of positions) so a changed model is noticed instead of silently mis-mapped;
  - **parts**: name, the vertex numbers the user selected, a pivot, and the bone the pivot follows;
  - **colour regions**: which vertices / texture areas take which colour slot;
  - limits for each slider (how far a part may scale).
- **Controls** (one file per species, in the mod's repo so they can be contributed): for each control its name,
  the bone it acts on (the bones under it, down to the next control, are folded in and hidden), what it changes
  (size of the whole branch, length, radius, or a region's added bone or shape key), its limits, and its mirror
  twin. The bones a species shows are its controls plus any bone no control covers.
- **Design** (one per dragon, the player's choices): scale per part, colour per region. Small enough to store on
  the pet itself (see "Saving designs").
- A **new species** (expansion pack, later) is a species map on an existing dragon's skeleton (so its animations
  work) plus default design, limits, name and egg.

### 2. Core (works on a dragon's mesh, bones and textures; no pet logic)

- **Part scaling**, two ways:
  - parts with their own bones (head, neck, tail, legs, wings): scale the bones. SoD already does this for growth
    stages, see "What the game already has". Animations keep working.
  - parts without their own bones (horns, spikes, crest, frills; many are separate mesh islands): move the part's
    vertices around its pivot in the rest pose into a copy of the mesh, keeping the bone weights, and swap the copy
    into the SkinnedMeshRenderer.
- **Colours**: build the dragon's texture from the user's regions, any number of colours, in place of SoD's
  three-colour tint. A later step can add painting with a brush onto the texture.
- **Authoring tools** for the species map: select vertices by brush on the surface, grow/shrink a selection along
  connected triangles, select a mesh island, select by bone weight; name the part, place its pivot.
- The same core runs in the dev scene and in the real game.

### 3. Hosts

- **Dev boot** (a hidden launch option, never seen by players): let the game start until its config and main
  bundle are ready, then load an empty scene with one dragon loaded from its bundle the game's own way, lights, a
  ground plane, an orbiting camera, the dragon's animations playing, and the editor. Also a `sod` scenario, so
  `sod restart <scenario>` builds, deploys and lands in it. Iterate with `sod reload DragonStudio`.
- **In the game**: a thin adapter between the core and SoD's pets: apply the saved design wherever the game builds
  a dragon (the player's, other players', stables), open the editor from the stables / dragon customization screen
  and, later, at hatching. The Mods tab switch turns it all off.

### Saving designs

- First choice: the pet's key/value **attributes** (`RaisedPetData.Attributes`, stored by the SoDOff server), so a
  design follows the dragon and other players running the mod can see it. Players without the mod see the normal
  dragon. Check the size limit and whether other players' pet data includes attributes.
- Fallback for development: a local file per pet id.

## What the game already has (client-src/Assembly-CSharp)

- **Unity 2021.3.16f1**, Mono, 32-bit; mods target net472 (`Directory.Build.props`); BepInEx 5.4.23.6.
- **Startup** (measured 2026-12-10 on a quiet machine; SodDev's request log `soddev-requests.log` and the dev
  boot's milestones, seconds after the game process starts): 0–4 s Wine and Unity before Unity's clock starts;
  plugins at 8 s; `ProductStartup` loads the config (`DWADragonsMain.xml`) and main bundle (`dwadragonsmain`), then
  waits on LocaleData, fonts, ServerDown, asset versions, the preload bundles (icons, sounds, particles),
  MonetizationData and GameDataConfig; ready (`ProductStartup.pIsReady`) at 13.7 s, when `UiStartup.Update` calls
  `UiStartup.LoadFirstScene` → `RsResourceManager.LoadLevel(LoginDM)` (`GameUtilities.LoadLoginLevel` is only the
  logout path). Then login, the profile screen and the player's data, the hub (`HubSchoolDO`): about 37 s from the
  launch command to the settled hub with a remembered login (the "50 s" noted earlier was a slower day). The client
  has only two built-in scenes (startup and `Transition`); everything else comes from bundles served by the local
  asset server (:5001, from `server/api/assets/DWADragonsUnity/WIN/3.31.0/Mid/`). A busy machine doubles all of
  it.
- **Dev boot** (step 1, done): takes over at `LoadFirstScene`; the Nadder animates 15 s after the process starts
  (17 s after `play-dev.sh`), 1.3 s of it the dev scene's own loading. Details in DEVELOPMENT.md.
- **Making a dragon outside the game levels** (how the dev scene does it): the store's 3D preview recipe
  (`KAUIStoreChoose3D.CreatePet` / `SetPet`): `RaisedPetData.CreateCustomizedPetData(type, stage, the stage's
  `_PetResList[0]._Prefab`, …)` plus `SanctuaryManager.CreatePet(data, pos, rot, msgObj, animSet)`, which uses
  `SanctuaryPetItemData` (prefab bundle + `RS_SHARED/DW<Species>Anim<Set>`), then `SanctuaryPet.Init`. Pet types
  (`SanctuaryData`) come from `RS_DATA/PfSanctuaryDataDO.unity3d`, asset `PfSanctuaryDataDO` (the code default
  `PfSanctuaryData` isn't on the server; scenes set the DO one). `SanctuaryPetItemData.OnAllDownloaded` needs
  `SanctuaryManager.pInstance` (hub levels only), hence `StudioPetItemData`. The adult Nadder is
  `RS_SHARED/DWDeadlyNadderDO.unity3d/PfDWDeadlyNadder`: `DeadlyNadderMesh` (3298 vertices, readable, 48 bones of
  which 47 carry weight; `AvatarConstraint_J` is the rider's mount point) plus an empty `Saddle` renderer (no mesh
  until a saddle accessory fills it). The prefab's own transforms are the rig's bind pose (wings spread, tail
  straight, jaw open, tongue out): the editor's default pose.
  Its skinned mesh's bounds are fixed at about 14 m (sized for every animation); frame on the bones instead.
- **Animations**: the legacy `Animation` component. Sets Basic (store), Player (your pet in most levels), Full
  (41 clips: idles `IdleStand` 14.6 s, `IdleSit` (the species' `_AnimNameIdle`), `IdleHappy`, `IdleSad`,
  `IdleSleep`; Walk, Run, Swim, the flight set, Attack, Bite, Celebrate, Hatch, Lab* and more).
  `SanctuaryPet.ApplyAnimation` puts the flight clips on layer 1, so switching clips needs `PlayMode.StopAll`.
- **Species**: `SanctuaryPetTypeInfo` (type id, growth states, `_AgeData`, `_CustomSkinData`, accessories,
  `_PetTextureRes`, egg asset).
- **Growth stages use bone scales, not separate models**: `PetAgeData._BoneInfo` is a list of
  `PetAgeBoneData {_BoneName, _Scale}`, applied by `SanctuaryPet.SetAge` (`ChCharacter.SetBoneScale0`: sets
  `localScale` once) when the age is set. The Nadder has one model bundle (`dwdeadlynadderdo`), plus animation
  bundles (`…animbasic`, `…animfull`, `…animplayer`), a saddle and skins (`dwdragonsskinsdeadlynadderdo`).
  The skeleton has **dedicated scale bones that the animations don't key**, and those are what the stages scale:
  `Main_Root` (whole dragon: baby 1.4, child 1.6, teen and adult 4.68, titan 5.15), `…/Neck_J/Head_Scale` (parent
  of `Head_J`: the head with eyes, horns and crest; baby 1.3), `Head_J/Eye_L_Scale`, `Eye_R_Scale` (baby 1.7),
  `Shoulders_J/Wing_Scale` (both wings together; baby 0.45). The ordinary joints *are* keyed for scale: a scale set
  on `Head_J`, `Neck_J`, `Tail02_J` or `Hips_J` is back to 1 within a frame (IdleStand, FlyForward), while
  `Head_Scale` keeps it. So part scaling can use the scale bones directly where they exist (combining with the
  age's value), and anything else (neck, tail, legs, one wing) needs reapplying after the animation every frame
  (LateUpdate) or the mesh route.
- **Colours**: `RaisedPetData.Colors` (three: primary, secondary, tertiary). `SanctuaryPet._ColorMasks` are the
  masks; the game composes the dragon's texture on the CPU (`GrBitmap`, around line 1258) and sets it on the
  material's `_Skin` (or main texture). `UiDragonCustomization` is the game's own colour/skin screen.
- **Skins**: a `RaisedPetAccessory` of type `Materials` with `Geometry` (can swap the mesh) and `Texture`.
- **Pet data**: `RaisedPetData` (`RaisedPetID`, `PetTypeID`, `GrowthState`, `Gender`, `Accessories`,
  `Attributes` (key/value), `Colors`, `Skills`).

## Reusable from elsewhere in the workspace

- `client-mods/DragonCreator/` (browser research preview, not the product): `tools/extract.py` reads a pet bundle
  into glTF (skinned mesh, skeleton, bind poses; Unity is left-handed); `preview/parts.js` has the part logic
  (bones to parts by nearest listed ancestor, mesh islands for spikes/teeth/horns/eyelids, eyes as their own
  submesh). Port the ideas, not the code.
- `client-mods/SodDev/`: `sod` (eval, tree, shot, reload, restart, scenarios). `client-mods/ModSettings/`: the Mods
  tab; `PROTOTYPE.md` there has every NGUI/KAUI gotcha.
- `spore-mods/SkinShaper/`: cross-section templates (squareness, keel), if body reshaping comes back later.

## Build order

1. **Dev boot** (done 2026-12-10): `-dragonstudio`, the one-dragon scene (Nadder), orbit camera, animations
   playing; scenario `dragon-studio`; 15 s from process start to the animating Nadder.
2. **Bone shaping** (2026-12-10, `BoneEditor.cs`): every bone (joint to child joint, or a stub) drawn, default pose on
   hover, drag along a bone for its length, scroll for its radius, the skin shaped through per-bone bind poses (shared
   joints' skin split between their bones), left and right mirrored (M toggles), the ground moving to meet the feet,
   saved per species. Next: decide limits and which bones a player sees.
2b. **Editor UI** (2026-12-10, `StudioUi.cs`, `Painter.cs`): a sidebar of the game's own widgets with Shape / Paint /
   Play modes (shown as Shape / Texture / Animations since 2026-12-11): the selected bone; Paint as a scrolling panel of collapsible sections (the game's colour picker for the
   three tints; Detail, Mask and Normal each replaced by an image file picked in the system's chooser, reloaded when
   the file changes, or back to the default; copies of the defaults written to the Textures folder); the clips by category with loop or play once.
   Bone length / radius sliders: since 2f.
2c. **Controls** (2026-12-10, `BoneEditor.cs`, `controls/`): in Shape, Add / Remove control on the selected bone,
   rename in the sidebar, mirror pairs; a control's bones are folded into it and drawn in its colour, and its size
   scales the branch about its pivot on top of the animation; nested controls multiply; a double-click goes inside a
   control to edit its own bones (the user: the defaults will get better, but the bones under a control stay editable
   this way), Esc or a double-click off them comes back out. Default sets ship in the DLL from `controls/<Species>.json`;
   edits go to a working copy in config; sizes in the design file. The Nadder's first set: head, eyes, wings.
   Then (same day): a control is drawn as one bone of its own (its branch's bones hidden, the point being a cleaner
   view); the Shape page became sections like Paint's (Selected, Controls, View), the Controls section listing every
   control (tick: on / off; click: select; the player's own can be deleted, the mod's only turned off).
   Next: the set the user picks, limits per control.
2d. **Region controls**: spine length, eye position, horn length, teeth, nostrils, as added bones (weights over
   vertices the user selects, see 3) or shape keys. Species by species.
2e. **Parts** (started 2026-12-10, `Parts.cs`): Shape's second tab, for things added on (eventually tails, legs,
   wings, spikes). First: a cube, dragged from the sidebar onto the dragon, sitting on the skin along its normal,
   attached to the bone under it; move, size, remove; saved per species. Mirrored twins, and a spike cut from the
   dragon's own mesh (its tail spikes are separate pieces in the skin), and handles on the selected part: four base
   arrows to move it, a tip arrow for its length (same day). 2026-12-11: **parts cut at a bone** (`BonePart.cs`):
   the skin a bone and its children move, with a copy of that skeleton playing the dragon's animations (first: a
   Nadder wing, flapping in step with the real ones), in the dragon's own material, the left / right cut by side.
   Made without code: Parts tab > **Add new part** (`PartMaker.cs`): point at the dragon (what the bone under the
   mouse moves lights up), click, see it on a clay ball with its twin, animating; name, how much body comes with it,
   how deep it sits; Save part makes a tile to drag on. Then (same day) **Keeps its angle** / **Points along the
   skin** per part (Selected part): bone parts keep the angle they had on the dragon by default, so legs added to
   the chest hang down (a four-legged Nadder). And **Moves with the other side** per part: a part takes the
   opposite side's motion, mirrored, so front legs trot with the back ones. And **the dragon's own tail spikes as
   parts** (`SkinParts.cs`): the 53 loose spikes in the tail's skin taken out of it and put back as parts where they
   were (following their bones' blend while there), so they're moved, sized and removed like added ones. Next: a way
   to bring removed spikes back, other loose pieces (the head's and back's spikes, teeth), saving one as a shape,
   the user's ideas for a cleaner fit at the cut, deleting a saved shape, rotating about the normal, other species.
2f. **One Shape mode** (2026-12-11, `StudioUi.cs`, `BoneEditor.cs`, `Parts.cs`, `PartGizmo.cs`): from the user's notes
   on ChatGPT's mockups and the wireframe they picked (`docs/mockups/studio-layout.html`). Bones, controls and parts
   in one mode, Spore-like (no Bones / Parts tabs); only those objects are clickable (not the skin), one selection,
   handles only on it, and standard handles for everything: an arrow at the end (length), a ring (thickness), a ball
   (size), four arrows (move). The left panel edits the selection (sliders for its values, its options, rarer
   actions under More: making and deleting controls is low priority); the right panel has the shape library and the
   controls list (folded); a top bar has the title, modes, Show bones, ? and Back to game; a hint line along the
   bottom. After the user tried it (same day): controls got all three handles on each of their kites (length and
   thickness on top of their bones', size), parts move only by their arrows, handles light up when the mouse is near,
   the ball drags along its object's axis, parts cut at a bone lengthen along their own skeleton, and parts are placed
   on the body only (not on the Nadder's own spikes, which made them jitter). Next: the studio's own backdrop (an
   environment, like Spore's), the library's look, a part's thickness.
3. **Authoring mode**: show the mesh, select vertices (brush, grow, island, by bone), name parts, set pivots; save
   the Nadder's species map. The user does the selecting. Then part scaling by those parts (sliders or handles),
   bones or mesh as above, animations still playing.
4. **Colour regions**: regions with chosen colours, replacing the three-colour tint.
5. **In the game**: apply designs where the game builds dragons; save to the pet; open the editor from the stables.
   Started 2026-12-10: the Broad Wing Nadder only (the user's account got one, "Nadder", made the game's own way, as
   a dragon ticket does); a **Studio** button on the dragon customization screen opens the studio over the game (a
   second scene, the game hidden and restored), Back to game closes it (`GameSession.cs`). 2026-12-11: the species'
   design (shape, paint, parts) on the player's own Broad Wing Nadders wherever the game shows them, from the files,
   local only (`GameLooks.cs`); ridden too (lifted to keep longer legs' feet on the ground, the rider re-seated).
   2026-12-11, the MVP: parts picked by their mesh, the wheel sizing only the selected part, the modes named Shape /
   Texture / Animations, a **?** help window instead of the help line, Windows' own file chooser, and a README for
   players; the repo readied for publishing (private for now). Next: per-dragon designs saved to the pet, other
   players, the stables.
6. More species, one at a time. Later: brush painting, hatching flow, expansion-pack species.

## Roadmap (from the user, 2026-12-11)

In progress (after the SodUi rebuild of the panels):
- **Shape holds still**: no animation in Shape mode (editing a moving dragon was too hard); Texture and Animations
  still animate.
- **Pick by the skin again**: hovering the dragon lights the skin of the control (or bone) under the mouse; a click
  selects it. Control kites aren't drawn; the selection's handles stay as they are.
- **Editing a control's bones**: only that control's bones can be picked (no parts, no other controls), and
  everything the control doesn't move is greyed out.
- **Advanced section** (Shape panel, folded): Show bones (the bones that aren't controls) and the controls list.
- **Camera**: right drag orbits, Shift + right drag (or middle) and W A S D pan; the left button is only for
  selecting and handles.

Done since (2026-12-11):
1. **Controls you build bone by bone** (below, as first asked): built, then made simpler on the user's word. A
   control's bones share one way per value (three dropdowns), and different ways for different bones come from
   controls inside it: the foot as its own control (thickness: scales), picked as part of the leg. The maker panel is
   just name, sliders (trying it out, put back on Done), dropdowns, Cancel / Done. DEVELOPMENT.md has the model.
2. **Parts stay on the skin**: each part is pinned to a spot on the skin and put back there every frame, as the skin
   is drawn (reshaped, posed); a thinner tail takes its spikes in with it. DEVELOPMENT.md, Parts: On the skin.

Next:
1. ~~**Controls you build bone by bone.**~~ Today a control takes its bone's whole branch, so a control at the base of
   the tail swallows one made on its last two bones (they nest, and a double-click is needed to reach the inner one).
   Instead a control lists its bones: a driver bone, and the bones it acts on (usually its children). Two tail
   controls can then sit side by side.
   - **How each bone follows**, separately for the control's length, size and thickness, one of:
     **on its own** (the bone does it in its own frame, as thickness does today), **scales** (the bone grows evenly
     by the factor), **with the driver** (the bone moves as part of one rigid piece in the driver's frame). Examples:
     a leg control's thickness thickens the thigh, knee and ankle each on their own, but scales the toes and the ball
     of the foot (thicker legs, bigger feet). A head control's length and thickness act with the driver, so the head
     stretches as one shape (today every head bone stretches on its own and the head looks wrong; size already works).
   - **Making one**: an "Add new control" button turns the left panel into the control maker. Step 1: click the
     driver bone, then Next. Step 2: click the bones it acts on; each joins the list. Three sections (Length, Size,
     Thickness) list every bone with a selector for how it follows. At the top, in its own section, a **preview**:
     sliders for the control's length, size and thickness to try it out on the dragon while choosing.
2. ~~**Parts stay on the skin.**~~ When the skin under a part changes (a thinner tail), the part sits back on the new
   surface. Today the tail's spikes float off a thinner tail.
3. **Texture: Body and Parts tabs.** Body is today's page; Parts: click a part on the dragon, change its hue.
4. **Decals**: parts for the texture. A marker dragged onto the dragon that places an image on the skin (scars,
   paint, patterns, textures), with move, rotate and scale handles and its own hue. First, look at what SoD resource
   packs and resource-pack plugins already do.
5. **A backdrop**: the studio's own background, with the round stone platform from the game (the paved circle around
   a post), the dragon standing in its middle. `client-mods/MapModels` has the game's map pieces as glTF to find it.

## Open questions

- Editor UI: the game's own widgets (KAUI/NGUI copies, as the Mods tab does) vs Unity UI built in code.
- Size limit of a pet attribute value, and whether other players' pets arrive with attributes.
- Answered: animations key the ordinary joints' scale but not the `*_Scale` bones (see "Growth stages"). The dev
  scene gets its dragon from a stand-in `RaisedPetData` and the game's own pet code (see "Making a dragon").
- The dev boot could get to the scene faster by starting the dragon's bundles while `ProductStartup` still waits
  (saves about 1 s) or by not waiting for what the scene doesn't use (preloads, MonetizationData, GameDataConfig:
  1–2 s). Not worth it yet.
