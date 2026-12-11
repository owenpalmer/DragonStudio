using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

internal enum StudioMode
{
    Shape,
    Paint,
    Play,
}

/// <summary>
/// The editor's sidebar, on the left of the screen: mode tabs (Shape / Paint / Play) over a frame with one page per
/// mode. It's made only of copies of the game's own widgets, taken from two windows' prefabs that load in the dev
/// scene without a login: the dragon customisation window (frames, colour picker, item cells) and the Settings window
/// (tabs, toggle rows, buttons, labels). The windows' own scripts never come along (they want a logged-in player's
/// dragon): clicks reach us through NGUI's <see cref="UIEventListener"/>, and the handlers run in the next
/// <see cref="Tick"/> (LateUpdate), once the game's widgets have settled their own state (a toggle flips itself on
/// the same click).
/// </summary>
internal sealed class StudioUi
{
    private const string CustomizationAsset = "RS_DATA/PfUiDragonCustomizationDO.unity3d/PfUiDragonCustomizationDO";
    private const string OptionsAsset = "RS_DATA/PfUiOptionsDO.unity3d/PfUiOptionsDO"; // GameConfig "OptionsAsset"

    // Widgets copied, by path in their prefab.
    private const string BasePath = "Anchor-Center/Bkgs/Sprite",                 // Settings window: dark base,
                         FramePath = "Anchor-Center/Bkgs/DBForeground",          // its metal frame,
                         InsetPath = "Anchor-Center/Bkgs/DBForeground (1)",      // its content inset
                         BoxPath = "Anchor-Center/TabPageGameplay/PfUINamesVisibilitySettings/Bkg_NameVisibilityPanel",
                         BoxRimPath = "Anchor-Center/TabPageGameplay/PfUINamesVisibilitySettings/Bkg_NameVisibilityInset",
                         PickerPath = "Anchor-Center/ColorSelection/ColorPicker",   // customisation: the palette,
                         MarkerPath = "Anchor-Center/ColorSelection/ColorSelector", // its marker,
                         SlotsPath = "Anchor-Center/ColorSelection/CheckBox/",      // Skin / Pattern / Details,
                         ResetColorsPath = "Anchor-Center/ColorSelection/ResetBtn",  // its red Reset,
                         CellPath = "Anchor-Center/Template",                       // an item cell,
                         CellSelectPath = "Anchor-Center/ItemSelect",               // its highlight
                         TabPath = "Anchor-Center/Tabs/TglTabGameplay",
                         ButtonPath = "Anchor-Center/CreditsBtn",
                         TogglePath = "Anchor-Center/TabPageGameplay/PfUINamesVisibilitySettings/BtnYourName",
                         LabelPath = "Anchor-Center/TabPageGameplay/PfUINamesVisibilitySettings/TxtNameSettings/Label";

    // Layout in UI pixels: the game's UI camera shows 768 of them from top to bottom, whatever the window's size.
    // The sidebar's origin is the screen's left middle plus (Margin + Width / 2, 0). It spans 374 (top) to -326:
    // the help line takes the bottom. Pages draw inside the inset: x within ±158, y from 300 to -296.
    private const int Width = 352, Height = 700, TabHeight = 46, Margin = 12;
    private const float Top = 374, TabsY = Top - 20 - TabHeight / 2f, InsetTop = TabsY - TabHeight / 2f, InsetBottom = -310;

    private static readonly Color Gold = new(1f, 0.83f, 0.3f), Faint = new(0.75f, 0.78f, 0.72f);

    private GameObject custom, options; // the loaded prefabs: only copied from
    private GameObject root, holder;
    private readonly Dictionary<StudioMode, GameObject> pages = new();
    private readonly Dictionary<StudioMode, KAToggleButton> tabs = new();
    private readonly Queue<Action> pending = new();
    private int layer;
    private bool pressStartedHere;

    public StudioMode Mode { get; private set; } = StudioMode.Shape;
    public bool ShowBones { get; private set; } = true;

    /// <summary>The mouse is on the sidebar, or a press that started there is still held: the editor and the camera
    /// leave it alone.</summary>
    public bool HasMouse { get; private set; }

    // ------------------------------------------------------------------ loading and building

    public IEnumerator Load()
    {
        yield return LoadPrefab(CustomizationAsset, g => custom = g);
        string optionsAsset = GameConfig.GetKeyData("OptionsAsset");
        yield return LoadPrefab(string.IsNullOrEmpty(optionsAsset) ? OptionsAsset : optionsAsset, g => options = g);
        if (custom == null || options == null)
            yield break;
        try
        {
            Build();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("sidebar: " + e);
        }
    }

    private static IEnumerator LoadPrefab(string path, Action<GameObject> done)
    {
        int cut = path.LastIndexOf('/');
        bool finished = false;
        RsResourceManager.LoadAssetFromBundle(path.Substring(0, cut), path.Substring(cut + 1), (url, ev, progress, obj, data) =>
        {
            if (ev == RsResourceLoadEvent.COMPLETE)
            {
                done(obj as GameObject);
                finished = true;
            }
            else if (ev == RsResourceLoadEvent.ERROR)
            {
                Plugin.Log.LogError("sidebar: couldn't load " + path);
                finished = true;
            }
        }, typeof(GameObject));
        while (!finished)
            yield return null;
    }

    private void Build()
    {
        layer = custom.layer; // the UI camera's layer
        root = new GameObject("DragonStudio UI") { layer = layer };
        root.AddComponent<UIPanel>().depth = 20;
        holder = Child(root.transform, "_building");
        holder.SetActive(false);
        GameObject anchor = Child(root.transform, "Anchor-Left");
        UIAnchor a = anchor.AddComponent<UIAnchor>();
        a.side = UIAnchor.Side.Left;
        a.runOnlyOnce = false;
        Transform side = Child(anchor.transform, "Sidebar").transform;
        side.localPosition = new Vector3(Margin + Width / 2f, 0, 0);

        // The Settings window's backdrop, in its proportions: base, frame 24 x 18 smaller and 8 up, content inset.
        float middle = Top - Height / 2f;
        UISprite frameBase = Sprite(options, BasePath, side, "Base", 0, middle, Width, Height, -30);
        Sprite(options, FramePath, side, "Frame", 0, middle + 8, Width - 24, Height - 18, -29);
        Sprite(options, InsetPath, side, "Inset", 0, (InsetTop + InsetBottom) / 2, Width - 36, Mathf.RoundToInt(InsetTop - InsetBottom), -28);
        // A collider over all of it: clicks on the sidebar's empty parts stay off the dragon.
        BoxCollider block = frameBase.gameObject.AddComponent<BoxCollider>();
        block.size = new Vector3(Width, Height, 1);

        Transform tabRow = Child(side, "Tabs").transform;
        StudioMode[] modes = { StudioMode.Shape, StudioMode.Paint, StudioMode.Play };
        for (int i = 0; i < modes.Length; i++)
        {
            StudioMode mode = modes[i];
            tabs[mode] = Tab(tabRow, "Tab" + mode, (i - 1) * 104, TabsY, 100, TabHeight, mode.ToString(), 24, down: true, () => SetMode(mode));
        }
        foreach (StudioMode mode in modes)
            pages[mode] = Child(side, mode + "Page");
        BuildShape(pages[StudioMode.Shape].transform);
        BuildPaint(pages[StudioMode.Paint].transform);
        BuildPlay(pages[StudioMode.Play].transform);
        BuildOverlay();
        SetMode(Mode);
    }

    // ------------------------------------------------------------------ the bone label and the help line

    private Transform boneTag;
    private UILabel boneTagText, helpText;
    private UISprite boneTagBack, helpBack;
    private string shownTag, shownHelp;

    private void BuildOverlay()
    {
        // The label of the bone under the mouse: game text on a dark panel (the Settings window's inset sprite).
        boneTag = Child(root.transform, "BoneLabel").transform;
        boneTagBack = Sprite(options, InsetPath, boneTag, "Back", 0, 0, 100, 56, 30);
        boneTagText = Label(boneTag, "Text", 0, 0, 600, 52, 18, "");
        boneTagText.depth = 31;
        boneTagText.overflowMethod = UILabel.Overflow.ResizeFreely;
        boneTag.gameObject.SetActive(false);

        // The help line along the bottom, on the same panel sprite.
        GameObject bottom = Child(root.transform, "Anchor-Bottom");
        UIAnchor a = bottom.AddComponent<UIAnchor>();
        a.side = UIAnchor.Side.Bottom;
        a.runOnlyOnce = false;
        helpBack = Sprite(options, InsetPath, bottom.transform, "HelpBack", 0, 26, 1200, 48, 30);
        helpText = Label(bottom.transform, "Help", 0, 26, 1160, 40, 17, "", Faint);
        helpText.depth = 31;
        helpText.maxLineCount = 2;
    }

    private void RefreshOverlay()
    {
        Camera cam = NGUITools.FindCameraForLayer(layer);
        if (cam == null)
            return;
        // The UI is 768 units tall, so as wide as the screen's aspect says.
        int wide = Mathf.RoundToInt(768f * Screen.width / Screen.height);
        if (helpBack.width != wide + 8)
        {
            helpBack.width = wide + 8;
            helpText.width = wide - 40;
        }
        string help = Mode switch
        {
            StudioMode.Shape => "hover the dragon: default pose  ·  click empty space: animation  ·  drag along a bone: length  ·  " +
                                "scroll on a bone: radius  ·  R: reset bone  ·  Ctrl+R: reset all  ·  M: mirror  ·  ",
            StudioMode.Paint => "drag on the palette: the slot's colour  ·  click a map, then Save, Replace or Original  ·  ",
            _ => "Space / Backspace: next / previous animation  ·  ",
        } + "right drag: orbit  ·  middle drag: pan  ·  wheel: zoom  ·  F: frame the dragon";
        if (help != shownHelp)
        {
            shownHelp = help;
            SetText(helpText, help);
        }

        if (DevScene.Editor == null || !DevScene.Editor.HoverLabel(out string name, out string values, out Vector2 at))
        {
            boneTag.gameObject.SetActive(false);
            return;
        }
        boneTag.gameObject.SetActive(true);
        string tag = "[FFD34D]" + name + "[-]   " + values;
        if (tag != shownTag)
        {
            shownTag = tag;
            SetText(boneTagText, tag);
            boneTagBack.width = Mathf.RoundToInt(boneTagText.printedSize.x) + 28;
        }
        // Up and to the right of the bone's middle, kept on screen.
        float px = Screen.height / 768f, w = boneTagBack.width * px;
        float x = Mathf.Min(at.x + 40 * px + w / 2, Screen.width - w / 2 - 6 * px), y = Mathf.Min(at.y + 60 * px, Screen.height - 36 * px);
        Vector3 world = cam.ScreenToWorldPoint(new Vector3(x, y, 0));
        boneTag.position = new Vector3(world.x, world.y, boneTag.position.z);
    }

    private void SetMode(StudioMode mode)
    {
        Mode = mode;
        foreach (var page in pages)
            page.Value.SetActive(page.Key == mode);
        tabs[mode].SetChecked(true);
    }

    // ------------------------------------------------------------------ per frame

    public void Tick()
    {
        if (root == null)
            return;
        GameObject hovered = UICamera.hoveredObject;
        bool over = hovered != null && hovered.transform.IsChildOf(root.transform);
        bool down = Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2);
        bool held = Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2);
        if (down)
            pressStartedHere = over;
        HasMouse = held ? pressStartedHere : over;

        while (pending.Count > 0)
        {
            Action action = pending.Dequeue();
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("sidebar: " + e);
            }
        }
        if (Mode == StudioMode.Shape)
            RefreshShape();
        if (Mode == StudioMode.Paint)
            TickPaint();
        RefreshPlay();
        RefreshTicks();
        RefreshOverlay();
    }

    // ------------------------------------------------------------------ Shape

    private UILabel boneTitle, boneInfo;
    private KAToggleButton mirrorToggle;
    private KAButton resetBone;

    private void BuildShape(Transform page)
    {
        Box(page, "BoneBox", 0, 232, Width - 64, 112);
        boneTitle = Label(page, "BoneName", 0, 254, Width - 84, 40, 26, "");
        boneInfo = Label(page, "BoneInfo", 0, 212, Width - 84, 48, 20, "", Faint);
        mirrorToggle = Toggle(page, "Mirror", 0, 132, Width - 64, 54, "Mirror left / right", true,
            on => { if (DevScene.Editor != null) DevScene.Editor.Mirror = on; });
        Toggle(page, "ShowBones", 0, 72, Width - 64, 54, "Show bones", ShowBones, on => ShowBones = on);
        resetBone = Button(page, "ResetBone", -74, -4, 140, 50, "Reset bone", 22, () => DevScene.Editor?.ResetSelected());
        Button(page, "ResetAll", 74, -4, 140, 50, "Reset all", 22, () => DevScene.Editor?.ResetAll());
        Label(page, "Hints", 0, -168, Width - 84, 190, 19,
            "Hover the dragon: default pose\nClick empty space: animation\nDrag along a bone: its length\n" +
            "Scroll on a bone: its radius\nR: reset bone   M: mirror", Faint);
    }

    private string shownBone;

    private void RefreshShape()
    {
        BoneEditor editor = DevScene.Editor;
        if (editor == null)
            return;
        string title = editor.HasSelection ? editor.SelectedLabel : "Click a bone";
        string info = editor.HasSelection
            ? $"length ×{F(editor.SelectedLength)}    radius ×{F(editor.SelectedRadius)}" +
              (editor.Mirror && editor.SelectedHasTwin ? "\nand the other side" : "")
            : "to pick it here";
        if (title + info != shownBone)
        {
            shownBone = title + info;
            SetText(boneTitle, title);
            SetText(boneInfo, info);
            resetBone.SetDisabled(!editor.HasSelection);
        }
        if (mirrorToggle.IsChecked() != editor.Mirror) // M on the keyboard
            mirrorToggle.SetChecked(editor.Mirror);
    }

    private static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ Paint

    private static readonly string[] SlotButtons = { "SkinColorBtn", "PatternColorBtn", "DetailColorBtn" };
    private UITexture palette;
    private Transform marker;
    private readonly KAToggleButton[] slotButtons = new KAToggleButton[3];
    private readonly UIWidget[] swatches = new UIWidget[3];
    private int slot;
    private bool picking, picked, markerPlaced;
    private Color32[] palettePixels;

    private void BuildPaint(Transform page)
    {
        // The customisation window's colour picker, as it is there, a little smaller.
        Transform colours = Child(page, "Colours").transform;
        colours.localPosition = new Vector3(0, 208, 0);
        colours.localScale = Vector3.one * 0.82f;
        GameObject picker = Copy(custom, PickerPath, colours, "Palette", 0, 0);
        palette = picker.transform.Find("Background").GetComponent<UITexture>();
        UIEventListener.Get(picker).onPress += (_, down) => picking = down;
        marker = Copy(custom, MarkerPath, colours, "Marker", 0, 20).transform;
        Transform slotRow = Child(colours, "Slots").transform;
        for (int i = 0; i < 3; i++)
        {
            int s = i;
            GameObject b = Copy(custom, SlotsPath + SlotButtons[i], slotRow, Painter.Slots[i], -132 + i * 84, -110);
            slotButtons[i] = b.GetComponent<KAToggleButton>();
            slotButtons[i]._Grouped = true;
            swatches[i] = b.transform.Find("Background").GetComponent<UIWidget>();
            OnClick(b, () => SelectSlot(s));
        }
        GameObject reset = Copy(custom, ResetColorsPath, colours, "ResetColours", 134, -106);
        OnClick(reset, () =>
        {
            DevScene.Painter?.ResetColors();
            PlaceMarker();
        });
        // The slot's colour or an image (one from the Textures folder, laid out by the body's UVs like the maps).
        slotImageToggle = Toggle(page, "SlotImage", 0, 58, Width - 64, 42, "", false, _ =>
        {
            if (DevScene.Painter?.HasSlotImage(slot) == true)
                DevScene.Painter.ClearSlotImage(slot);
            else
                ShowFiles(true, slot);
        });
        SelectSlot(0);
        BuildMaps(page);
    }

    private KAToggleButton slotImageToggle;

    // ------------------------------------------------------------------ Paint: texture maps

    private const float MapsY = -38;
    private readonly UITexture[] mapTextures = new UITexture[4];
    private Transform cellSelect;
    private Map map = Map.Colours;
    private UILabel mapStatus;
    private KAButton restoreMap;
    private Transform fileList;
    private string note; // "Saved ..." until another map is picked

    private void BuildMaps(Transform page)
    {
        Label(page, "MapsTitle", 0, 16, Width - 84, 30, 22, "Texture maps");
        Transform cells = Child(page, "Maps").transform;
        for (int i = 0; i < 4; i++)
        {
            Map m = (Map)i;
            float x = -114 + i * 76;
            GameObject cell = Copy(custom, CellPath, cells, "Map" + m, x, MapsY, g =>
            {
                // An item cell without its item's extras (price, lock, quantity...) or its rarity script.
                foreach (Transform c in g.transform.Cast<Transform>().ToList())
                    if (c.name != "Background" && c.name != "TemplateBkg")
                        Object.DestroyImmediate(c.gameObject);
                foreach (MonoBehaviour b in g.GetComponents<MonoBehaviour>())
                    if (b is not KAWidget)
                        Object.DestroyImmediate(b);
                g.transform.localScale = Vector3.one * 0.6f;
            });
            mapTextures[i] = cell.transform.Find("Background").GetComponent<UITexture>();
            mapTextures[i].enabled = true;
            Label(cells, "MapName" + m, x, MapsY - 46, 76, 24, 16, m.ToString(), Faint);
            OnClick(cell, () => SelectMap(m));
        }
        cellSelect = Copy(custom, CellSelectPath, cells, "Selected", 0, MapsY, g => g.transform.localScale = Vector3.one * 0.6f).transform;
        Button(page, "SaveMap", -104, -126, 98, 40, "Save", 19, SaveMap);
        Button(page, "ReplaceMap", 0, -126, 98, 40, "Replace", 19, ToggleFiles);
        restoreMap = Button(page, "RestoreMap", 104, -126, 98, 40, "Original", 19, () =>
        {
            DevScene.Painter?.Restore(map);
            note = null;
        });
        mapStatus = Label(page, "MapStatus", 0, -170, Width - 84, 40, 16, "", Faint);
        fileList = Child(page, "Files").transform;
        SelectMap(map);
    }

    private void SelectMap(Map m)
    {
        map = m;
        note = null;
        cellSelect.localPosition = new Vector3(-114 + (int)m * 76, MapsY, cellSelect.localPosition.z);
        ShowFiles(false);
    }

    private void SaveMap()
    {
        if (DevScene.Painter == null)
            return;
        string path = DevScene.Painter.SaveMap(map);
        note = "Saved " + System.IO.Path.GetFileName(path);
        ShowFiles(false);
    }

    private void ToggleFiles() => ShowFiles(fileList.childCount == 0 || fileSlot >= 0);

    private int fileSlot = -1; // the file list is for: a slot's image, or (-1) the selected map

    /// <summary>The images in the Textures folder, newest first (six at most), as buttons under the maps; for the
    /// selected map, or for slot <paramref name="forSlot"/>.</summary>
    private void ShowFiles(bool show, int forSlot = -1)
    {
        foreach (Transform c in fileList.Cast<Transform>().ToList())
            Object.Destroy(c.gameObject);
        fileList.DetachChildren();
        if (!show)
        {
            if (fileSlot >= 0 && note != null && note.StartsWith("Use which"))
                note = null;
            fileSlot = -1;
            return;
        }
        fileSlot = forSlot;
        List<string> files = Painter.Images();
        if (files.Count == 0)
        {
            note = "No images yet: Save one, or put PNGs in BepInEx/config/DragonStudio/Textures";
            return;
        }
        note = "Use which image for " + (fileSlot >= 0 ? Painter.Slots[fileSlot] : map.ToString()) + "?";
        for (int i = 0; i < Math.Min(6, files.Count); i++)
        {
            string file = files[i];
            Button(fileList, "File" + i, i % 2 == 0 ? -76 : 76, -210 - i / 2 * 38, 148, 34, System.IO.Path.GetFileName(file), 15, () =>
            {
                Painter painter = DevScene.Painter;
                bool ok = painter != null && (fileSlot >= 0 ? painter.SetSlotImage(fileSlot, file) : painter.Replace(map, file));
                note = ok ? null : "Couldn't read that image";
                ShowFiles(false);
            });
        }
    }

    private string shownMapStatus;

    private void RefreshMaps(Painter painter)
    {
        for (int i = 0; i < 4; i++)
        {
            Texture t = painter.Preview((Map)i);
            if (mapTextures[i].mainTexture != t)
                mapTextures[i].mainTexture = t;
        }
        string status = note ?? (painter.IsReplaced(map)
            ? System.IO.Path.GetFileName(painter.ReplacedFile(map)) + ": reloads when the file changes" +
              (map == Map.Colours ? "\nThe colours don't apply over it" : "")
            : map switch
            {
                Map.Colours when Enumerable.Range(0, 3).Any(painter.HasSlotImage) =>
                    string.Join(", ", Enumerable.Range(0, 3).Where(painter.HasSlotImage)
                        .Select(i => Painter.Slots[i] + ": " + System.IO.Path.GetFileName(painter.SlotFile(i))).ToArray()) +
                    "\nBaked into one map, reloads when a file changes",
                Map.Colours => "The detail map tinted by your colours, where the mask says",
                Map.Detail => "The game's: grey where your colours go",
                Map.Mask => "The game's: black Skin, green Pattern, blue Details, red untinted",
                _ => "The game's",
            });
        if (status != shownMapStatus)
        {
            shownMapStatus = status;
            SetText(mapStatus, status);
            restoreMap.SetDisabled(!painter.IsReplaced(map));
        }
    }

    private void SelectSlot(int s)
    {
        slot = s;
        slotButtons[s].SetChecked(true);
        slotImageToggle?.SetText(Painter.Slots[s] + ": use an image");
        if (fileSlot >= 0)
            ShowFiles(false);
        PlaceMarker();
    }

    private void TickPaint()
    {
        Painter painter = DevScene.Painter;
        if (painter == null || palette == null)
            return;
        for (int i = 0; i < 3; i++)
            if (swatches[i].color != painter.GetColor(i))
                swatches[i].color = painter.GetColor(i);
        RefreshMaps(painter);
        if (slotImageToggle.IsChecked() != painter.HasSlotImage(slot)) // it shows the slot's state, whatever was clicked
            slotImageToggle.SetChecked(painter.HasSlotImage(slot));
        if (!markerPlaced)
            PlaceMarker();
        if (picking && Input.GetMouseButton(0))
        {
            painter.SetColor(slot, Pick(), save: false);
            picked = true;
        }
        else
        {
            picking = false;
            if (picked) // released: save once
            {
                picked = false;
                painter.Save();
            }
        }
    }

    /// <summary>The palette's colour under the mouse, as the customisation window reads it; the marker goes there.</summary>
    private Color Pick()
    {
        Camera cam = NGUITools.FindCameraForLayer(layer);
        Vector3[] c = palette.worldCorners; // bottom left, top left, top right, bottom right
        Vector3 bl = cam.WorldToScreenPoint(c[0]), tr = cam.WorldToScreenPoint(c[2]);
        Vector2 m = Input.mousePosition;
        float u = Mathf.Clamp01((m.x - bl.x) / (tr.x - bl.x)), v = Mathf.Clamp01((m.y - bl.y) / (tr.y - bl.y));
        marker.position = new Vector3(Mathf.Lerp(c[0].x, c[2].x, u), Mathf.Lerp(c[0].y, c[2].y, v), marker.position.z);
        return ((Texture2D)palette.mainTexture).GetPixelBilinear(u, v);
    }

    /// <summary>The marker on the palette's colour nearest the slot's (as the window does when switching slots).</summary>
    private void PlaceMarker()
    {
        Painter painter = DevScene.Painter;
        if (painter == null || palette?.mainTexture is not Texture2D tex)
            return;
        palettePixels ??= tex.GetPixels32();
        Color32 want = painter.GetColor(slot);
        int best = 0, bestD = int.MaxValue;
        for (int i = 0; i < palettePixels.Length; i++)
        {
            Color32 p = palettePixels[i];
            int dr = p.r - want.r, dg = p.g - want.g, db = p.b - want.b, d = dr * dr + dg * dg + db * db;
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        float u = (best % tex.width + 0.5f) / tex.width, v = (best / tex.width + 0.5f) / tex.height;
        Vector3[] c = palette.worldCorners;
        marker.position = new Vector3(Mathf.Lerp(c[0].x, c[2].x, u), Mathf.Lerp(c[0].y, c[2].y, v), marker.position.z);
        markerPlaced = true;
    }

    // ------------------------------------------------------------------ Play

    private static readonly string[] Categories = { "Idle", "Ground", "Flight", "Actions", "Moods" };
    private readonly Dictionary<string, GameObject> clipLists = new();
    private readonly Dictionary<string, KAToggleButton> categoryTabs = new();
    private readonly Dictionary<string, KAButton> clipButtons = new();
    private readonly Dictionary<UIWidget, Color> clipColors = new(); // the buttons' sprites' own colours
    private Transform playPage;
    private string category = "Idle", shownClip;
    private KAToggleButton loopToggle;

    private void BuildPlay(Transform page)
    {
        playPage = page;
        Transform column = Child(page, "Categories").transform;
        for (int i = 0; i < Categories.Length; i++)
        {
            string c = Categories[i];
            categoryTabs[c] = Tab(column, "Cat" + c, -112, 272 - i * 54, 84, 46, c, 18, down: false, () => ShowCategory(c));
        }
        loopToggle = Toggle(page, "Loop", 0, -264, Width - 64, 50, "Loop", DevScene.Loop, on => DevScene.SetLoop(on));
        BuildClipLists();
        ShowCategory(category);
    }

    /// <summary>One button per clip, in its category's column (the clips arrive with the dragon).</summary>
    private void BuildClipLists()
    {
        if (playPage == null || DevScene.Clips.Count == 0 || clipButtons.Count > 0)
            return;
        foreach (string c in Categories)
            clipLists[c] = Child(playPage, "Clips" + c);
        var byCategory = DevScene.Clips.Select((clip, index) => (clip, index)).GroupBy(x => Category(x.clip));
        foreach (var group in byCategory)
        {
            int row = 0;
            foreach (var (clip, index) in group.OrderBy(x => x.clip))
            {
                KAButton b = Button(clipLists[group.Key].transform, "Clip" + clip, 50, 278 - row++ * 44, 196, 40, Pretty(clip), 20,
                    () => DevScene.Play(DevScene.Pet, index));
                clipButtons[clip] = b;
                foreach (UIWidget w in b.GetComponentsInChildren<UISprite>(true))
                    clipColors[w] = w.color;
            }
        }
        ShowCategory(category);
    }

    private void ShowCategory(string c)
    {
        category = c;
        foreach (var list in clipLists)
            list.Value.SetActive(list.Key == c);
        if (categoryTabs.TryGetValue(c, out KAToggleButton tab))
            tab.SetChecked(true);
    }

    private void RefreshPlay()
    {
        BuildClipLists();
        if (loopToggle != null && loopToggle.IsChecked() != DevScene.Loop)
            loopToggle.SetChecked(DevScene.Loop);
        string clip = DevScene.Clip;
        if (clip == shownClip)
            return;
        // The playing clip's button: gold rim, lighter fill.
        foreach (var b in clipButtons)
            foreach (UISprite w in b.Value.GetComponentsInChildren<UISprite>(true))
                w.color = b.Key != clip ? clipColors[w] : w.name == "Backing" ? Gold : Color.Lerp(clipColors[w], Gold, 0.45f);
        shownClip = clip;
        if (clipButtons.ContainsKey(clip)) // Space / Backspace: follow the clip to its category
            ShowCategory(Category(clip));
    }

    internal static string Category(string clip)
    {
        if (clip.StartsWith("Fly") || clip.StartsWith("Banking") || clip.StartsWith("Dive") || clip.StartsWith("GainingAltitude"))
            return "Flight";
        if (clip.StartsWith("Idle") || clip == "LabIdle" || clip == "PhotoPose")
            return "Idle";
        if (Regex.IsMatch(clip, "^(Walk|Run|Jump|Land|Duck|Swim|Pounce)"))
            return "Ground";
        if (Regex.IsMatch(clip, "Celebrate|Excited|Approval|Negative|Refuse|Happy|Sad"))
            return "Moods";
        return "Actions";
    }

    /// <summary>"FlyForwardBoostFlap" → "Fly forward boost flap", "Attack01" → "Attack 1".</summary>
    private static string Pretty(string clip)
    {
        string s = Regex.Replace(clip, "(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9])(?=[A-Z])", " ");
        s = Regex.Replace(s, " 0*([0-9]+)", " $1");
        string[] words = s.Split(' ');
        for (int i = 1; i < words.Length; i++)
            if (words[i].Length > 1 && !words[i].All(char.IsUpper)) // keep "TP"
                words[i] = words[i].ToLowerInvariant();
        return string.Join(" ", words);
    }

    // ------------------------------------------------------------------ widgets (copies of the game's)

    private GameObject Child(Transform parent, string name)
    {
        GameObject go = new(name) { layer = layer };
        go.transform.SetParent(parent, false);
        return go;
    }

    /// <summary>A copy of a prefab's widget, fitted by <paramref name="fit"/> while it's inactive (before its scripts
    /// wake up and cache their position), then placed under <paramref name="parent"/>.</summary>
    private GameObject Copy(GameObject prefab, string path, Transform parent, string name, float x, float y, Action<GameObject> fit = null)
    {
        Transform source = prefab.transform.Find(path) ?? throw new Exception($"no {path} in {prefab.name}");
        GameObject go = Object.Instantiate(source.gameObject, holder.transform, false);
        go.name = name;
        go.SetActive(true);
        go.transform.localPosition = new Vector3(x, y, 0);
        go.transform.localScale = Vector3.one;
        fit?.Invoke(go);
        foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
            t.gameObject.layer = layer;
        go.transform.SetParent(parent, false);
        if (go.GetComponent<KAWidget>() is { } w)
        {
            w._TooltipInfo = new KATooltipInfo();
            if (w is KAToggleButton toggle)
                toggle._CheckedTooltipInfo = new KATooltipInfo();
            w.SetVisibility(true);
        }
        return go;
    }

    private UISprite Sprite(GameObject prefab, string path, Transform parent, string name, float x, float y, int w, int h, int depth)
    {
        UISprite s = Copy(prefab, path, parent, name, x, y).GetComponent<UISprite>();
        s.pivot = UIWidget.Pivot.Center; // NGUI moves a widget to keep it in place when its pivot changes: put it back
        s.transform.localPosition = new Vector3(x, y, 0);
        s.width = w;
        s.height = h;
        s.depth = depth;
        s.enabled = true;
        return s;
    }

    private UILabel Label(Transform parent, string name, float x, float y, int w, int h, int size, string text, Color? color = null)
    {
        UILabel l = Copy(options, LabelPath, parent, name, x, y).GetComponent<UILabel>();
        l.width = w;
        l.height = h;
        l.fontSize = size;
        l.overflowMethod = UILabel.Overflow.ShrinkContent;
        l.depth = 5;
        l.enabled = true;
        if (color is { } c)
            l.color = c;
        SetText(l, text);
        return l;
    }

    private static void SetText(UILabel label, string text)
    {
        label.textID = 0; // a text id would re-localise it
        label.text = text;
        label.ResetEnglishText();
    }

    /// <summary>Resizes a copied button: its sliced sprites and labels grow or shrink with the collider; icons stay.</summary>
    private static void Fit(GameObject go, int w, int h, int fontSize)
    {
        BoxCollider box = go.GetComponent<BoxCollider>();
        Vector2 old = box.size;
        int dw = Mathf.RoundToInt(w - old.x), dh = Mathf.RoundToInt(h - old.y);
        foreach (UIWidget widget in go.GetComponentsInChildren<UIWidget>(true))
        {
            if (widget is UILabel label)
            {
                label.width = Mathf.Max(20, w - 36);
                label.fontSize = fontSize;
                label.overflowMethod = UILabel.Overflow.ShrinkContent;
                label.maxLineCount = 1;
            }
            else if (widget is UISprite { type: UIBasicSprite.Type.Sliced })
            {
                widget.width = Mathf.Max(8, widget.width + dw);
                widget.height = Mathf.Max(8, widget.height + dh);
            }
        }
        box.size = new Vector3(w, h, box.size.z);
    }

    /// <summary>A brown oval button (Settings: Credits).</summary>
    private KAButton Button(Transform parent, string name, float x, float y, int w, int h, string text, int fontSize, Action onClick)
    {
        GameObject go = Copy(options, ButtonPath, parent, name, x, y, g => Fit(g, w, h, fontSize));
        KAButton b = go.GetComponent<KAButton>();
        b.SetText(text);
        OnClick(go, onClick);
        return b;
    }

    /// <summary>A tab (Settings: Gameplay). Siblings form a radio group. The game's tabs stand in a column, and their
    /// background fades out to the right, into the page beside them; <paramref name="down"/> turns that fade
    /// downwards, for a row of tabs over the page.</summary>
    private KAToggleButton Tab(Transform parent, string name, float x, float y, int w, int h, string text, int fontSize, bool down, Action onClick)
    {
        GameObject go = Copy(options, TabPath, parent, name, x, y, g =>
        {
            foreach (Transform c in g.transform)
                c.localPosition = new Vector3(0, 0, c.localPosition.z);
            UIWidget bg = g.transform.Find("Background").GetComponent<UIWidget>();
            bg.pivot = UIWidget.Pivot.Left; // its opaque side
            if (down)
            {
                bg.transform.localPosition = new Vector3(0, h / 2f, 0);
                bg.transform.localRotation = Quaternion.Euler(0, 0, -90);
                bg.width = h + 10;
                bg.height = w;
            }
            else
            {
                bg.transform.localPosition = new Vector3(-w / 2f, 0, 0);
                bg.width = w + 14;
                bg.height = h;
            }
            UILabel label = g.GetComponentInChildren<UILabel>(true);
            label.width = w - 12;
            label.height = h - 8;
            label.fontSize = fontSize;
            label.overflowMethod = UILabel.Overflow.ShrinkContent;
            BoxCollider box = g.GetComponent<BoxCollider>();
            box.size = new Vector3(w, h, box.size.z);
            box.center = Vector3.zero;
        });
        KAToggleButton t = go.GetComponent<KAToggleButton>();
        t._Grouped = true;
        t.SetText(text);
        OnClick(go, onClick);
        return t;
    }

    /// <summary>A toggle row with a tick (Settings: Gameplay > Name Visibility > Your Name).</summary>
    private KAToggleButton Toggle(Transform parent, string name, float x, float y, int w, int h, string text, bool on, Action<bool> changed)
    {
        GameObject go = Copy(options, TogglePath, parent, name, x, y, g =>
        {
            g.transform.Find("IcoPlayerName")?.gameObject.SetActive(false);
            UIWidget bg = g.transform.Find("Background").GetComponent<UIWidget>();
            bg.width = w;
            bg.height = h;
            UILabel label = g.GetComponentInChildren<UILabel>(true);
            label.transform.localPosition = new Vector3(-20, 0, label.transform.localPosition.z);
            label.width = w - 80;
            label.fontSize = 22;
            label.overflowMethod = UILabel.Overflow.ShrinkContent;
            Transform tick = g.transform.Find("IcoCheckmark");
            tick.localPosition = new Vector3(w / 2f - 30, 0, tick.localPosition.z);
            BoxCollider box = g.GetComponent<BoxCollider>();
            box.size = new Vector3(w, h, box.size.z);
            box.center = Vector3.zero;
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true; // widgets of a closed popup come disabled
        });
        KAToggleButton t = go.GetComponent<KAToggleButton>();
        t._Grouped = false;
        t.SetText(text);
        t.SetChecked(on);
        ticks[t] = go.transform.Find("IcoCheckmark").GetComponent<UISprite>();
        OnClick(go, () => changed(t.IsChecked()));
        return t;
    }

    // The Settings window's own script shows a toggle's state by swapping its tick's sprite: so do we, every frame.
    private readonly Dictionary<KAToggleButton, UISprite> ticks = new();

    private void RefreshTicks()
    {
        foreach (var tick in ticks)
        {
            string sprite = tick.Key.IsChecked() ? "AniDWDragonsBaseTeammateSelectedSelected" : "AniDWDragonsBaseTeammateSelectedIdle";
            if (tick.Value.spriteName != sprite)
                tick.Value.spriteName = sprite;
        }
    }

    /// <summary>A framed box for a group (Settings: Gameplay > Name Visibility's panel).</summary>
    private void Box(Transform parent, string name, float x, float y, int w, int h)
    {
        Sprite(options, BoxRimPath, parent, name + "Rim", x, y, w + 7, h + 5, -21);
        Sprite(options, BoxPath, parent, name, x, y, w, h, -20);
    }

    private void OnClick(GameObject go, Action action) => UIEventListener.Get(go).onClick += _ => pending.Enqueue(action);
}
