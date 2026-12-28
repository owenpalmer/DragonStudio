# Dragon Studio: how it works

The developer's notes: how each piece works, what was measured, and the game's quirks found on the way. What the mod
does for players, and how to install it, is in `README.md`; the decisions, what's known about the game's dragons and
the build order are in `PLAN.md`.

Status: **development boot**, **bone scaling**, **parts**, **paint** (colours; Detail, Mask and Normal images) and
**animations**, in the dev scene behind panels made of the game's own widgets. The studio also opens from inside
the game (the **Designs** tab on the dragon customization screen, see below), and each of your dragons wears the
design picked there.

## In the game (`DesignsTab.cs`, `GameSession.cs`, `GameLooks.cs`)

- **The Designs tab** (`DesignsTab.cs`; the user's direction 2026-12-16, mockup `docs/mockups/designs-tab.html`): the
  dragon customization screen (the journal's dragon page, `UiDragonCustomization`, `PfUiDragonCustomization`; it's
  always on the active dragon: `pPetData = SanctuaryManager.pCurPetInstance.pData`) gets a fourth tab under Saddles,
  Skins and Glow. The game's way of adding a tab: `DuplicateWidget("CatTemplateBtn")` into the category menu
  (`_MenuList[0]`), icon by `SetTexture` (a pencil and spark drawn in code), tooltip `_TooltipInfo._Text`; added by a
  postfix on the window's `Update` once the game's own tabs are in, shown for a dragon `GameSession.IsStudioDragon`
  takes (not during first-time naming). The game marks the picked tab by disabling it: any click `OnClick` doesn't
  know ends in a loop over the category menu doing `SetDisabled(item.name == clicked.name)`, so the tab's own click
  goes through the game's code (marked like the others) and a postfix shows ours, while the cards' and Edit's clicks
  are taken in a prefix that returns false (through the game, they'd un-mark the tab). The window's widgets' clicks
  reach `KAUI.OnClick` only (the UI camera hands them to the window, `KAUICamera.NotifyEvent`), never `OnClick` on the
  widget; and a widget that `GetVisibility()` calls hidden gets none (copies of the hidden `Template` must
  `SetVisibility(true)`).
  - **Showing it**: the current tab's `OnSelected(false)` (hides its panel: the colour picker, the glow's), the item
    menu (`mMenu`, `KAUISelectDragonMenu`, protected) switched off, the glow off as leaving the Glow tab does; kept so
    every frame while it's up. `ChangeCategory` isn't used: an unknown category maps to 0 and loads the store. Another
    tab's click switches the item menu back on in the prefix, and the game's `SelectTab` shows that tab's panel.
  - **The grid**: a soft-clipped `UIPanel` (depth: the window's + 1) with a vertical `UIScrollView` over the item
    menu's backing (`BkgMenu/BkgItemMenu`, 416 x 356 around (202, 92) in Anchor-Center), three cards a row at 126 x
    116. Cards are copies of the item menu's `Template` (`TemplateBkg` frame and backing, `CellBkg`, `Background` the
    picture, `AddIcon` the "+" for New), a caption strip and a name label; the worn one's frame gold and a check
    drawn in code. Pictures: the design's `picture.png`; Original: the dragon browser's saved portrait
    (`ModelStage.SavedPortrait`, never drawn here: there's no stage). Rebuilt when the dragon, `Designs.Version` or
    the worn design changes.
  - **Labels** are made fresh (`UILabel` in Stats' label's bitmap font), not copied: a copy of Stats' label is
    anchored to its button and NGUI resets its width when it starts, whatever's set.
  - **The panel below**: copies of the colour picker's `BkgInfoTooltip` and `BkgBasePreviewBuy` at (203, -202), the
    worn design's name, dragon, edit time, `paint.json`'s three colours, and **Edit in Studio** (a copy of Stats,
    76 wider).
  - **New design**: wearing nothing, a design from the original look; otherwise a `KAUIGenericDB` (Yes: Original,
    No: Copy, its X: cancel; `OnMessageReceived`). Either way the dragon wears it and the studio opens on it.
  - **Back to game** ends in `DesignsTab.ReturnTo(pet, level)` (the pet id rides in `GameSession`'s state, index 9):
    once the level is in (not loading, the avatar and the active dragon there) and 1.5 s more, if the active dragon
    is that one, `JournalLoader.Load("EquipBtn", "CustomiseDragon", true, null)` (as the dragon's right-click
    Customize does) and the tab opens itself on the next `Update`. Given up after 120 s.
  - A hot reload (and the Mods-tab switch) takes the old build's tab and grid away first (`DesignsTab.RemoveAll`),
    giving the item menu back. The old Studio button is removed too (`GameSession.RemoveButtons`), from builds before.
- **Over the game** (`GameSession.cs`): the tab opens the same studio as the dev boot (scene `DragonStudio`, its
  stage still 5000 below the origin) **in place of the level** (the user's call: nothing of the level should run behind
  the studio). Freezing the level in place was tried first: deactivating its roots saved about half a core but lost
  its ambient sounds on the way back and destroyed the dragon's `AvatarFollower`, so the level goes the game's way
  instead. Opening: where the player stands is kept (the last position on the ground, or swimming; none when flying),
  `SnChannel.KillAll()`, `AvAvatar.SetActive(false)`, the studio's scene is made and made active, then every other
  scene is unloaded and, once they're gone, the level's bundle is released and unused assets freed (what the game's
  own transition does, `RsResourceManager.ProcessTransitionLevel`). Measured over the hub: 147% → 83% of a core, 198
  → 126 MB allocated. The game's current dragon goes with the level's scene (the studio's dragon is its own copy).
  The game's managers stay (DontDestroyOnLoad): any camera or light of theirs is off (checked every frame) along with
  their `UICamera`s, and the game's UI camera (`PfKAUIManager`, which the studio UI shares) draws and sends clicks to
  only the studio UI's own layer (`StudioUi.Layer`, 20, unused by the game); the system cursor is shown. The studio's
  dragon is made kinematic. **Back to game** (top right) closes it at the start of the next frame: the studio's
  objects go, what was switched off comes back on, and `RsResourceManager.LoadLevel` loads the level again (its
  loading screen replaces the studio's scene, the dragon is made again, the MMO room joined), with
  `AvAvatar.pStartLocation = pSpawnAtSetPosition` and the kept position, as the avatar customization does it. The
  journal the studio was opened from goes with the level; tested from the Designs tab: back on the same spot, the
  avatar idle, the journal on the tab again, no window left holding input. What was changed is kept in AppDomain data (Unity objects and plain
  values), so a build hot-reloaded while the studio is open can still close it.
- The studio edits the design picked on the tab (the same files as the dev boot); the dragon it was opened from wears
  it.
- **The design on the dragons in the game** (`GameLooks.cs`): every one of the player's own Broad Wing Nadders the
  game shows (the one beside you, the customization screen's own preview copy, the HUD portrait's) wears the design
  picked for it (`Designs.WornFor`): shape (control sizes, bone lengths and radii), paint (colours, replaced maps) and parts.
  Each gets a `GameLook`: the studio's own `BoneEditor` (inactive: no default pose, no mouse, nothing drawn),
  `Painter` and `Parts`, built on the game's pet once it has loaded. Other players' dragons, other species and stages,
  and the studio's own dragon are left alone. Not saved to the pet or the server: it's local, from the files.
  - When: after the animation, every frame. A pet whose component runs gets it in a postfix on its own `LateUpdate`
    (after the bones the pet moves itself, e.g. `Main_Root` while ridden); the journal turns the preview's component
    off, so pets whose component is off get it from the plugin's late update, which also finds new pets twice a second.
    The plugin's late-update hook is a dispatcher (`Hooks.LateUpdate`): the studio's per-frame work while it's open,
    then the game looks.
  - Feet: longer legs would push the feet into the ground, so `Main_Root` goes up by the studio's ground shift, ridden
    or not (ridden, the pet sets `Main_Root` itself every frame before this runs); not while flying (no ground). With
    legs ×1.37 / ×1.34 that's 0.8 up, and the toes stay just above the ground.
  - Riders: the pet seats its rider (the avatar's root bone on its `AvatarConstraint_J` saddle bone) and pillion rider
    in its own `LateUpdate`, before the design and the lift move the saddle; the look seats them again afterwards, the
    same way (`Reseat`), so a reshaped dragon carries its rider on its back.
  - Colours: the paint wins over the game's colour picker. Around `SanctuaryPet.UpdateShaders` (how the game sets a
    dragon's colours) the paint steps aside (the dragon's own colours go back on, so a dragon without saved colours,
    which reads them from its materials and saves them, reads and saves its own) and comes back, taking the game's new
    colours as the dragon's own. The dragon's saved colours never change.
  - Off again: opening the studio stops the looks; closing it, a hot reload and switching the mod off take every look
    off (`RefreshAll`: the dragon's own mesh, bones, `Main_Root` and colours back) and they're made again from the files
    as saved, on a later frame (a look's parts are destroyed only at the end of the frame). The looks are kept in
    AppDomain data as `IDisposable`s, so a hot-reloaded build takes an earlier build's off.
  - The shaping collects only the rig's own bones (the prefab's, loaded from the pet's `Geometry` bundle path): things
    hung on bones (effects, parts) come and go and would leave destroyed transforms behind.

## Dev boot

A hidden launch option, `-dragonstudio` on the game's command line: the game starts as usual until its config, main
bundle and startup data are ready (`ProductStartup.pIsReady`), and then, instead of the login screen, opens an empty
scene with the adult Deadly Nadder (animation set Full, 41 clips, standing idle), three lights, a 1 m checker ground
and an orbiting camera. The camera's centre is the middle of the view the UI leaves free, between the panels and below
the top bar (`PlaceCamera`: an off-centre projection, `m[0,2]` and `m[1,2]` = minus that middle in -1..1, from
`StudioUi.ViewLeft` / `ViewRight` / `ViewTop`, so the pivot stays there as you orbit and zoom; picking and gizmos use
the same camera, so they follow). F frames the selection (a part, a bone or a control) with a little round it, else
the whole dragon; framing fits the free height and width (`Fit`). Kept cheap for a slow, hot laptop: no shadows, no HDR or MSAA, one per-pixel light (fill and rim
are per vertex) and a plain diffuse ground (the key light's soft shadows and HDR alone halved the frame rate); no
physics steps (each cost 3 to 8 ms under Wine, and long frames ran more of them to catch up: 50 to 70 ms frames; NGUI's
raycasts still work, transforms are synced before each query); 30 frames a second (at 60 the laptop's firmware
dropped every core to 200 MHz for seconds at a time, about every 12 s). The UI makes its strings only when they
change, and the hover test bakes the skin only near the bones, and only again when its bones have moved or the design
has changed (Shape holds still, so pointing about costs only the ray tests: 0.4 ms). Without the flag the plugin patches nothing for it and the game starts normally.

```bash
. /mnt/shared/SoDOff/env.sh
sod restart dragon-studio        # build, deploy, relaunch with -dragonstudio, wait for the Nadder
sod reload DragonStudio          # hot-swap a new build: the scene is rebuilt with the new code (about a second)
cd /mnt/shared/SoDOff && ./play-dev.sh -dragonstudio      # the same boot by hand
```

Shape mode is one mode for bones, controls and parts (Spore-like: no switching between them). Only those objects are
clickable, never the skin; one thing is selected at a time (the bone editor's bone or control, or a part: picking one
lets go of the other, `BoneEditor.Selected` / `Parts.Select`), and only the selection has handles. The handles are
the same for everything: an arrow at the end (length: bones, controls, parts), a ring (thickness: bones and
controls), a ball (size: controls and parts), four arrows (move: parts; a part moves only by them). A handle turns
gold while the mouse is near it (that's when it can be dragged). The ball and the length arrow are dragged along their
object's own axis on screen (a bone's, a control's kite, a part's base to tip), not up and down. Under the mouse, in order: a drag in progress, the selection's handles,
a part, a bone or control (`DevScene`: the editor runs first and sees last frame's `Parts.HasMouse` as
`ObjectsBlocked`; parts run after it and see this frame's `Editor.OwnsMouse`).

| Input (Shape mode) | |
|---|---|
| (always) | the dragon holds its default pose (the rig's bind pose: wings spread, jaw open); no animation in Shape |
| point at the dragon | the skin of the control holding the bone under the mouse lights up, a part under the mouse too (pale; the selection's skin is gold); a bone no control holds is neither lit nor picked (the user: only controls light up) |
| point at a bone drawn by Show bones | it lights up (a bone not in a control: only reachable this way) |
| click | select it: the left panel shows it, its handles appear (a drag does nothing) |
| click empty space (not the skin) | nothing selected |
| the selected bone's end arrow | its length: the tip follows the mouse along the bone; what hangs off it keeps its size |
| the selected bone's ring (or inside it) | its thickness: away from the bone on the side it was pressed is thicker |
| the selected control: on each of its kites, end arrow / ring / ball | its length / thickness (each of its bones', on top of their own) / its size (out along the kite: bigger, ×2 per 120 px; the whole branch scales about its pivot) |
| the selected part: arrows / tip arrow / ball | move / length / size (out along its axis: bigger) |
| wheel on the selection | a bone's thickness, a control's or part's size (6% a notch); elsewhere it zooms |
| double-click a control | inside it: only its own bones (and the controls inside it) can be picked, parts neither picked nor dragged in, and the rest of the skin and the parts it doesn't carry greyed out |
| Esc | up a level: a part let go; inside a control, back out with it selected; at the top, nothing selected |
| double-click off the bones | back out one level (the control you were in stays selected) |
| R / Ctrl+R | reset the selected bone or control / everything |
| M | the selected part's mirroring, else the bones' and controls' (on at start) |
| Delete | remove the selected part |

| Input (every mode) | |
|---|---|
| right drag | orbit (the left button is only for selecting and handles) |
| Shift + right drag, middle drag, W A S D | pan |
| wheel off the selection / F | zoom / focus on the selection (none: the dragon) |
| Space / Backspace | next / previous animation (the clip name goes to the BepInEx log) |

The mouse over the UI never reaches the dragon or the camera (nor does a press that started there).

## The UI (`StudioUi.cs`)

Laid out from `docs/mockups/studio-layout.html` (the wireframe the user picked, 2026-12-11). A **top bar** the width of
the screen: the title and species on the left; the modes (**Shape**, **Texture**, **Animations**; `StudioMode.Shape`,
`Paint`, `Play` in the code) in the middle, as in Spore's editors, the current one gold; the **?** and,
over the game, **Back to game** on the right. SodUi (`client-mods/SodUi`, a plugin of its own and a dependency) lays
it out from one description (`BuildTopBar`): the Settings window's base and frame across the screen, each group
fitted inside the frame by what its widgets visibly draw, nothing placed by hand. Its root is its own
(`Ui.Root(StudioUi.BarName)`, in the studio's scene, on the studio's layer, panel depth 30: over the panels, under the
help window); `Teardown` hides it. F12 shows SodUi's dev tools over it (outlines, what's under the mouse, the report;
`Ui.DevToolsHaveMouse` keeps the camera off the panel). Under it, on the left, the mode's page: the panel itself is
SodUi's too (`BuildLeft`: `Ui.Panel` at `Edge.Left`, flush against the screen's side and meeting the bar's edge, the
user's call), and so is Shape mode's selection (the name box, the factor rows, the toggles and buttons for a bone, a
control or a part, bound to the values `RefreshSelection` keeps: texts only when they change, so no garbage every
frame). On the right, in Shape mode only, SodUi again (`BuildRight`: `Ui.Panel` at `Edge.Right` around a `Ui.Scroll`):
the shape library (a `Ui.Section` of `Ui.Tile`s in an `Ui.Each` of three columns, made again when `DevScene.Parts` is
another object, i.e. a part was saved) and **Advanced** (a closed section: the Show bones toggle and the controls
list, a row per control, made again when
`ControlsVersion` changes: `Ui.Tick`, `Ui.ListRow` lit while selected, `Ui.CloseButton` for the player's own; each row
acts only on the controls it was made for). The Texture and Animations pages and the part maker are still placed by
hand, in the old root (panel depth 20, drawn over SodUi's panel at depth 10), in the same place; along the bottom of the view, a line of hints for what's selected (the inset sprite, no collider: the
dragon under it stays clickable). Everything is a copy of the game's own widgets
from two windows' prefabs that load in the dev scene without a login: the Settings window (`PfUiOptionsDO`: its dark
base, metal frame and inset, tabs, toggle rows with ticks, brown buttons, labels) and the dragon customisation window
(`PfUiDragonCustomizationDO`: the colour palette and its marker, the Skin / Pattern / Details buttons, the red Reset,
item cells and their highlight). The windows' scripts don't come along (they want a logged-in player's dragon):
clicks arrive through NGUI's `UIEventListener` and are handled in the next LateUpdate, once the game's widgets have
settled their own state.

**Help**: the **?** on the top bar (SodUi's `HelpButton`: the journal's help button, lit on hover, pressed on press)
opens a window over everything
(its own panel, depth 40): the Settings window's base, frame and inset, the hotkeys popup's close button, and in two
columns what each mouse move and key does (Camera, Shape: selecting, Shape: the handles; Shape: adding parts,
Texture, Animations, Saving), the action in white, what it does in the panels' faint text, section titles in gold. ✕,
**?** again or Esc closes it; while it's open the studio's own keys are off (Esc only closes it).

- **Shape**, the left panel: what's selected. A box naming it (a bone: "Neck_J > Head_J", "a bone of Head" or "in no
  control"; a control: its name in a text field to type over, the customisation window's dragon name box without its
  window's script, and how many bones it holds; a part: its shape and the bone it's on; "and the other side" / "and
  its twin"), then its values as sliders (the Audio settings' Music slider, on a log scale, the factor beside it:
  bone and control Length and Thickness ×0.25 to ×4, control Size within its limits, part Size ×0.1 to ×5 and Length
  ×0.2 to ×6;
  set while dragging, saved when the button comes up; set from the selection every frame otherwise), its options and
  actions, rarer ones under **More**:
  - bone: Mirror left / right (the bone editor's, for bones and controls), Reset; More: **Make this bone a control**;
  - control: Mirror left / right, Reset, **Edit its bones** (inside it); More: **Choose its bones** (the control
    maker), **Delete control** (the player's own) / **Turn this control off** (the mod's; on again from the list);
  - part: Mirror left / right (its own), **Points** along the skin / keeps its angle, **Moves with the other side**
    (cut from a side's bone only), **Remove part** (no Length row for a part with a skeleton of its own);
  - nothing: a hint (or "Inside: <control>", Esc backs out) and **Reset all proportions**.
  The control maker is a panel of its own over this one: step 1 a line ("Click the bone the control starts at") and
  Cancel / Next; step 2 its name, the three sliders, a dropdown per value (`Ui.Dropdown`, the Graphics settings'),
  Cancel / Done. An open dropdown takes Esc (`Ui.PopupOpen`). Show bones goes on while it's open (its bones are
  picked where they're drawn) and back as it was after.
  While the name field has the keyboard, the studio's keys (R, M, Esc, F, Space) do nothing. Strings are made only
  when what they show changes. The part maker's steps take the panel's place while a part is being made.
- **Shape**, the right panel (a scrolling panel of sections, like Paint's, its own `Panel.X` / `W`): **Shapes**, tiles
  to press and drag onto the dragon (the customisation window's cells at 0.6, three to a row; their icons drawn
  flat-shaded: `SpikeIcon`, `MeshIcon`), then **New part** (the part maker); dropped back on a panel, a new part is
  gone (not while inside a control). **Advanced** (folded at first): **Show bones**, then the controls, a row per control, nested ones indented under the control they're in: a tick
  box (on / off), its name (click: selects it, going inside the control above it if it's nested; light while
  selected), and for the player's own a close button (the hotkeys popup's) that deletes it. A row acts on its own
  control only, mirroring or not. The header says how many are on / off. Under the list, **Add new control** (the
  control maker). The wheel anywhere over a panel scrolls it, never the view (`StudioUi.HasMouse` counts the panels'
  whole area, empty spots too).
- **Texture** (`Paint`): bones hidden, the dragon animates. A scrolling panel (wheel, or the Graphics settings' scrollbar) of
  sections whose headers open and close them, image-editor style; a header's right side says what it holds (a file
  name, "default", "choosing…"):
  - **Colours**: the customisation window's picker (pick Skin, Pattern or Details, drag on the palette), without its
    Reset button, so the three slots fit in its frame.
  - **Detail**, **Mask**, **Normal**: the image beside **Change…** (the system's file chooser, starting in the
    Textures folder) and **Use default** (greyed out while it's the default: going back to the game's own map isn't
    the same as changing to a copy of it), and under them its path, or "Default, in the dragon's bundle: <texture>".
- **Animations** (`Play`): bones hidden. The clips by category (Idle, Ground, Flight, Actions, Moods: by name, so any species sorts),
  the playing one in gold (made again if the clips change); **Loop** off plays a clip once and goes back to the idle.

UI gotchas: the game's tabs fade out on one side into the page beside them (the category tabs have that side
turned down); the brown ovals can't be drawn shorter than their rims (61 units), so a small one is a scaled copy
(`Button(..., scale:)`, sizes as seen); in NGUI 3, changing a widget's pivot moves it to stay in place, so position after setting the pivot; the
Settings window's own script ticks its toggle rows (swap the tick's sprite); the UI camera shows 768 units from top to
bottom whatever the window's size.

## Designs (`Design.cs`, `DesignBrowser.cs`, `DragonBrowser.cs`)

Designs first (the user's direction, 2026-12-13): the studio always has one **design** open, and a design is for one
dragon model (species + stage). A new one starts from the dragon browser.

- **Storage** (`Designs`): `config/DragonStudio/designs/<Id>/` with `design.json` (name, species, stage, read with a
  regex), `shape.json`, `parts.json`, `paint.json`, `picture.png`. The id is the creation time
  (`yyyy-MM-dd_HH-mm-ss`, `_2` if taken; no `:` on NTFS). `worn.txt` has a line per dragon, `pet <RaisedPetID>
  <design id | none>` (the user's call, 2026-12-17: designs are worn per dragon, not per species), and the lines from
  before that map a model ("DeadlyNadder ADULT") to a design: they still count for a dragon with no line of its own,
  so nobody's dragon changed look. `Designs.WornFor(dragon)` only returns a design for the dragon's current model (a
  dragon grown into another stage looks as the game made it); `SetWorn(dragon, design)` writes the dragon's line
  (null: `none`). Deleting a design sets its dragons to `none`; `last.txt` is what the studio opens. Delete moves the folder to `deleted/`. Part shapes
  (`<Key>.part-shapes.json`) and `controls/` stay **per model**, shared by its designs.
- **Migration** runs once, when `designs/` doesn't exist: each old `<Key>.json` / `.parts.json` / `.paint.json` set
  becomes a worn design named "My <Name>"; `recent.txt` picks `last.txt` and is deleted.
- **Editors take the design's files**: `BoneEditor`, `Painter` and `Parts` get a file path in their constructor, not a
  model key. `DevScene.Open(Design)` rebuilds the studio round another design; `DevScene.Design` is the open one.
  `GameLooks` reads `Designs.WornFor(dragon)`; no worn design = the dragon as the game made it. `GameLooks.Refresh(pet)`
  drops a dragon's look so the next scan builds the new one (the tab's click).
- **Pictures**: `ModelStage.Photograph(dragon, design)` renders the studio's dragon (its skin and `Part …` renderers,
  moved to layer 19 for the shot) over black and white for exact alpha, into `picture.png`. Taken 15 frames after a
  design opens, when My Designs opens, and on teardown. Cached in `ModelStage.DesignPicture`.
- **My Designs** (`DesignBrowser`, depth 50) and the dragon browser (`DragonBrowser`, depth 60, over it) are SodUi
  store windows on the studio's UI layer (`DevScene.Ui.UiLayer`: 20 over the game, the UI camera's in the dev boot).
  Deleting the open design rebuilds the studio; `reopen` waits for the new top bar before showing the window again,
  or it would be built on layer 0 and never drawn.
- **Testing**: back up `config/DragonStudio/` first, test only on designs you made, and remove them afterwards
  (`deleted/` too). The user's own designs (Naddy, Crashy, Screamy, ...) are theirs.

### Gotchas found here

- **Templates die with a level.** SodUi copies widgets from game prefabs it loads once. The store window loaded in the
  hub is destroyed when the hub unloads (opening the studio over the game), and a destroyed prefab still sits in the
  cache: the window came out empty (`_building` + `Anchor`, no widgets; the error is only on the surface's `error`
  field, not always in the log). SodUi's `Templates` now drops dead entries and loads them again.
- **Hot reloads and reflection**: after `sod reload`, `AccessTools.TypeByName` finds the *first* loaded assembly's
  type. Use `typeof(SoDMods.DragonStudio.DevScene).Assembly.GetType(...)` or `sod restart` before checking state.
- **Grids measured by what's drawn**: a short last row in `Each.Columns` used to be centred; `Each` now puts an
  invisible full-width widget at the grid's top.
- **No game art in the repo**: portraits, design pictures, mockups made of renders and rig dumps stay local
  (`.git/info/exclude` for local files such as `docs/mockups/designs-browser.html`'s screenshots and `research/`).

## Paint (`Painter.cs`)

Saved per species to `BepInEx/config/DragonStudio/<Species>.paint.json`: the colours, and the replaced maps (a file in
`BepInEx/config/DragonStudio/Textures/` by its name, any other by its full path).

- **Colours** are set on every material of the dragon that has the three tints, as `SanctuaryPet` does.
- **The colour is always computed, never replaced**: colour = detail × the tints placed by the mask (see Textures
  below). So an image in place of the Detail map (the user's lava, say) is still tinted by the colours: white shows it
  as it is, any other colour multiplies it (it can darken, not brighten); where the mask is red the detail shows
  untinted. (An earlier version could replace the colour itself and give each slot an image; both hid that the colour
  is computed, and the Detail map does the job. A baked export and a result thumbnail came and went too: in git
  history, `Painter.Compose`.)
- **Normal**: the game's is DXT5nm (X in alpha); the thumbnail decodes it; a replacement can be plain RGB, which the
  shader's UnpackNormal also reads.
- **Copies of the defaults**: on load, each map's default is written to the Textures folder as
  `<Species> <Map> - copy of the original (not used by default).png` (the normal map as plain RGB), to look at or
  paint over and then choose with Change. Written only when missing, so edits to them stay.
- **Watching**: a replaced map is read again within a second of its file changing: save it in an image editor and the
  dragon updates.
- **File chooser** (`FileDialog.cs`), one at a time, the game running meanwhile (its answer is polled 5 times a second):
  - Under Wine (ntdll has `wine_get_version`) with `/usr/bin/zenity`: GNOME's, through zenity. Wine starts a Linux
    program given by a Unix path but doesn't pass its output back, and its handle on it says it exited at once, so
    `/bin/sh` writes zenity's answer to `file-chooser-answer.txt.part` and renames it when zenity closes. Paths: Wine's
    `Z:` is the Unix root.
  - Otherwise (Windows; Wine without zenity): the Open dialog (`GetOpenFileNameW`, images or all files, starting in the
    Textures folder), on a thread of its own (single-threaded apartment), owned by the game's window. Tested under
    Wine by calling it directly and answering it through its window (file chosen; closed = cancelled).

The scenario is `client-mods/SodDev/scenarios/dragon-studio.cs` (`// launch: -dragonstudio`, `// login: no`).
`sod go dragon-studio` in a game launched without the flag fails at once and says to restart.

**Time to the scene** (2026-12-10, quiet machine): the Nadder animates **15 s after the game process starts**
(17 s after `play-dev.sh` is run: Wine needs about 2 s to create the process), against about 37 s to the hub with a
remembered login. Of those 15 s: 4 s before Unity's clock starts, plugins at 8 s, `ProductStartup` ready at 13.7 s,
the dev scene's own work 1.3 s (pet types, the Nadder bundle, its animations). The plugin logs these milestones on
the "ready" line. A busy machine doubles all of it (a runaway VS Code search at 10 cores gave 47 s, and the desktop's
"Not Responding" dialog while Unity started).

## Parts (`Parts.cs`)

Things added onto the dragon. Shapes so far (the first, a test cube, is gone; a saved part of a shape that no longer
exists is skipped): the spike, and the player's own, cut at a bone (next section):

- **Spike**: cut out of the dragon's own mesh when the scene loads (`SpikeFromSkin`). The skin is one mesh, but its
  spikes are pieces of their own in it, not joined to the body (welding vertices at the same place, the Nadder's mesh
  is 122 pieces: the body, eyes, eyelids, tongue, and the rest spikes and teeth; 54 on the tail, 9 vertices each:
  three triangles round a tip, no base, sitting in the skin). The biggest tail spike (on `Tail01_J`) is stood up in
  its own space: base centre at the origin, tip at y = 1 (its lean back along the tail is left out), so a part's size
  is its height; a new one is as tall as the original (0.63), 8% of it in the skin. UVs come along (for the dragon's
  own material, later).

A shape (`PartShape`) is its mesh at size 1, where its base is, how far it sinks, and a new one's size.

- **Adding**: press a shape's tile and drag. Over the dragon the part sits on the skin under the mouse, up along the
  skin's normal there (smooth: the vertices' normals, by the hit's barycentric weights; turned to face the camera,
  for wing membranes), forward along the dragon's own forward flattened onto the surface, its base a little into the
  skin (curved skin leaves no gap under the edges). Only the skin's main piece counts (`MainPiece`: its biggest
  connected piece, texture seams joined): not the Nadder's eyes, eyelids, tongue or the 60 small spikes on its head,
  jaw and back, which are pieces of their own; over a spike's sides the normal swung about with the mouse and the
  part jittered (the user, 2026-12-11). Parts already on the dragon were never hit (only the dragon's skins). That's **Points along the skin**; a part set to **Keeps its
  angle** isn't turned by the skin: a part cut at a bone has the angle it had on the dragon (a leg hangs down on the
  chest, as the real legs do), any other stands upright; its base goes on the skin just the same. Both are worked
  out from the bone it lands on *as it would be at rest* (`Carried`: the bone's rotation now against its rest
  rotation in the prefab), so they come out the same in any pose. New parts cut at a bone keep their angle, the rest
  point along the skin; the **Selected part** section switches the selected one (and its twin, while mirroring),
  turning it about its base where it is. Elsewhere it hangs under the mouse, upright. Dropped on the dragon it stays, attached to the bone that moves that spot most (the hit
  triangle's bone weights, by barycentric weight), so it follows the animation and a control above it scales it;
  dropped anywhere else (on a panel or the top bar) it's gone. The dragon holds its default pose while a part is carried.
- **Editing**: a click on a part selects it (a drag from a part does nothing: handles come only with a click, and
  parts move only by their arrows, the user's call, 2026-12-11); its ball or the wheel on it: its size (the ball: ×2 per 120 px out along its axis; the wheel: 6%
  a notch, about its base; on any other part the wheel zooms); Delete or **Remove part**: removes it; a click on
  empty space or Esc lets it go (a click on the skin doesn't). The camera's left drag is left alone while a handle
  has it. Parts are picked after the bone editor has
  posed the dragon: before that, the bones hold the animation's pose, not the default pose the dragon shows under the
  mouse, and clicks missed.
- **Picking** (`PickPart`): the nearest part whose own triangles the mouse ray goes through; else the part hovered so
  far while the mouse stays within 10 px of it; else the nearest within 6 px (at 600 high) of one, each taken as a
  cone on screen from its base (as wide as it reaches) to its tip, so thin and small spikes are easy to catch. Not a
  part the skin hides there (the skin is baked and hit once a frame, only when a part is near the mouse). It used to
  be each shape's box (at least a third as wide as tall): on a grid of points over 18 spikes, the boxes picked a
  different spike than the one under the mouse 48 times in 104, and some spike at 420 points on no spike; the mesh
  picks the one under it 45 times in 47 (the other 2 behind the skin) and never another.
- **Handles** (`PartGizmo.cs`): the selected part gets the studio's standard handles, the same size on screen at any
  zoom. A white **ball** in its middle (on its axis, halfway from base to tip; 7 px at 600 high, a dark rim, flat
  `Hidden/Internal-Colored` with `ZTest Always`: it's inside the part), picked first, within 13 px: drag it out along
  the part's axis (base to tip, on screen; straight up when it points at the camera) for bigger. White 3D arrows (30 px
  long at 600 high; the tip's 42). Four at its base, just off the skin, pointing out along its own right / forward:
  drag one to move the part over the skin (dropped off the dragon, it goes back where it was; the base keeps its
  offset from the mouse, so it doesn't jump). A two-headed arrow just past its tip, along its axis: drag it for the part's **length** (the
  tip follows the mouse's nearest point on the axis; the base stays put; ×0.2 to ×6; the twin does the same). On a
  part with a skeleton of its own the tip is its farthest joint as posed now (`PartRig.Far`: a wing's tip, a leg's
  toe) and the axis runs base to tip, so the tip arrow, the ball and its drag follow the wing or leg: its own y points
  out of the body at the cut, and the handles stood off to the side (the user, 2026-12-11). The
  handle under the mouse (or held) turns gold, and handles win over parts under them. Picked on screen: within 12 px
  of the line between a handle's ends. Each is one mesh drawn with two materials: lit (`Legacy Shaders/VertexLit`,
  white with grey emission so the far side stays light; lit: orange with an amber glow, since lighting adds to both:
  the ball's gold with the grey glow came out nearly white) and, at 30% (60% lit), `Hidden/Internal-Colored` with
  `ZTest Greater` (only where the skin or the part is in front: the base arrows sit half in the skin).
- **Length** is a stretch along the part's own y on top of its size (scale = size, size × length, size); the left
  panel's Length slider. A part with a skeleton of its own (cut at a bone) keeps a plain scale, which would shear once
  its bones turn: its skeleton takes the length instead (`PartRig.Length`: each joint below the cut one sits that
  much farther from its parent, and each bone's skin is stretched along the bone through its bind pose, on a copy of
  the shape's mesh, which the shape's other parts share).
- **Mirroring**, per part (`Part.Mirroring`; the part's **Mirror left / right**, or M while it's selected): on for parts dragged in
  from the shapes, off for the dragon's own spikes (moving one made a twin at once, when it was the bone editor's
  Mirror for every part). Switched on, a part off the centre line with no twin gets one at once, worked out at rest
  (`MirrorAtRest`: each bone where the prefab has it, so the same in any pose); a pair it already has (a left and
  right spike of the dragon's) is edited together from then on. Saved as `"mirroring"` when it isn't the default.
  A mirrored part off the centre line has a **twin**, its mirror image
  across the dragon's middle (the pet's own left / right: the Nadder's bones are symmetric about its x = 0), on the
  other side's bone (`_L_` / `_R_` swapped; a middle bone is its own), made as soon as a dragged part leaves the
  centre line. Near the centre line (closer than its base reaches out, a spike's base radius, where it would overlap its twin, or 12 px on screen if that's more) a carried part **snaps onto it**:
  the point goes onto the centre plane, onto the skin there (a ray down the middle along the surface's normal), its
  up upright in the plane, so it's symmetric; it has no twin there (its twin hides, and dropped there, is removed).
  Moving, sizing and removing one does the same to its twin; with mirroring off they're
  edited apart, still paired (removing one then leaves the other on its own), and nothing snaps to the middle. A twin's rotation is the reflection's
  (forward and up reflected): fine for a spike; a shape with a handedness will need its mesh flipped too.
- **On the skin** (`Part.On`, an `Anchor`): every part is pinned to a spot on the body's skin: a triangle's three
  vertices (they stay when the tail's spikes are taken out), the point in it (barycentric), and the part's offset (in
  its bone's scale) and turn in that spot's frame. Every frame, after the bone editor has posed the dragon, the three
  vertices are skinned as the renderer does it (the bones now × the design's bind poses, `BoneEditor.SkinBind`; four
  weights each) and the part is put back there, so it stays on the skin whatever changes it: a thinner tail, a longer
  leg, a control's size, the animation. Before, a part sat at a fixed place on its bone, and the tail's own spikes
  took their place from the shaped skin once, when loaded: thinning the tail left them all in the air. The frame is
  the turn of the bones moving that spot (their rotations blended by the weights there), not the triangle's: a
  reshape squashes triangles without turning bones (on the triangle's frame, a thinner tail turned its tip spikes
  every which way). A part moved by anything else (a drop, an arrow, its angle switched, a load) is anchored again
  where it then is (`AnchorHere`: the nearest point of the body's main piece to its origin); a carried part and its
  twin are left to the drag. 74 parts cost 0.4 ms a frame.
- **Size**: a new part is its shape's own size (a spike: as tall as the one it was cut from). The skin renderer's
  bounds are no use for sizing (twice the dragon).
- **Picking**: the skinned meshes are baked and ray-tested each frame only while a part is carried (a couple of ms);
  the parts themselves by a ray against each one's unit box in its own space (no colliders: physics is off).
- **The parts file**: `BepInEx/config/DragonStudio/<Species>.parts.json`: `{ "shape", "bone", "position",
  "rotation", "size", "length", "mirrored", "keepsAngle", "otherSide", "inPlace", "mirroring", "twin" }` per part,
  relative to the bone (`length` only when it isn't 1, `mirroring` when it isn't the default, `mirrored`,
  `keepsAngle`, `otherSide` and `inPlace` only when true: a file from before there was a choice loads its parts
  pointing along the skin, as they were placed); `twin` is the other's index in the list (written after every
  change). `"onSkin": [A, B, C, u, v, offset x y z, turn x y z w]` is the part's anchor, used as is when loaded (the
  bone-relative place is then only a fallback); a file without anchors is written once with them right after loading,
  while it still matches the design (reshaped later, a moved part would come back where the old shape had it).
- **Gotcha**: `SkinnedMeshRenderer.BakeMesh(mesh, useScale: true)` gives the renderer's own space unscaled; its
  `localToWorldMatrix` (with the 4.65 scale the Nadder's skin has) takes that to the world. Without `useScale` the
  bake comes out at world size already. The bone editor's hover test used the unscaled bake with a scale-free matrix,
  so it tested a dragon a fifth the size inside the real one; both use the full matrix now.

### The mushroom (`Mushroom.cs`)

A shape made in code (no game art): a lathed stem, cap and gills, and raised spots laid on the cap (1085 vertices, 1750
triangles; `HitsMesh` tries a part's box before its triangles because of it). The same left and right, so a twin is
its exact mirror image. Its height is 0.045 of the body mesh's biggest measure (0.5 m on the Nadder).

- **Its look** is a copy of the dragon's body material (`PartShape.Material`, made per `Parts`, freed with it), so it's
  lit as the dragon is, with a detail and a mask map made in code: black is the cap, green the spots, blue the stem
  and gills, which makes the shader's three tints its three colours. A dragon with no such material gets a plain one
  with the colours painted in, and no palette.
- `PartShape.Colors` are the colours a shape comes with: a part without its own uses them, never the body's. They
  always go on through the property block. `PartShape.Slots` name them in Texture.
- The mesh and maps are made once and shared (`LookCache.Warm` makes them ahead for the dragons in the game).

## The dragon's own spikes as parts (`SkinParts.cs`)

The tail's spikes are taken out of the skin and put back as parts, so they're moved, sized, lengthened and removed
like added ones (and saved with them).

- **Found** (`Island.Find`) in the **prefab's** skin (the mesh as shipped): pieces of the mesh (vertices joined by a
  triangle or at the same place), not the body (the biggest), moved most by a bone `Parts.TakenFrom` accepts
  (`Tail*`): 53 on the Nadder. Each one's tip is the corner the most triangles share, its base the middle of the
  others. Its space: base at the origin, tip at y = 1, forward as near the dragon's forward as that allows (so a
  left spike's space is the mirror image of its right twin's). Its mesh is turned into that space, with normals,
  tangents and both UV sets (it's drawn with the dragon's own material for its submesh, painted with it, and the
  additive glow added when lit, as bone parts are).
- **Taken out** (`Parts.TakeIslands`) of the drawn skin: the bone editor's copy of the mesh (never the game's own,
  which every dragon of the species shares; none is taken if there's no copy). Their triangles go, their vertices
  stay. Before the parts read the skin's triangles, so the mouse doesn't find them in the skin either.
- **Where the skin had them**: a spike is on the bone that moves it most, but 51 of the 53 sit across a joint, about
  half on each bone; on one bone, they slid over the skin as the tail bent (0.046 off on average during the
  animation, 0.18 at worst). So a spike still in place (`Part.InPlace`) follows the blend of its bones
  (`Island.Blend`: each bone's share of its vertices' weights, and where the spike is in that bone's space at rest,
  through the bind pose; `FollowBlend` averages the places and the turns every frame): 0.006 off on average, 0.032
  at worst (the skin also bends a spike a little; a part stays rigid). The design's stretch of a bone
  (`BoneEditor.Shaped`) is included. That places it when it has no anchor yet (then it's anchored on the skin like
  any part, Parts: On the skin) and wherever the anchor can't be used. Moved (dragged, its angle switched), it's on
  the bone it's dropped on like any part; sized or lengthened, it stays in place.
- **Twins**: a spike's side is where its middle is (the bases are all near the tail's middle line: a tail is thin,
  the spikes fan out round it); a left and a right one whose bases and tips are each other's mirror images (each
  other's nearest, within half a spike) are twins and each other's `Mirror` shape. The Nadder's tail has 5 pairs;
  the rest aren't symmetric.
- **Keeps its angle** by default (moved, a spike keeps its rake along the tail, as on the dragon).
- **Saved** in the parts file: `"skin": [ids]` (the spikes taken out: their lowest vertex index in the mesh), and a
  part per spike still there (`"shape": "skin <id>"`, `"inPlace": true` while it's where the skin had it: placed
  from the skin again when loaded). A spike in the list with no part was removed and stays removed; a spike not in
  the list (no file yet, or a file from before) is added where the skin had it. Nothing is written until something
  changes. A spike saved before the flag existed but unmoved (on its bone, where the skin had it) is in place too.
- Not offered as tiles: the library's Spike is still the biggest tail spike, stood up (cut from the prefab's mesh).

## Parts cut at a bone (`BonePart.cs`, `PartMaker.cs`)

Parts the player makes: a bone's branch of the dragon's own skin, with a skeleton of its own that plays the dragon's
animations (the first: a Nadder wing, `Arm_L_J`). Made in the studio, no code needed (the shape library's **New part**).

- **Cutting** (`BoneShape.CutFrom`): from the **prefab** (`m3DData._Prefab` in the studio, the pet's `Geometry`
  bundle asset in the game): its transforms are the rig at rest (within 0.006 of the mesh's bind poses) and its mesh
  is the one shipped, so the player's shaping of the dragon (the bone editor's copy of the mesh, shaped bind poses)
  never gets into a part. A vertex belongs to the part when at least **cut** (0.05 to 0.95, 0.5 by default) of its
  weight is on the bone or the bones under it; a triangle when all three corners do. The wing: 278 vertices fully on
  the arm, about 40 shared with the shoulder; at 0.5, 292 vertices and 6 bones.
- **The part's space**: origin at the middle of the cut (the edge where kept triangles meet dropped ones, vertices
  welded by position so texture seams don't count and the skin's own open edges, like a membrane's rim, aren't the
  cut; midpoints weighted by length), y out of the body (the cut loop's area vector, Newell's way, turned towards the
  part's centre), z the dragon's forward flattened onto that. Units are the prefab root's: size ×1 is the original's
  size. A piece with no cut (nothing joins it to the body) uses its bone's joint and the line from its parent.
- **Skeleton**: the cut bone and everything under it, copied (`"<name> (part)"`, so nothing finds them by the
  originals' names). The cut bone sits where it is at rest in the part's space; the others keep their rest local
  transforms. Bind poses come from those copies; the part itself is bone 0 (bind pose identity) and gets the weight
  that was on bones outside the branch (the shoulder's share), so it holds still against the bone it's stuck on.
- **Animation** (`PartRig.Animate`, every frame after the bone editor's pose, before parts are picked; in the game
  from `GameLook.Apply`): bones under the cut one copy their original's whole local pose. Rotation alone isn't enough:
  the clips move and stretch bones too (flying, `WingFinger_L_J` is 0.296 from its parent against 0.233 at rest).
  The cut bone gets its original's turn relative to its rest (`rest in the part × inverse(original's rest) ×
  original now`) and its move under its parent (in the part's space), not its scale (the part has a size of its
  own, so a Wings control at ×0.5 leaves an added wing alone). Measured during FlyForward with wings placed over the
  originals: the copied bones point the same way to 0.00°.
- **Moves with the other side** (per part, Selected part; `PartRig.OtherSide`): each bone takes its original's
  twin's pose, mirrored. The twin's turn from rest is put in the dragon's root space (`parent's rest × local ×
  inverse(rest)`), reflected across x = 0 (a quaternion's mirror image: `(x, -y, -z, w)`), and put on this side's
  rest (`inverse(parent's rest) × reflected × rest`); its place under its parent the same way. All rest rotations
  from the prefab (`RigBone.Rest`, `ParentRest`, `OtherRest`, `OtherParentRest`). Fed the twin at rest it gives the
  bone's own rest: 0.00° on every leg bone, places within 0.0045 (the Nadder's rest isn't quite symmetric: its left
  knee is at x −0.413, the right at +0.425). A walk's legs are half a step apart, so legs added in front step with
  the opposite back legs, a trot (measured on Walk: the front-left foot's swing matches the back-right's at each
  eighth of the cycle, where with its own side it matched the back-left's); where both legs move together (jumps,
  landings) they still do, which a time offset wouldn't give. Middle bones (a tail's) have no twin: their own pose.
- **Look**: the dragon's own materials (its instances, per submesh, so the paint applies); lit or selected, an
  additive glow material is added after them (a renderer with more materials than submeshes draws the last submesh
  again with the extra one). `updateWhenOffscreen`: bounds follow the animation.
- **Sides**: a bone with a twin (`_L_` / `_R_`, or a trailing `_L` / `_R`) is cut twice: the right wing is the left
  one's mirror (`PartShape.Mirror`), not the left one reflected. A part takes the cut for the side it's on (dragged
  across the middle, its object is rebuilt: `Rebuild`); its twin takes the other. Saved as `"mirrored": true` when
  it's the second cut.
- Length along their own skeleton (see Length above), size and moving all work.
- **Picking** a placed one: its skin is baked (as posed) and ray-tested like the spike's mesh.
- **New part** (`PartMaker`): two steps, in place of the left panel's selection.
  - **Pick**: the dragon holds its default pose and the parts already on it are hidden. The bone under the mouse
    (`Parts.BoneUnder`: the heaviest bone of the skin hit) is lit: an overlay skinned mesh on the dragon's own bones
    (a copy of the drawn mesh, vertices pushed 0.004 out along their normals, the additive glow, only the triangles
    with half their weight on the branch), and the branch's joints drawn over it in GL. It follows the mouse (the
    upper arm's skin lights the whole wing). Off the dragon for 0.15 s, nothing's lit (shorter misses, like a gap in
    a membrane, don't count). A click (under 5 px of movement) takes it; the wheel zooms. (The first version kept
    whatever was lit while the mouse stayed inside it, so touching the body, whose bone holds everything, lit the
    whole dragon for good; and the wheel took more or less of the branch, which the user dropped: 2026-12-11.)
  - **Fit**: the dragon's renderers are switched off (its animation set to `AlwaysAnimate`, or hidden it would stop),
    and the part and its mirror stand on a clay ball (Unity's sphere) as big as the body where it was cut (the cut to
    the bone it hung from), at the angle the cut faced on the dragon, playing the dragon's animation. The left panel:
    name, "how much body comes with it" (the cut, re-cut live), "how deep it sits in the body" (sink, of the cut's
    radius, 0 to 1.5), Save part / Cancel (Esc). Leaving Shape mode drops it.
  - **Saved** to `BepInEx/config/DragonStudio/<Species>.part-shapes.json` (`name`, `bone`, `cut`, `sink`; the same
    name replaces), cut again whenever the parts are made (scene load, after a save: `DevScene.ReloadParts`). The
    shape library lists them as tiles after the spike, each icon drawn from its mesh (a small rasterizer: seen along the
    vertices' least-spread axis, shaded by facing, outlined).
- `StudioDev` (Plugin.cs): helpers for `sod eval`: `AddAtOrigin(shape)` puts a part exactly over the bone it was
  cut from (to compare with the original), `Point(x, y)` / `Picked()` / `Take()` / `Unpoint()` drive
  the pick step without the mouse. After a hot reload, call them by reflection on the newest assembly (the REPL binds
  `SoDMods.DragonStudio.*` to the first one loaded).

## Controls (`BoneEditor.cs`, `controls/`)

Many bones only serve the animations (the Nadder's head has 18: jaw, tongue, cheeks, nostrils, eyelids, spikes), and
resizing them one by one isn't what a designer wants. A **control** stands for a bone and everything under it, down
to the next control. Its bones are hidden: it's drawn as one bone of its own (a wider kite, lavender, deeper once
changed), from its pivot (a ring) towards the far end of its branch (the middle of the joints at least 85% as far as
the farthest: the head points along its tongue, an arm to the wing tip), or two when it holds both sides and nothing
in the middle (a both-wings control); a branch bunched round its pivot (an eye and its lids) gets a stub pointing
away from the joint above. It has one value, **size**, which scales the whole branch about the pivot, on top of the
animation every frame (like the lengths). Controls nest: a control inside another's branch multiplies on top of it
(the eyes inside the head). A double-click goes inside a control to its own bones and the controls directly in it
(what's one level up stays, dimmed), as in a drawing program's groups. A control that's off is as if it weren't
there: its bones show and its size isn't applied (it keeps it).

- **Add control** puts one on the selected bone's joint, or on the unskinned helper right above it (`Head_Scale` above
  `Head_J`, `Eye_L_Scale` above the eye and its eyelids) when everything that helper holds is on the same side; so the
  left wing's bone gets its own control rather than `Wing_Scale`'s, which holds both wings. With mirroring on, the
  other side gets one too (sides by name, `_L_` / `_R_`), and their sizes go together. Default names come from the
  bone: `Eye_L_Scale` → "Left eye".
- **Which controls a species has** is data, not the model: `controls/<Species>.json` in this repo, built into the DLL
  (an embedded resource), is the mod's default set; the player can turn those off but not delete them. Once the
  Shape panel changes anything (adds, deletes, turns on / off, renames), the whole set is written to
  `BepInEx/config/DragonStudio/controls/<Species>.json`. Both are read: the mod's set first, then the working copy
  on top (each of the mod's controls listed there takes its name, limits and on / off from it; the rest are the
  player's own). A working copy from before controls could be turned off (no `enabled` in it) turns off the mod's
  controls it doesn't list. To contribute a set, copy the working copy into `controls/` here. Each entry: `bone` (a
  transform's name), `name`, `min` / `max` (size limits; 0.5–2 unless set), `enabled` (default true).
- **Sizes** go in the design file with the bones: `"controls": [ { "control": "Head_Scale", "size": 1.2 } ]`
  (by bone, so renaming keeps them; a removed control's size is dropped).
- The Nadder's defaults: Head (`Head_Scale`: 25 bones), Left / Right eye (`Eye_L_Scale` / `Eye_R_Scale`, inside
  the head: 3 each), Wings (`Wing_Scale`: both wings, 14). The `*_Scale` helpers aren't keyed by the animations.

### Chosen-bone controls (the control maker)

A branch control takes everything under its bone, so two controls on one tail nest. A **chosen-bone** control
(`Control.Chosen` not null) acts on the bones it lists, in its driver's branch, plus the bones of the controls made
part of it (its **kids**, `Control.Kids`), and nothing else under it: two tail controls sit side by side.
- **Ways** (`Ways`: one `Follow` each for length, thickness, size) say how its chosen bones follow it: `Own` (L or R
  ×f in the bone's own frame, as a branch control does), `Scales` (L and R ×f), `Driver` (stretched in the control's
  frame: about its pivot, the driver's joint, along its axis, pivot → the farthest end of its bones at rest, in the
  bind poses and by moving the joints at runtime, parents first) or `Off`. Size is `Driver` (the transform scale at
  its bone, as for any control) or `Off` (the bone keeps its size: L and R ÷ size, `Segment.KeepsSize`). A kid's bones
  follow it the way that kid's own ways say (`WaysOf`), so different bones follow differently through nesting: a
  Left leg with its thigh, knee and ankle on their own and a Left ball control (thickness: scales) as its kid.
- `Recontrol` works children first (by bone order, reversed) so a kid's `Holds` are known: chosen bones held by a kid
  are dropped (they follow as the kid's), then `Holds` = chosen + kids'. Each bone keeps its holders and how it
  follows each (`Segment.Holders` / `HeldAs`); `LengthOf` / `RadiusOf` multiply them in.
- **The maker** (`BeginNewControl`, `BeginChangeControl`, `MakerNext`, `MakerDone`, `CancelMaker`): step 1 picks the
  driver (any bone lights up), step 2 toggles bones and kids (a bone of another enabled control in the branch stands
  for the outermost such control, `KidFor`) on the live control; a driver where a control already is changes that
  one (a branch control becomes a chosen-bone one: its bones chosen, the controls directly in it its kids). The
  sliders set the control's values to try it out; Done and Cancel put them back. Done while mirroring makes the other
  side's control to match (by `Segment.Mirror`, kids by `Control.Mirror`, names Left ↔ Right). Everything outside the
  driver's branch greys out and can't be picked.
- **Saved** with the control: `"driver": "Key", "bones": "Key|Key|...", "ways": "own,scales,off", "kids": "Bone|..."`
  (kids by their bone, found once every control is loaded). The first version kept ways per bone (`"Key=ways"`):
  read as the first bone's ways.

## Bone shaping (`BoneEditor.cs`)

A bone, in the editor, runs from a joint the mesh is weighted to, to one of its child joints, or is a short stub past
a joint without any (toes, wing tips, eyes, the tail tip, the head spikes): 67 on the Nadder. Each is drawn over the
dragon as a tapered kite (Blender style), as wide as its radius, faint while the dragon animates; the whole kite is the
handle, and where kites meet, the one starting at that joint wins. The lit bone shows a double arrow past its tip
(length) and arrows to its sides (radius). Each bone has two factors, `length` and `radius`, saved after every change
to `BepInEx/config/DragonStudio/<Species>.json` and loaded on every build, so hot reloads and restarts keep them. (The
first version's joint scales, if any, are moved aside to `<Species>.joint-scales.json`.)

**How the shape is made.** Length moves the bone's child joint along the bone, in world space, after the pose (what
hangs off it keeps its size). The skin goes through the bind poses: each bone's skin is stretched along its axis by
the length and around it by the radius, about its joint, in the joint's bind space (`S * bindpose`), so no transform
carries the shape and nothing shears. A joint that starts several bones (Hips_J: both legs and the tail; Head_J: jaw,
eyes, eyelids, nostrils, spikes) has its skin shared out between them: the body mesh is copied, each extra bone gets
its own entry in the renderer's bones (the same transform, its own bind pose), and each vertex of that joint goes to
the bones nearest it (distance to each bone's line), blended where they're about as near (within a fifth of its
distance from the joint) so the shapes meet without a seam, four weights at most. Sides are paired by name (`_L_` /
`_R_`); while mirroring, the twin lights up too and gets the same factor.

The animations key every joint's scale, so the pose is rebuilt every frame in the plugin's LateUpdate (after the
legacy animation, before skinning): a transform value that differs from what we wrote last frame is what the
animation wrote this frame (the base); one that doesn't is an unanimated transform, whose base stays. The base is
blended towards the default pose (the prefab's own transforms), then the lengths go on top. Picking is by the skin: a
ray test against the skinned meshes baked in their current pose (again when the skin's bones have moved in its space
since, or the design changed: keyed on the design alone, a bake taken in the animation's pose stayed, and hover tested
the wings folded: Tail 01 lit the wings, the tail tip nothing), the bone two of the hit triangle's corners share (as
the highlight lights a triangle: by two corners), else the corner nearest the hit's, each the bone moving that vertex
most (after the skin split, every vertex's heaviest entry is one bone's); then what holds that bone at this level (`Pickable`): the control directly at this level that
holds it; inside a control, its own bones themselves; else nothing (at the top, the bones no control holds are picked
only where drawn). Bones light their skin only inside a control. With Show bones, a bone drawn under the mouse (within 7 px
of its axis) comes first. The lit skin is a second skinned copy of the body on the same bones, a little out along its
normals, with three submeshes set when what's lit changes (a triangle goes with the bone moving two of its corners
most): greyed (inside a control: what it doesn't hold, an alpha wash), under the mouse and selected (added light;
controls, and bones only inside a control).
Controls aren't drawn, only the selected one's bone(s), faint, under its handles.
Drawing: GL triangles in pixel space after the camera renders (`Hidden/Internal-Colored`, no depth test); no label
by the mouse (the left panel shows the selection). The selection's handles are drawn there too, white with a dark
outline, gold while under the mouse or held: the bone's arrow past its end (picked within 11 px of its shaft) and its
ring round its middle (an ellipse across the bone, 0.65 × the kite's width + 11 px; picked within 9 px of it or
inside it); on each of a control's kites (a both-wings control has one per wing) the same, a little wider, with a
ball inside the ring (8 px; picked first, within 14 px). A control's length and thickness multiply those of every
bone folded into it, nested controls' bones included (`LengthOf` / `RadiusOf`: the bone's own times each control on
above it), wherever the bind poses and joints are shaped; its size still scales the branch. They're saved with its
size in the design file (`length`, `radius`; older files have only `size`). The wheel zooms off the selection. Outside Shape mode the editor draws and
handles nothing, and the design still applies.

**Feet on the ground:** with any bone shaped or control sized, each frame poses the dragon twice, without the design
(lengths, radii, control sizes) and with it,
and finds the lowest point of the legs' skin both times (the vertices weighted mostly to a bone named `Leg...` or one
below it: 520 on the Nadder, skinned by hand from the bone matrices and bind poses). The ground plane moves by the
difference, so longer legs lower the ground instead of lifting the dragon, and the camera keeps its framing. The dragon
itself stays where its animation puts it. The difference has two parts: the design's (the same measure in the default
pose, redone whenever a factor changes, applied at once, so a drag moves the ground with it) and the animation's (what
each frame adds to that). The animation's part bobs with every step (6 cm on Walk, 20 cm on Run with long legs), so it
goes through two exponential stages of 0.35 s: 4 and 6 mm are left.

The plugin component has three hooks (`LateUpdateHook`, `GuiHook`, `PostRenderHook`) that every build plugs into
(`Hooks.Set`), since a hot-reloaded build can't add MonoBehaviours. The hooks themselves only change with a restart.
The game's own cursor is a UI widget whose manager isn't in the dev scene, so the scene shows the system cursor.

## Textures (for procedural texturing)

`tools/export-textures.cs` writes the Nadder's textures to `extracted/` (gitignored: game assets) from the running dev
scene: `sod eval < tools/export-textures.cs && sod eval 'TexExport.Run()'`. The raw maps are copied off the GPU; the
in-game colours are the body mesh laid out flat by its UVs, rendered with the game's own material under flat white
ambient light and no lights.

The body material (`JS Games/Dragon Bumped Spec`) has no colour texture. Measured against that render (RMS error
1.7 / 255, factor 1.00 in every region):

    colour = detail * (primary * (1 - r - g - b) + secondary * g + tertiary * b + white * r)

- `_DetailTex` (1024, DXT1): greyscale where the player's colours go, full colour where they don't (tongue, mouth,
  teeth, eye).
- `_ColorMask` (1024, DXT1): **black = primary** (the main body), **green = secondary** (belly, throat, wing
  membranes), **blue = tertiary** (spikes, horns, tail stripes), **red = the detail's own colour**. Edges are soft.
  (DragonCreator's approximate bake treats the channels differently, which may be why it comes out greyer.)
- `_BumpMap` (1024, DXT5nm: X in alpha, Y in green; decoded to `nadder-body-normal.png`), strength 0.15; specular
  colour 0.25, gloss 0.09. Unused slots: `_SpecularMap`, `_EmissiveMap`, `_DecalMap` / `_DecalOpacity` (the splash
  effect swaps in a shader with `_DecalTex`).
- The eyes are a separate submesh (`JS Games/VertexLit`, `NadderDetail` 512: the same detail texture, smaller).
- **The sides share UV space**: 1128 of the 1208 vertices with a mirror twin have the twin's UV, so a texture is
  mirrored left to right by construction. An asymmetric pattern needs the copied mesh's UVs for one side moved.

## How the dragon is made

The way the store's 3D preview makes one (`KAUIStoreChoose3D.CreatePet`): the pet types come from
`RS_DATA/PfSanctuaryDataDO.unity3d` (loaded like the profile screen does, when not there yet), a stand-in
`RaisedPetData` (`CreateCustomizedPetData`: type, stage, the stage's prefab, no colours, never saved), and
`SanctuaryPetItemData` loads the prefab bundle and the animation bundle through `RsResourceManager`. The game's
`OnAllDownloaded` needs `SanctuaryManager.pInstance`, which only exists in game levels, so `StudioPetItemData`
overrides it with the same steps (instantiate, hand over the animation bundles, `SanctuaryPet.Init`). Once the
pet has loaded (`SanctuaryPet.mPetLoadDone`: the animation set's clips are added then; the prefab's own two, IdleSit
and PhotoPose, are there before, which is too early with a cold cache), the pet's own behaviours (AI, following the avatar, meters) are switched off and the Animation
component plays on its own.

## Texture: what's selected, part colours, decals (`StudioUi.cs`, `DevScene.cs`, `Parts.cs`, `Decals.cs`)

- **What's selected** (`StudioUi.TexPick`: None, Body, Part, Decal; the Body / Parts / Decals tabs until
  2026-12-16): sections have a `When`; `LayoutSections` hides the others, and a title over the panel says what it is.
  `DevScene.PickForTexture` decides on a click (under 5 px of movement): a part (parts are in front of the skin, so
  decals don't see the mouse while one's under it), else the decal pressed, else the body (`Decals.OnBody`, the
  skin's ray test), else nothing; a decal is picked as soon as it's pressed or dropped on. One at a time: picking
  one deselects the others. Texture opens on a part selected in Shape, else a selected decal, else the body. The
  Colours section paints whatever `ColourTarget()` says: the body, the selected part, or the selected decal (one
  slot, "Colour").
- **Part colours**: `Part.Colors` (null = the body's), set per renderer with a `MaterialPropertyBlock`
  (`_PrimaryColor`, `_SecondaryColor`, `_TertiaryColor`) so the shared materials stay; saved as `"colors"` (9
  floats) in `parts.json`. The twin gets them too when mirroring. Picking is `Parts.Painting` (all of Texture).
- **Decals** (`decals.json`, per design): image (a built-in shape's name, a file in Textures, or a full path),
  colour, size (a share of the body mesh's bounds, 0.03 new), angle, opacity, and where: a body triangle's three
  vertex indices and barycentric U,V, so it stays put through shaping. The wheel isn't theirs (it zooms); Size does.
- **Painted on the graphics card, every frame one changes** (`Decals.Draw`, `Painter.PaintDecals`): the CPU version
  took 60-90 ms a repaint (5 decals, 1024² maps) and ran a few times a second, so dragging stuttered; this takes
  0.1-0.3 ms. Each map is blitted into a `RenderTexture` (mipmapped), then each decal is drawn as a mesh in UV space
  (`GL.LoadOrtho`, `Graphics.DrawMeshNow`): the body triangles inside the decal's square and facing it
  (normal · decal normal > 0.3), placed at their UVs, with the decal-image coordinate of each corner as its UV
  (exact: rest-pose points are affine in a triangle's UVs, the projection linear). The mesh is rebuilt only when that
  decal changes. The brush is the game's `UI/Default` (texture × `_Color`, alpha-blended) with `_ColorMask` 14, so
  the maps' alpha stays; detail: colour = tint, alpha = opacity; mask: `_TextureSampleAdd` (1,1,1,0) and colour
  (1,0,0,opacity), which makes it red. Images get 2 clear pixels round them, clamped, so nothing shows past the
  square. Triangle edges on a UV seam get a 1.5-texel skirt (attributes extrapolated), or the seam shows a line of
  the map under it. The colour space is Gamma, so blending matches the old byte maths.
- **UV overlap**: the Nadder's teeth share the jaw's texels. Triangles are grouped into connected pieces
  (union-find over shared, position-welded vertices); texels that two pieces cover (`Decals.Shared`, worked out once
  per map size) get the map drawn back over them after the decals (`Painter.Restore`: the map, opaque only there),
  or a jaw decal shows on the teeth.
- **Holding still**: `BoneEditor.HoldStill` keeps the pose blend at the default pose in Texture, as Shape does.

## Backdrop (`Backdrop.cs`)

The floor: New Berk's plaza fountain slab ("FountainBase") on drawn grass. That mesh is also the Bewilderbeast stable's
"Stable03" (64 MB level against New Berk's 180), so the first studio loads that level additively, after the dragon:
its roots are switched off in `sceneLoaded`, the piece's range of the statically batched (unreadable) mesh is read
back with `Mesh.GetVertexBuffer`/`GetIndexBuffer`, kept in `config/DragonStudio/backdrop/platform.mesh`, and the
level unloaded and its bundle released. The stone (New Berk's plain grey, tiled 4×4; the stable's is scorched rock)
and the grass are drawn in code.

What a borrowed level does when it wakes (objects get Awake and OnEnable before `sceneLoaded`; never Start):
- **CoCommonLevel.Awake** (every level's manager) re-initialises the profile, inventory, money and MMO client; in the
  dev boot those requests fail and the game shows "There was an internal server error" (2 launches of 2). Skipped
  while `Backdrop.Taking` (a Harmony prefix).
- **Singletons** (`UiChatHistory`, `UserNotifyDragonTicket` set `mInstance = this`): the game's components' static
  Unity-object fields are snapshotted before and put back where the level's objects took them over.
- **Persistent sound channels** (`SnChannel._Persistent` calls `DontDestroyOnLoad` in Awake) escape the unload: new
  roots of the don't-destroy-on-load scene with an `SnChannel` are destroyed.

## Sky, fog and the floor in flight (`Sky.cs`, `DevScene.PlaceGround`)

- **Sky**: drawn here into the six faces of `Skybox/6 Sided` (the build has no procedural or panoramic sky shader),
  512² each, on a background thread (a `Thread`: the game has a global class named `Task` that hides .NET's), then
  put on the camera with a `Skybox` component (not `RenderSettings.skybox`). Face directions, as seen from inside:
  Front +Z, Back -Z, Left +X, Right -X, Up +Y (its bottom edge meets Front), Down -Y. A gradient by elevation,
  fbm clouds on a plane above (2D value noise of direction / height, so the faces meet), a glow at the key light's
  sun. The plain background colour stays until it's ready.
- **Fog**: squared exponential, density 0.006, the sky's horizon colour; the grass is 600 m across, so its edge is in
  the fog. **Linear fog doesn't render**: the build strips the variants (the game's levels don't use it).
- **Flight**: in Preview with a clip of the Flight category, the floor fades out (0.35 s), moves to the design's
  rest shift minus 4 m (no footstep bob in the air) and fades back in; leaving flight, the reverse. Fading swaps the
  floor's materials to `Legacy Shaders/Transparent/Diffuse` (queue 3000, the slab 3001) and back when whole.

## Folding the side panels (`StudioUi.cs`)

An arrow (the dropdown's, larger, gold under the mouse; clickable on a strip 84 high) in the middle of each panel's
inner edge, on anchors of their own (`Anchor-Left-Tab`, `Anchor-Right-Tab`), so they stay when the panels go; **Tab**
hides or shows both. Hidden: the SodUi panels' `If` is false and the old pages' `Sidebar` is inactive, and
`ViewLeft` / `ViewRight` move to the screen's edges, so the camera centres on the whole width (and a GIF takes it).
The state is per mode (`leftHiddenIn` / `rightHiddenIn`, indexed by `StudioMode`; `SetMode` applies the new
mode's) and static: it stays across rebuilds (another design; a hot reload starts over). The right arrow only shows in modes
with a right panel (Shape, Texture). (Tried and dropped, 2026-12-16: a header row inside each panel, then a title on
the panel's frame that folded it; the user prefers the arrows.)

## Record GIF and Share (`GifRecorder.cs`, `GifEncoder.cs`, `ShareWindow.cs`)

- **Frames**: one whole loop of the current clip (every clip loops; `length / speed`), from its first frame
  (`Animation.Play`, `PlayMode.StopAll`, no blend), after one unrecorded loop so what lags the animation (the floor's
  smoothed footsteps) is in step and the GIF's end meets its start. `n = round(seconds × 20)` frames, at most 200
  (memory: ~0.5 MB each in a 32-bit game), `step = seconds / n` exactly through `Time.captureDeltaTime` (smooth
  however slow the frame rate), the GIF's delay that step rounded to centiseconds. While it records, clip changes
  (`DevScene.Play`) are ignored. Each frame at the end of the frame the studio camera is rendered again into a render
  texture (no UI: that's other cameras), at 2× and halved on the CPU, cropped to the open view (`ViewLeft`..
  `ViewRight`, up to `ViewTop`; the camera's projection is already offset to centre it there): 480 wide.
- **Encoding** (a `Thread`; no GIF library in the game): one palette for all frames (255 colours from a 5-bit
  histogram: the box with the most squared error, weighted 2/4/3 for red/green/blue, is cut where it leaves the least.
  A median cut by pixel count went wrong when a sky or grass colour held most of a box: it gave up its rare colours
  one at a time, the palette filled with a dragon's odd oranges and its body took a grass colour, green), a 4×4 Bayer dither that's the same every frame, and each frame after the first only where
  its indices changed (the rest index 255, transparent; the frame cut to the changed rectangle; "leave in place"):
  the background is written once. LZW as the classic `LZWEncoder.java`. Over 9.5 MB (Discord's limit for free
  accounts is 10 MB) it's encoded again smaller (the size goes about with the area), up to 6 times.
- **Clipboard**: the file as Explorer's Copy puts it (`CF_HDROP` with a `DROPFILES` header and wide names, plus
  "Preferred DropEffect" = copy), owned by the game's window (`GetActiveWindow`: with no owner `SetClipboardData`
  fails). Under Wine it reaches the desktop as `text/uri-list` (every character %-escaped). Also the GIF's bytes under
  a registered format named `image/gif`: Wine offers formats named like MIME types to Linux under that name.
  Only Share's **Copy image to clipboard** does this: recording copies nothing.
- **Share** (`ShareWindow.cs`, the window from `StudioUi.OpenShare`): opens when a GIF is made. Built as the help
  window is, from the Settings window's base, frame, inset and the hotkeys popup's X; the Credits button's widgets are
  drawn at -2..1, so they're raised over the frame, and the button sits midway between the inset and the frame's
  bottom rim. The GIF is decoded from the file on a thread (global palette, every frame whole) and played
  into a `Texture2D` at the file's own delays: each frame's time counts from when it was due, frames the frame rate
  can't show are skipped (counted from when each was shown, it ran slow). Esc or the X closes it.
- Status on Preview's hint line while recording and for 10 s after.

## Layout

- `Plugin.cs`: the plugin, the Mods tab switch hooks, `Patches.Install` (idempotent; in the dev scene it rebuilds the
  scene), `HotReload.Run`.
- `DevBoot.cs`: the `-dragonstudio` flag and the `UiStartup.LoadFirstScene` patch.
- `DevScene.cs`: the scene (stage, camera, dragon, animation switching, boot timeline) and `StudioPetItemData`; opened
  by the dev boot or over the game.
- `DesignsTab.cs`: the Designs tab on the customization screen (the grid, wearing per dragon, New design, coming back
  from the studio).
- `GameSession.cs`: opening the studio in place of the level and loading the level again after.
- `GameLooks.cs`: the design on the player's Broad Wing Nadders in the game.
  Per-frame work runs in the plugin's hooks; loading runs as a coroutine on the plugin component.
- `BoneEditor.cs`: bones and their skin, default pose on hover, length and radius, controls, feet on the ground, the
  design and controls files.
- `controls/<Species>.json`: each species' default controls (embedded in the DLL).
- `StudioUi.cs` (mode `Play` is the Preview button): the UI (the top bar and side panels through SodUi; the Texture and Animations pages, the part maker,
  the hint line and the help window still by hand), copies of the game's widgets.
- `Parts.cs`: parts added onto the dragon (placing on the skin, moving, sizing, lengthening), the parts file.
- `PartGizmo.cs`: the selected part's handles (arrows and ball: their meshes, placing and picking them).
- `Painter.cs`: colours, texture maps, the paint file; paints the decals into copies of the maps.
- `Decals.cs`: decals (placing, picking, sizing, the frame, painting into UV space, `decals.json`).
- `Backdrop.cs`: the floor (the slab taken from the game, the stone and grass drawn).
- `Sky.cs`: the sky (drawn here) on the camera.
- `GifRecorder.cs`, `GifEncoder.cs`: Record GIF (frames, the GIF file, the clipboard).
- `ShareWindow.cs`: Share (the GIF decoded and playing, Copy image to clipboard); its window is `StudioUi.OpenShare`.
- `FileDialog.cs`: the system's file chooser (Windows' Open dialog, or GNOME's under Wine).
- **Releasing**: the version in `DragonStudio.csproj` and `Plugin.cs`, a `## <version>` section in `CHANGELOG.md`
  (its release notes), then `git tag v<version> && git push origin v<version>`: the Build workflow
  (`.github/workflows/build.yml`) builds the DLL against the SoDOff client's `DOMain_Data/Managed` and BepInEx
  5.4.23.6's `core` (downloaded, cached; the same `Assembly-CSharp.dll` as the workspace's) and makes the release with
  it. It refuses a tag that doesn't match the version. Every push builds it too (the run's artifact).
- `README.md`: for players (features, install, use, limitations); `docs/*.webp` and `docs/*.jpg` its screenshots
  (the JPGs taken with `ScreenCapture.CaptureScreenshot(path, 2)` in `sod eval`, made JPG with
  `ImageConversion.EncodeToJPG`).
- `docs/editor-ui-mockup.svg`: the first sidebar's mockup; `docs/mockups/studio-layout.html`: the wireframe of the
  current layout (one Shape mode, the selection on the left, the library on the right, the standard handles).
- `tools/export-textures.cs`: texture export (see Textures).
- `PLAN.md`: the project brief.
- `Directory.Build.props`: game, Unity and BepInEx references (shared settings, copied from the other mods; `GameDir`
  and `BepInExDir` build against another install, see README.md);
  `DragonStudio.csproj` adds the Unity modules for animation, bundles, audio, AI, physics, IMGUI and image conversion (PNGs); `tools/` is
  left out of the build (`sod eval` scripts).
