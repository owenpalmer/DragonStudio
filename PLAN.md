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
- **Startup** (from SodDev's request log, `client-dev/School of Dragons/BepInEx/soddev-requests.log`, seconds
  after launch): 0–7 s Wine, Unity and BepInEx; 7–13 s `ProductStartup` loads the config
  (`DWADragonsMain.xml`) and main bundle (`dwadragonsmain`), then waits on LocaleData, fonts, ServerDown,
  MonetizationData and GameDataConfig (`ProductStartup.pIsReady`); 14–24 s login (`LoginDM`, via
  `GameUtilities.LoadLoginLevel`); 24–41 s profile screen and the player's data (pets, inventory, missions);
  42–~50 s the hub (`HubSchoolDO`). The client has only two built-in scenes; everything else comes from bundles
  served by the local asset server (:5001, from `server/api/assets/DWADragonsUnity/WIN/3.31.0/Mid/`).
  The dev boot should take over where login would start: about 15 s instead of 50.
- **Species**: `SanctuaryPetTypeInfo` (type id, growth states, `_AgeData`, `_CustomSkinData`, accessories,
  `_PetTextureRes`, egg asset).
- **Growth stages use bone scales, not separate models**: `PetAgeData._BoneInfo` is a list of
  `PetAgeBoneData {_BoneName, _Scale}`, applied by `SanctuaryPet` (`SetBoneScale0`, around line 1215) when the age
  is set. The Nadder has one model bundle (`dwdeadlynadderdo`), plus animation bundles (`…animbasic`, `…animfull`,
  `…animplayer`), a saddle and skins (`dwdragonsskinsdeadlynadderdo`). Bone-based part scaling has to combine with
  these age scales, not overwrite them.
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

1. **Dev boot**: the launch option and the one-dragon scene (Nadder), orbit camera, animations playing; a
   scenario for it; measure the time to the scene.
2. **Authoring mode**: show the mesh, select vertices (brush, grow, island, by bone), name parts, set pivots; save
   the Nadder's species map. The user does the selecting.
3. **Part scaling**: sliders per part, bones or mesh as above, animations still playing.
4. **Colour regions**: regions with chosen colours, replacing the three-colour tint.
5. **In the game**: apply designs where the game builds dragons; save to the pet; open the editor from the stables.
6. More species, one at a time. Later: brush painting, hatching flow, expansion-pack species.

## Open questions

- Editor UI: the game's own widgets (KAUI/NGUI copies, as the Mods tab does) vs Unity UI built in code.
- Do animations key bone scale? If they do, bone scaling has to be reapplied after the animator (LateUpdate).
- Size limit of a pet attribute value, and whether other players' pets arrive with attributes.
- How the dev scene gets a dragon without a logged-in player: instantiate the bundle's prefab and drive its
  animator directly, or build a stand-in `RaisedPetData`.
