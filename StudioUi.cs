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

/// <summary>Shape mode's two tabs: the bones (lengths, radii, controls) and parts added on.</summary>
internal enum ShapeTab
{
    Bones,
    Parts,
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
                         CellPath = "Anchor-Center/Template",                       // an item cell,
                         CellSelectPath = "Anchor-Center/ItemSelect",               // its highlight
                         TabPath = "Anchor-Center/Tabs/TglTabGameplay",
                         ButtonPath = "Anchor-Center/CreditsBtn",
                         TogglePath = "Anchor-Center/TabPageGameplay/PfUINamesVisibilitySettings/BtnYourName",
                         LabelPath = "Anchor-Center/TabPageGameplay/PfUINamesVisibilitySettings/TxtNameSettings/Label";

    // Layout in UI pixels: the game's UI camera shows 768 of them from top to bottom, whatever the window's size.
    // The sidebar's origin is the screen's left middle plus (Margin + Width / 2, 0). It spans 374 (top) to -326. Pages draw inside the inset: x within ±158, y from 300 to -296.
    private const int Width = 352, Height = 700, Margin = 12;
    private const float Top = 374, InsetTop = Top - 16, InsetBottom = -310;

    private static readonly Color Gold = new(1f, 0.83f, 0.3f), Faint = new(0.75f, 0.78f, 0.72f);

    private GameObject custom, options; // the loaded prefabs: only copied from
    private GameObject root, holder;
    private readonly Dictionary<StudioMode, GameObject> pages = new();
    private readonly Dictionary<StudioMode, KAButton> modeButtons = new();
    private readonly Queue<Action> pending = new();
    private int layer;

    /// <summary>The sidebar's layer over the game (unused by the game): the game's UI camera draws only this then.</summary>
    public const int Layer = 20;
    private bool pressStartedHere;

    public StudioMode Mode { get; private set; } = StudioMode.Shape;
    public bool ShowBones { get; private set; } = true;

    /// <summary>The mouse is on the sidebar, or a press that started there is still held: the editor and the camera
    /// leave it alone.</summary>
    public bool HasMouse { get; private set; }

    /// <summary>Is this screen point on the sidebar? (The UI is 768 units tall: the sidebar is Margin + Width wide.)</summary>
    public bool Covers(Vector2 screen) => root != null && screen.x <= (Margin + Width) * Screen.height / 768f;

    /// <summary>The sidebar's right edge, in pixels from the screen's left (0 without it): the view is what's right of it.</summary>
    public float PanelRight => root != null && root.activeInHierarchy ? (Margin + Width) * Screen.height / 768f : 0;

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
        // Over the game, a layer of its own (the game's UI camera draws only that one then); in the dev boot, the UI
        // camera's own layer.
        layer = GameSession.Active ? Layer : custom.layer;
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

        StudioMode[] modes = { StudioMode.Shape, StudioMode.Paint, StudioMode.Play };
        foreach (StudioMode mode in modes)
            pages[mode] = Child(side, mode + "Page");
        BuildModeBar(modes);
        BuildShape(pages[StudioMode.Shape].transform);
        BuildPaint(pages[StudioMode.Paint].transform);
        BuildPlay(pages[StudioMode.Play].transform);
        BuildHelp();
        if (GameSession.Active)
            BuildBackButton();
        SetMode(Mode);
    }

    /// <summary>Over the game: Back to game, top right.</summary>
    private void BuildBackButton()
    {
        GameObject corner = Child(root.transform, "Anchor-TopRight");
        UIAnchor a = corner.AddComponent<UIAnchor>();
        a.side = UIAnchor.Side.TopRight;
        a.runOnlyOnce = false;
        Button(corner.transform, "BackToGame", -120, -40, 200, 54, "Back to game", 22, DevScene.RequestClose);
    }

    // ------------------------------------------------------------------ help: a ? button and its window

    // The journal's help button (its atlas, through a sprite of the customization window's that uses it).
    private const string HelpSpritePath = "UiCategoryMenu/Anchor-Center/Panel (Non-Clipped)/HScrollBar/ArrowLeft/Background";
    private const string HelpUp = "BtnDWDragonsJournalHelpUp", HelpLit = "BtnDWDragonsJournalHelpHighlight", HelpDown = "BtnDWDragonsJournalHelpDown";
    private const int HelpW = 1040, HelpH = 700, HelpRow = 22, HelpHeaderRow = 32;
    private const float HelpKeyWidth = 220, HelpTextWidth = 250, HelpColumnGap = 40;

    private GameObject helpWindow;
    private UISprite helpButton;

    /// <summary>The help window is open (the editors leave the keys alone then).</summary>
    public bool HelpOpen => helpWindow != null && helpWindow.activeSelf;

    // Each section: its title, then rows of what you do and what it does.
    private static readonly (string Title, (string Key, string Does)[] Rows)[] HelpLeft =
    {
        ("Camera", new[]
        {
            ("Right drag", "Orbit"),
            ("Middle drag", "Pan"),
            ("Wheel", "Zoom"),
            ("F", "Focus on the selected bone or part (nothing selected: the dragon)"),
        }),
        ("Shape: Bones", new[]
        {
            ("Hover the dragon", "It holds its default pose"),
            ("Click empty space", "Back to its animation"),
            ("Drag a bone", "Its length"),
            ("Wheel on a bone", "Its thickness"),
            ("Drag or wheel a control", "Its size, with its whole branch"),
            ("Double-click a control", "Edit its bones (Esc: back out)"),
            ("R", "Reset what's under the mouse"),
            ("Ctrl+R", "Reset everything"),
            ("M", "Mirror left / right on or off"),
        }),
        ("Saving", new[]
        {
            ("Automatic", "Per species, as you go"),
            ("Back to game", "Broad Wing Nadders wear it"),
            ("", "Only you see it: not online"),
        }),
    };

    private static readonly (string Title, (string Key, string Does)[] Rows)[] HelpRight =
    {
        ("Shape: Parts", new[]
        {
            ("Drag a shape in", "Add it to the dragon"),
            ("Click a part", "Select it: its arrows appear"),
            ("Drag part / base arrow", "Move it over the skin"),
            ("Drop it off the dragon", "It goes back where it was"),
            ("Drag the tip arrow", "Longer or shorter"),
            ("Wheel, selected part", "Its size"),
            ("Delete", "Remove the selected part"),
            ("M / Mirror left / right", "The selected part's twin on or off"),
        }),
        ("Shape: Parts > Add new part", new[]
        {
            ("Point at the dragon", "What a bone moves lights up"),
            ("", "(its branch: upper arm = wing)"),
            ("Click", "Take it: it stands on a ball"),
            ("Save part", "A new shape to drag on"),
            ("Esc", "Cancel"),
        }),
        ("Texture", new[]
        {
            ("Slot, then palette", "Skin, Pattern, Details colours"),
            ("Change…", "Your own PNG for a map"),
            ("", "It reloads when you save the file"),
            ("Use default", "The game's own map again"),
        }),
        ("Animations", new[]
        {
            ("Click an animation", "Play it"),
            ("Space / Backspace", "Next / previous"),
        }),
    };

    /// <summary>The ? button, bottom right (the journal's help button), and the window it opens: the Settings window's
    /// backdrop, the hotkeys popup's close button, and what each mouse move and key does.</summary>
    private void BuildHelp()
    {
        GameObject corner = Child(root.transform, "Anchor-BottomRight");
        UIAnchor a = corner.AddComponent<UIAnchor>();
        a.side = UIAnchor.Side.BottomRight;
        a.runOnlyOnce = false;
        helpButton = Sprite(custom, HelpSpritePath, corner.transform, "HelpButton", -52, 50, 74, 64, 10);
        helpButton.spriteName = HelpUp;
        helpButton.gameObject.AddComponent<BoxCollider>().size = new Vector3(74, 64, 1);
        UIEventListener events = UIEventListener.Get(helpButton.gameObject);
        events.onHover += (_, over) => helpButton.spriteName = over ? HelpLit : HelpUp;
        events.onPress += (_, down) => helpButton.spriteName = down ? HelpDown : HelpLit;
        OnClick(helpButton.gameObject, () => SetHelp(!HelpOpen));

        GameObject centre = Child(root.transform, "Anchor-Center");
        UIAnchor c = centre.AddComponent<UIAnchor>();
        c.side = UIAnchor.Side.Center;
        c.runOnlyOnce = false;
        helpWindow = Child(centre.transform, "HelpWindow");
        helpWindow.AddComponent<UIPanel>().depth = 40; // over the sidebar and its scrolling panels
        Transform w = helpWindow.transform;
        UISprite back = Sprite(options, BasePath, w, "Base", 0, 0, HelpW, HelpH, 0);
        Sprite(options, FramePath, w, "Frame", 0, 8, HelpW - 24, HelpH - 18, 1);
        Sprite(options, InsetPath, w, "Inset", 0, -28, HelpW - 60, HelpH - 112, 2);
        back.gameObject.AddComponent<BoxCollider>().size = new Vector3(HelpW, HelpH, 1); // clicks on it stay off the dragon
        UILabel title = Label(w, "Title", 0, HelpH / 2f - 44, 600, 40, 28, "Dragon Studio");
        title.depth = 5;
        GameObject close = Copy(options, CloseButtonPath, w, "Close", HelpW / 2f - 46, HelpH / 2f - 46, g =>
        {
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true;
        });
        OnClick(close, () => SetHelp(false));
        const float top = HelpH / 2f - 104;
        float columnWidth = HelpKeyWidth + HelpTextWidth;
        HelpColumn(w, HelpLeft, -HelpColumnGap / 2 - columnWidth, top);
        HelpColumn(w, HelpRight, HelpColumnGap / 2, top);
        helpWindow.SetActive(false);
    }

    private void HelpColumn(Transform parent, (string Title, (string Key, string Does)[] Rows)[] sections, float left, float y)
    {
        foreach ((string title, (string Key, string Does)[] rows) in sections)
        {
            UILabel head = HelpLabel(parent, "Head" + title, left + 4, y, HelpKeyWidth + HelpTextWidth, 21, title, Gold);
            head.depth = 6;
            y -= HelpHeaderRow;
            foreach ((string key, string does) in rows)
            {
                if (key.Length > 0)
                    HelpLabel(parent, "Key", left + 16, y, HelpKeyWidth - 24, 17, key, Color.white);
                HelpLabel(parent, "Does", left + HelpKeyWidth, y, HelpTextWidth, 17, does, Faint);
                y -= HelpRow;
            }
            y -= 10;
        }
    }

    /// <summary>One line, left-aligned, its left edge at <paramref name="x"/>.</summary>
    private UILabel HelpLabel(Transform parent, string name, float x, float y, float width, int size, string text, Color color)
    {
        UILabel l = Label(parent, name, x + width / 2, y, Mathf.RoundToInt(width), HelpRow, size, text, color, lines: 1);
        l.pivot = UIWidget.Pivot.Left;
        l.transform.localPosition = new Vector3(x, y, 0); // NGUI keeps a widget in place when its pivot changes: put it back
        l.alignment = NGUIText.Alignment.Left;
        return l;
    }

    private void SetHelp(bool open)
    {
        if (helpWindow != null && helpWindow.activeSelf != open)
            helpWindow.SetActive(open);
    }

    private void TickHelp()
    {
        if (HelpOpen && Input.GetKeyDown(KeyCode.Escape) && !UICamera.inputHasFocus)
            SetHelp(false);
    }

    /// <summary>What a mode's button says.</summary>
    private static string Title(StudioMode mode) => mode switch
    {
        StudioMode.Paint => "Texture",
        StudioMode.Play => "Animations",
        _ => mode.ToString(),
    };

    /// <summary>The modes as buttons at the top centre of the screen, as in Spore's editors: the current one in gold.
    /// On the Settings window's dark base in its metal frame, like the sidebar.</summary>
    private void BuildModeBar(StudioMode[] modes)
    {
        GameObject top = Child(root.transform, "Anchor-Top");
        UIAnchor a = top.AddComponent<UIAnchor>();
        a.side = UIAnchor.Side.Top;
        a.runOnlyOnce = false;
        const int w = 166, gap = 10, barH = 76;
        int barW = modes.Length * w + (modes.Length - 1) * gap + 44;
        const float y = -barH / 2f - 8;
        UISprite bar = Sprite(options, BasePath, top.transform, "ModeBase", 0, y, barW, barH, -30);
        Sprite(options, FramePath, top.transform, "ModeFrame", 0, y + 3, barW - 14, barH - 8, -29);
        bar.gameObject.AddComponent<BoxCollider>().size = new Vector3(barW, barH, 1); // clicks on it stay off the dragon
        for (int i = 0; i < modes.Length; i++)
        {
            StudioMode mode = modes[i];
            modeButtons[mode] = Button(top.transform, "Mode" + mode, (i - (modes.Length - 1) / 2f) * (w + gap), y, w, 44,
                Title(mode), 22, () => SetMode(mode), scale: 0.86f);
        }
    }

    private void SetMode(StudioMode mode)
    {
        Mode = mode;
        foreach (var page in pages)
            page.Value.SetActive(page.Key == mode);
        foreach (var b in modeButtons)
            Highlight(b.Value, b.Key == mode);
    }

    // A button's sprites' own colours, for Highlight.
    private readonly Dictionary<UIWidget, Color> ownColors = new();

    /// <summary>A brown button in gold (rim gold, fill lighter), or back to its own colours.</summary>
    private void Highlight(KAButton b, bool on)
    {
        foreach (UISprite w in b.GetComponentsInChildren<UISprite>(true))
        {
            if (!ownColors.TryGetValue(w, out Color own))
                ownColors[w] = own = w.color;
            w.color = !on ? own : w.name == "Backing" ? Gold : Color.Lerp(own, Gold, 0.45f);
        }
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
        if (Mode == StudioMode.Shape && Tab == ShapeTab.Bones)
            RefreshShape();
        RefreshMaker();
        if (Mode == StudioMode.Shape && Tab == ShapeTab.Parts && !(DevScene.Maker?.Busy ?? false))
            RefreshParts();
        FileDialog.Tick();
        if (Mode == StudioMode.Paint)
            TickPaint();
        RefreshPlay();
        RefreshTicks();
        TickHelp();
    }

    // ------------------------------------------------------------------ Shape

    private const string NameFieldPath = "Anchor-Center/DragonDetails/TxtEditDragonName"; // in the customisation window

    private UILabel boneTitle, boneInfo, controlButtonText;
    private UIInput controlName;
    private KAToggleButton mirrorToggle;
    private KAButton resetBone, controlButton;
    private object nameFor;      // the control whose name the field holds
    private Panel shapePanel;
    private Section controlsSection;

    public ShapeTab Tab { get; private set; } = ShapeTab.Bones;
    private readonly Dictionary<ShapeTab, GameObject> shapeTabPages = new();
    private readonly Dictionary<ShapeTab, KAToggleButton> shapeTabs = new();
    private const float ShapeTabsY = InsetTop - 30, ShapePanelTop = InsetTop - 60;

    private void BuildShape(Transform page)
    {
        // Two tabs over the page: Bones and Parts.
        Transform row = shapeTabsRow = Child(page, "Tabs").transform;
        ShapeTab[] tabs = { ShapeTab.Bones, ShapeTab.Parts };
        for (int i = 0; i < tabs.Length; i++)
        {
            ShapeTab tab = tabs[i];
            shapeTabs[tab] = TabButton(row, "Tab" + tab, ScrollX + (i - 0.5f) * 138, ShapeTabsY, 134, 44, tab.ToString(), 20, down: true,
                () => SetShapeTab(tab));
            shapeTabPages[tab] = Child(page, tab + "Tab");
        }
        BuildBones(shapeTabPages[ShapeTab.Bones].transform);
        BuildParts(shapeTabPages[ShapeTab.Parts].transform);
        BuildNewPart(page);
        SetShapeTab(Tab);
    }

    private void SetShapeTab(ShapeTab tab)
    {
        Tab = tab;
        foreach (var page in shapeTabPages)
            page.Value.SetActive(page.Key == tab);
        shapeTabs[tab].SetChecked(true);
    }

    private void BuildBones(Transform page)
    {
        Panel panel = shapePanel = BuildPanel(page, ShapePanelTop);
        AddSection(panel, "Selected", 208, BuildSelected);
        controlsSection = AddSection(panel, "Controls", 52, _ => { });
        AddSection(panel, "View", 114, BuildView);
        LayoutSections(panel);
        panel.Scroll.ResetPosition();
    }

    private const int SectionWidth = ScrollWidth - 12;

    private void BuildSelected(Section section)
    {
        Transform body = section.Body;
        const int w = SectionWidth;
        // The box: the selected bone (or control, whose name can be typed over), or where you are.
        Box(body, "BoneBox", 0, -56, w, 100);
        boneTitle = Label(body, "BoneName", 0, -32, w - 20, 40, 24, "");
        controlName = NameField(body, "ControlName", 0, -30, w - 32);
        controlName.gameObject.SetActive(false);
        boneInfo = Label(body, "BoneInfo", 0, -79, w - 20, 46, 18, "", Faint);
        // Scaled ovals draw 44 high for 40.
        controlButton = Button(body, "Control", 0, -132, w - 20, 40, "Add control", 18, () =>
        {
            if (DevScene.Editor is not { } editor)
                return;
            if (editor.SelectedIsControl)
                editor.RemoveControl();
            else
                editor.AddControl();
        }, scale: 0.72f);
        controlButtonText = controlButton.GetComponentInChildren<UILabel>(true);
        resetBone = Button(body, "ResetBone", -68, -182, 124, 40, "Reset", 18, () => DevScene.Editor?.ResetSelected(), scale: 0.72f);
        Button(body, "ResetAll", 68, -182, 124, 40, "Reset all", 18, () => DevScene.Editor?.ResetAll(), scale: 0.72f);
    }

    private void BuildView(Section section)
    {
        mirrorToggle = Toggle(section.Body, "Mirror", 0, -28, SectionWidth, 50, "Mirror left / right", true,
            on => { if (DevScene.Editor != null) DevScene.Editor.Mirror = on; });
        Toggle(section.Body, "ShowBones", 0, -84, SectionWidth, 50, "Show bones", ShowBones, on => ShowBones = on);
    }

    // ------------------------------------------------------------------ Shape: the list of controls

    private const int RowHeight = 40, RowGap = 4;
    private const string CloseButtonPath = "PfUiHotKeysPopUp/Anchor-Center/BtnClose"; // Settings: the hotkeys popup's
    private readonly List<GameObject> controlRows = new();
    private readonly List<KAToggleButton> rowNames = new();
    private BoneEditor rowsFor;
    private int rowsVersion;

    /// <summary>A row per control, nested ones indented: a tick (on / off), its name (click: select it), and for the
    /// player's own a close button (delete). The mod's own can only be switched off. Made again whenever the controls
    /// change.</summary>
    private void BuildControlRows(BoneEditor editor)
    {
        foreach (GameObject old in controlRows)
        {
            foreach (KAToggleButton t in old.GetComponentsInChildren<KAToggleButton>(true))
                ticks.Remove(t);
            Object.Destroy(old);
        }
        controlRows.Clear();
        rowNames.Clear();
        Transform body = controlsSection.Body;
        int version = editor.ControlsVersion, n = editor.ControlCount, on = 0;
        void Act(Action<BoneEditor> a) // only on the controls the row was made for
        {
            if (DevScene.Editor == editor && editor.ControlsVersion == version)
                a(editor);
        }
        const float left = -SectionWidth / 2f;
        for (int i = 0; i < n; i++)
        {
            int index = i;
            bool mine = !editor.ControlIsDefaultAt(i), isOn = editor.ControlOnAt(i);
            if (isOn)
                on++;
            GameObject row = Child(body, "Control" + i);
            row.transform.localPosition = new Vector3(0, -4 - RowHeight / 2f - i * (RowHeight + RowGap), 0);
            controlRows.Add(row);
            TickBox(row.transform, left + RowHeight / 2f, isOn, value => Act(e => e.SetControlOn(index, value)));
            float from = left + RowHeight + 4, to = SectionWidth / 2f - (mine ? RowHeight : 0);
            KAToggleButton name = NameRow(row.transform, (from + to) / 2, Mathf.RoundToInt(to - from), editor.ControlNameAt(i),
                editor.ControlDepthAt(i), isOn, () => Act(e => e.SelectControlAt(index)));
            rowNames.Add(name);
            if (mine)
                CloseButton(row.transform, to + RowHeight / 2f, () => Act(e => e.DeleteControl(index)));
        }
        if (n == 0)
        {
            GameObject row = Child(body, "None");
            controlRows.Add(row);
            Label(row.transform, "Text", 0, -26, SectionWidth - 20, 44, 17, "None yet: pick a bone, then Add control", Faint);
        }
        controlsSection.BodyHeight = n == 0 ? 52 : 4 + n * (RowHeight + RowGap);
        Show(controlsSection.Summary, n == 0 ? "" : n - on == 0 ? $"{n}" : $"{on} on, {n - on} off");
        LayoutSections(shapePanel);
    }

    /// <summary>A square tick box (Settings' toggle row, without its label).</summary>
    private void TickBox(Transform parent, float x, bool on, Action<bool> changed)
    {
        GameObject go = Copy(options, TogglePath, parent, "On", x, 0, g =>
        {
            g.transform.Find("IcoPlayerName")?.gameObject.SetActive(false);
            g.GetComponentInChildren<UILabel>(true).gameObject.SetActive(false);
            UIWidget bg = g.transform.Find("Background").GetComponent<UIWidget>();
            bg.width = bg.height = RowHeight;
            Transform tick = g.transform.Find("IcoCheckmark");
            tick.localPosition = new Vector3(0, 0, tick.localPosition.z);
            BoxCollider box = g.GetComponent<BoxCollider>();
            box.size = new Vector3(RowHeight, RowHeight, box.size.z);
            box.center = Vector3.zero;
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true;
        });
        KAToggleButton t = go.GetComponent<KAToggleButton>();
        t._Grouped = false;
        t.SetChecked(on);
        ticks[t] = go.transform.Find("IcoCheckmark").GetComponent<UISprite>();
        OnClick(go, () => changed(t.IsChecked()));
    }

    /// <summary>A control's name on a row like a section header's (light: selected).</summary>
    private KAToggleButton NameRow(Transform parent, float x, int w, string text, int depth, bool on, Action clicked)
    {
        GameObject go = Copy(options, TogglePath, parent, "Name", x, 0, g =>
        {
            g.transform.Find("IcoPlayerName")?.gameObject.SetActive(false);
            g.transform.Find("IcoCheckmark")?.gameObject.SetActive(false);
            UIWidget bg = g.transform.Find("Background").GetComponent<UIWidget>();
            bg.width = w;
            bg.height = RowHeight;
            UILabel label = g.GetComponentInChildren<UILabel>(true);
            label.pivot = UIWidget.Pivot.Left;
            label.alignment = NGUIText.Alignment.Left;
            float indent = 12 + 18 * depth;
            label.transform.localPosition = new Vector3(-w / 2f + indent, 0, label.transform.localPosition.z);
            label.width = Mathf.RoundToInt(w - indent - 8);
            label.height = RowHeight - 8;
            label.fontSize = 20;
            label.overflowMethod = UILabel.Overflow.ShrinkContent;
            BoxCollider box = g.GetComponent<BoxCollider>();
            box.size = new Vector3(w, RowHeight, box.size.z);
            box.center = Vector3.zero;
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true;
        });
        KAToggleButton t = go.GetComponent<KAToggleButton>();
        t._Grouped = false;
        t.SetText(text);
        t.SetChecked(true);
        if (!on)
            go.GetComponentInChildren<UILabel>(true).alpha = 0.45f;
        OnClick(go, clicked);
        return t;
    }

    /// <summary>The hotkeys popup's round close button, smaller.</summary>
    private void CloseButton(Transform parent, float x, Action clicked)
    {
        GameObject go = Copy(options, CloseButtonPath, parent, "Delete", x, 0, g =>
        {
            g.transform.localScale = Vector3.one * 0.78f;
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true;
        });
        go.transform.localScale = Vector3.one * 0.78f;
        OnClick(go, clicked);
    }

    /// <summary>A text field: the customisation window's dragon name box, without its window's script (NGUI's UIInput
    /// does the typing).</summary>
    private UIInput NameField(Transform parent, string name, float x, float y, int w)
    {
        GameObject go = Copy(custom, NameFieldPath, parent, name, x, y, g =>
        {
            if (g.GetComponent<KAEditBox>() is { } box)
                Object.DestroyImmediate(box);
        });
        UIInput input = go.GetComponent<UIInput>();
        input.enabled = true;
        input.characterLimit = 28;
        go.GetComponent<BoxCollider>().size = new Vector3(w, 40, 0);
        if (go.transform.Find("Background")?.GetComponent<UISprite>() is { } back)
        {
            back.width = w;
            back.enabled = true;
        }
        UILabel label = input.label;
        label.pivot = UIWidget.Pivot.Center; // NGUI moves it to stay in place: put it back
        label.transform.localPosition = new Vector3(0, 3, 0);
        label.width = w - 24;
        label.fontSize = 22;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.alignment = NGUIText.Alignment.Center;
        label.enabled = true;
        input.value = "";
        EventDelegate.Add(input.onSubmit, () => UICamera.selectedObject = null); // Enter: done (the name is taken below)
        return input;
    }

    private (bool, bool, string, float, float, float, int, bool, string, bool) shownBone;
    private bool boneShown;

    private void RefreshShape()
    {
        BoneEditor editor = DevScene.Editor;
        if (editor == null)
            return;
        bool control = editor.SelectedIsControl;
        if (rowsFor != editor || rowsVersion != editor.ControlsVersion)
        {
            rowsFor = editor;
            rowsVersion = editor.ControlsVersion;
            BuildControlRows(editor);
        }
        for (int i = 0; i < rowNames.Count; i++)
        {
            bool lit = editor.ControlSelectedAt(i);
            if (rowNames[i].IsChecked() == lit) // the row's own look: light when unchecked
                rowNames[i].SetChecked(!lit);
        }
        float wheel = Input.mouseScrollDelta.y;
        if (HasMouse && wheel != 0)
            shapePanel.Scroll.Scroll(wheel * 0.1f);
        // The name field: while it's typed into, it's left alone. Once it isn't (Enter, a click elsewhere), what it
        // holds names the control it was filled for: still the selected one, as the editor handles a click on another
        // control after this, in the same frame. Then it follows the selection.
        if (!controlName.isSelected)
        {
            if (control && nameFor == editor.SelectedControlKey && controlName.value != editor.SelectedControlName)
            {
                editor.RenameControl(controlName.value);
                controlName.value = editor.SelectedControlName; // an empty name isn't taken
            }
            if (nameFor != editor.SelectedControlKey)
            {
                nameFor = editor.SelectedControlKey;
                if (control)
                    controlName.value = editor.SelectedControlName;
            }
        }
        // Strings only when something changed (garbage every frame means more frequent collections, which stall).
        var now = (editor.HasSelection, control, control ? editor.SelectedControlName : editor.SelectedLabel,
                   editor.SelectedLength, editor.SelectedRadius, editor.SelectedSize, editor.SelectedControlBones,
                   editor.Mirror && (control ? editor.SelectedControlHasTwin : editor.SelectedHasTwin), editor.InsideName,
                   editor.CanAddControl);
        if (!shownBone.Equals(now) || !boneShown)
        {
            boneShown = true;
            shownBone = now;
            bool twin = now.Item8;
            string title, info;
            if (control)
            {
                title = "";
                info = $"size ×{F(editor.SelectedSize)}    {editor.SelectedControlBones} bones" +
                       (twin ? "\nand the other side" : "\ndouble-click: its bones");
            }
            else if (editor.HasSelection)
            {
                title = editor.SelectedLabel;
                info = $"length ×{F(editor.SelectedLength)}    radius ×{F(editor.SelectedRadius)}" + (twin ? "\nand the other side" : "");
            }
            else if (editor.InsideName != null)
            {
                title = "Inside: " + editor.InsideName;
                info = "Esc, or double-click\nempty space: back out";
            }
            else
            {
                title = "Click a bone";
                info = "or a control, to pick it here";
            }
            SetText(boneTitle, title);
            SetText(boneInfo, info);
            if (controlName.gameObject.activeSelf != control)
                controlName.gameObject.SetActive(control);
            resetBone.SetDisabled(!editor.HasAnySelection);
            SetText(controlButtonText, !control ? "Add control" : editor.SelectedControlIsDefault ? "Turn control off" : "Delete control");
            controlButton.SetDisabled(!control && !editor.CanAddControl);
        }
        if (mirrorToggle.IsChecked() != editor.Mirror) // M on the keyboard
            mirrorToggle.SetChecked(editor.Mirror);
    }

    private static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ Shape > Parts

    private Panel partsPanel;
    private Section shapesSection;
    private UILabel partTitle, partInfo;
    private KAButton removePart;
    private readonly List<Texture2D> icons = new();
    private readonly Dictionary<string, Texture2D> iconOf = new(); // by shape key and mesh (made once per cut)
    private readonly List<GameObject> shapeTiles = new();
    private Parts tilesFor;
    private string tilesShown;

    private void BuildParts(Transform page)
    {
        Panel panel = partsPanel = BuildPanel(page, ShapePanelTop);
        shapesSection = AddSection(panel, "Shapes", 160, _ => { }); // filled per Parts (RefreshShapeTiles)
        AddSection(panel, "Selected part", 356, BuildSelectedPart);
        LayoutSections(panel);
        panel.Scroll.ResetPosition();
    }

    private const int TileColumns = 3, TileStep = 88, TileRow = 108;

    /// <summary>The shapes to add, as tiles (the customisation window's cells), three to a row: the mod's own (the
    /// spike), then the player's (cut at a bone in Add new part). Press one and drag it onto the dragon. Then Add new
    /// part. Made again when the parts are (a part was saved) or the shapes change.</summary>
    private void RefreshShapeTiles(Parts parts)
    {
        var list = parts.ShapeList.ToList();
        string shown = string.Join("|", list.Select(x => x.Key).ToArray());
        if (tilesFor == parts && tilesShown == shown)
            return;
        tilesFor = parts;
        tilesShown = shown;
        foreach (GameObject old in shapeTiles)
            Object.Destroy(old);
        shapeTiles.Clear();
        Transform body = shapesSection.Body;
        for (int i = 0; i < list.Count; i++)
        {
            (string key, string title, bool user) = list[i];
            float x = -SectionWidth / 2f + 46 + i % TileColumns * TileStep, y = -52 - i / TileColumns * TileRow;
            ShapeTile(body, key, title, x, y, IconFor(parts, key, user));
        }
        int rows = (list.Count + TileColumns - 1) / TileColumns;
        float below = -rows * TileRow - 18;
        GameObject rest = Child(body, "AddNew");
        shapeTiles.Add(rest);
        Button(rest.transform, "AddNewPart", 0, below - 22, SectionWidth - 20, 40, "Add new part", 18, () => DevScene.Maker?.BeginPick(), scale: 0.72f);
        Label(rest.transform, "ShapesHint", 0, below - 64, SectionWidth - 20, 26, 17, "Drag a shape onto the dragon", Faint);
        shapesSection.BodyHeight = -below + 80;
        LayoutSections(partsPanel);
    }

    private Texture2D IconFor(Parts parts, string key, bool user)
    {
        if (!user)
            return iconOf.TryGetValue(key, out Texture2D spike) ? spike : iconOf[key] = Keep(SpikeIcon(128));
        (Vector3[] v, int[] tri) = parts.ShapeMesh(key);
        string id = key + "#" + (v?.Length ?? 0) + "#" + (tri?.Length ?? 0);
        if (iconOf.TryGetValue(id, out Texture2D made))
            return made;
        return iconOf[id] = Keep(MeshIcon(128, key + " icon", v, tri));
    }

    private Texture2D Keep(Texture2D t)
    {
        icons.Add(t);
        return t;
    }

    /// <summary>A shape's tile: press it and drag the shape onto the dragon.</summary>
    private void ShapeTile(Transform body, string shape, string title, float x, float y, Texture2D icon)
    {
        GameObject holder = Child(body, "Tile " + shape);
        shapeTiles.Add(holder);
        UITexture tile = Thumb(holder.transform, "Icon", x, y);
        tile.mainTexture = icon;
        NGUITools.AddWidgetCollider(tile.gameObject);
        UIEventListener.Get(tile.gameObject).onPress += (_, down) =>
        {
            if (down)
                pending.Enqueue(() => DevScene.Parts?.BeginNew(shape));
        };
        Label(holder.transform, "Name", x, y - 58, TileStep, 26, 18, title);
    }

    private void BuildSelectedPart(Section section)
    {
        Transform body = section.Body;
        const int w = SectionWidth;
        Box(body, "PartBox", 0, -50, w, 88);
        partTitle = Label(body, "PartName", 0, -30, w - 20, 36, 24, "");
        partInfo = Label(body, "PartInfo", 0, -72, w - 20, 40, 18, "", Faint);
        // Mirrored (a twin on the other side, edited with it), M too.
        mirrorPart = Toggle(body, "Mirror", 0, -126, w, 48, "Mirror left / right", false,
            on => pending.Enqueue(() => DevScene.Parts?.SetMirroring(on)));
        // Which way it points (one or the other, like two radio buttons): out of the skin, or at its own angle.
        alongSkin = Toggle(body, "AlongSkin", 0, -176, w, 48, "Points along the skin", false,
            _ => pending.Enqueue(() => DevScene.Parts?.SetKeepsAngle(false)));
        keepsAngle = Toggle(body, "KeepsAngle", 0, -226, w, 48, "Keeps its angle", false,
            _ => pending.Enqueue(() => DevScene.Parts?.SetKeepsAngle(true)));
        otherSide = Toggle(body, "OtherSide", 0, -276, w, 48, "Moves with the other side", false,
            on => pending.Enqueue(() => DevScene.Parts?.SetOtherSide(on)));
        removePart = Button(body, "Remove", 0, -330, w - 20, 40, "Remove part", 18, () => DevScene.Parts?.RemoveSelected(), scale: 0.72f);
    }

    private KAToggleButton mirrorPart, alongSkin, keepsAngle, otherSide;
    private (bool, object, string, float, float, int, bool, bool) shownPart;
    private bool partShown;

    private void RefreshParts()
    {
        Parts parts = DevScene.Parts;
        if (parts == null || partTitle == null)
            return;
        RefreshShapeTiles(parts);
        float wheel = Input.mouseScrollDelta.y;
        if (HasMouse && wheel != 0)
            partsPanel.Scroll.Scroll(wheel * 0.1f);
        var now = (parts.HasSelection, parts.SelectedKey, parts.SelectedBone, (float)Math.Round(parts.SelectedSize, 3),
                   (float)Math.Round(parts.SelectedLength, 3), parts.Count, parts.SelectedHasTwin, parts.SelectedKeepsAngle);
        // A click on a ticked one unticks it: the part's own setting decides, every frame.
        bool keeps = parts.SelectedKeepsAngle, any = parts.HasSelection;
        if (alongSkin.IsChecked() != (any && !keeps))
            alongSkin.SetChecked(any && !keeps);
        if (keepsAngle.IsChecked() != (any && keeps))
            keepsAngle.SetChecked(any && keeps);
        if (otherSide.IsChecked() != (any && parts.SelectedOtherSide))
            otherSide.SetChecked(any && parts.SelectedOtherSide);
        if (mirrorPart.IsChecked() != (any && parts.SelectedMirroring))
            mirrorPart.SetChecked(any && parts.SelectedMirroring);
        if (partShown && shownPart.Equals(now))
            return;
        partShown = true;
        shownPart = now;
        if (parts.HasSelection)
        {
            SetText(partTitle, parts.SelectedName);
            SetText(partInfo, $"on {parts.SelectedBone}    size ×{F(parts.SelectedSize)}" +
                              (Math.Abs(parts.SelectedLength - 1) > 0.005f ? $"    length ×{F(parts.SelectedLength)}" : "") +
                              (parts.SelectedHasTwin ? "\nand the other side" : ""));
        }
        else
        {
            SetText(partTitle, parts.Count == 0 ? "No parts yet" : "Click a part");
            SetText(partInfo, parts.Count == 0 ? "" : parts.Count == 1 ? "1 part on the dragon" : $"{parts.Count} parts on the dragon");
        }
        removePart.SetDisabled(!parts.HasSelection);
        mirrorPart.SetDisabled(!parts.HasSelection);
        alongSkin.SetDisabled(!parts.HasSelection);
        keepsAngle.SetDisabled(!parts.HasSelection);
        otherSide.SetDisabled(!parts.HasSelection || !parts.SelectedHasSides);
    }

    // ------------------------------------------------------------------ Shape > Parts > Add new part

    private const string SliderPath = "Anchor-Center/TabPageAudioVisual/PfUiAudioSettings/MusicGroup/Slider";
    private Transform shapeTabsRow;
    private GameObject newPartPage, pickGroup, fitGroup;
    private UILabel pickName, pickInfo, fitTitle, fitFrom, cutValue, sinkValue;
    private UIInput partName;
    private UISlider cutSlider, sinkSlider;
    private object fitShownFor;
    private (string, int, int) pickShown;
    private bool syncingSliders;

    /// <summary>In place of the Parts tab while a part is being made (<see cref="PartMaker"/>): the pick step's
    /// instructions and the bone under the mouse, then the ball step's name, sliders, Save and Cancel.</summary>
    private void BuildNewPart(Transform page)
    {
        newPartPage = Child(page, "NewPart");
        const int w = SectionWidth;
        pickGroup = Child(newPartPage.transform, "Pick");
        Transform pick = pickGroup.transform;
        Label(pick, "Title", ScrollX, InsetTop - 34, w, 40, 28, "New part");
        Label(pick, "How", ScrollX, InsetTop - 120, w, 110, 18,
            "Point at the dragon: the skin that moves with the bone under the mouse lights up, and everything under that bone.\nClick to take it.", Faint, lines: 6);
        Box(pick, "BoneBox", ScrollX, InsetTop - 250, w, 104);
        pickName = Label(pick, "Bone", ScrollX, InsetTop - 222, w - 20, 36, 24, "");
        pickInfo = Label(pick, "Info", ScrollX, InsetTop - 270, w - 20, 50, 17, "", Faint, lines: 2);
        Button(pick, "Cancel", ScrollX, InsetBottom + 40, w - 20, 40, "Cancel", 18, () => DevScene.Maker?.End(), scale: 0.72f);

        fitGroup = Child(newPartPage.transform, "Fit");
        Transform fit = fitGroup.transform;
        fitTitle = Label(fit, "Title", ScrollX, InsetTop - 34, w, 40, 28, "New part");
        fitFrom = Label(fit, "From", ScrollX, InsetTop - 70, w, 26, 17, "", Faint);
        Label(fit, "NameLabel", ScrollX, InsetTop - 110, w, 26, 19, "Name");
        partName = NameField(fit, "Name", ScrollX, InsetTop - 144, w - 12);
        Label(fit, "CutLabel", ScrollX, InsetTop - 196, w, 26, 19, "How much body comes with it");
        cutSlider = Slider(fit, "Cut", ScrollX - 24, InsetTop - 230, w - 70, v => DevScene.Maker?.SetCut(CutAt(v)));
        cutValue = Label(fit, "CutValue", ScrollX + w / 2f - 26, InsetTop - 230, 50, 26, 18, "");
        Label(fit, "SinkLabel", ScrollX, InsetTop - 276, w, 26, 19, "How deep it sits in the body");
        sinkSlider = Slider(fit, "Sink", ScrollX - 24, InsetTop - 310, w - 70, v => DevScene.Maker?.SetSink(SinkAt(v)));
        sinkValue = Label(fit, "SinkValue", ScrollX + w / 2f - 26, InsetTop - 310, 50, 26, 18, "");
        Label(fit, "Play", ScrollX, InsetTop - 372, w, 54, 17,
            "It plays the dragon's animations:\nSpace / Backspace for the next one.", Faint, lines: 2);
        Button(fit, "Save", ScrollX, InsetBottom + 92, w - 20, 44, "Save part", 20, () =>
        {
            if (DevScene.Maker is not { } maker)
                return;
            maker.SetName(partName.value);
            maker.Save();
        }, scale: 0.76f);
        Button(fit, "Cancel", ScrollX, InsetBottom + 40, w - 20, 40, "Cancel", 18, () => DevScene.Maker?.End(), scale: 0.72f);
        newPartPage.SetActive(false);
    }

    // The sliders: right takes more of the body (a lower cut), and sinks it deeper.
    private static float CutAt(float slider) => Mathf.Lerp(PartDefinitions.MaxCut, PartDefinitions.MinCut, slider);
    private static float CutSlider(float cut) => Mathf.InverseLerp(PartDefinitions.MaxCut, PartDefinitions.MinCut, cut);
    private static float SinkAt(float slider) => Mathf.Lerp(PartDefinitions.MinSink, PartDefinitions.MaxSink, slider);
    private static float SinkSlider(float sink) => Mathf.InverseLerp(PartDefinitions.MinSink, PartDefinitions.MaxSink, sink);

    /// <summary>The Audio settings' Music slider, <paramref name="width"/> wide, centred on x; continuous (0 to 1).</summary>
    private UISlider Slider(Transform parent, string name, float x, float y, float width, Action<float> changed)
    {
        GameObject go = Copy(options, SliderPath, parent, name, x - width / 2f, y, g =>
        {
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true; // widgets of a closed page come disabled
        });
        float scale = width / 400f; // the track: 400 wide, its pivot at its left end
        go.transform.localScale = new Vector3(scale, scale, 1);
        UISlider slider = go.GetComponent<UISlider>();
        slider.numberOfSteps = 0;
        // NGUI also calls onChange on the slider's first frame: only a value set by the mouse counts.
        EventDelegate.Add(slider.onChange, () =>
        {
            if (!syncingSliders)
                changed(slider.value);
        });
        return slider;
    }

    private void RefreshMaker()
    {
        PartMaker maker = DevScene.Maker;
        bool busy = maker != null && maker.Busy && Mode == StudioMode.Shape && Tab == ShapeTab.Parts;
        if (newPartPage == null)
            return;
        if (newPartPage.activeSelf != busy)
        {
            newPartPage.SetActive(busy);
            shapeTabsRow.gameObject.SetActive(!busy);
            if (shapeTabPages.TryGetValue(ShapeTab.Parts, out GameObject partsPage))
                partsPage.SetActive(!busy && Tab == ShapeTab.Parts);
            fitShownFor = null;
            pickShown = default;
        }
        if (!busy)
            return;
        if (pickGroup.activeSelf != maker.Picking)
            pickGroup.SetActive(maker.Picking);
        if (fitGroup.activeSelf != maker.Fitting)
            fitGroup.SetActive(maker.Fitting);
        if (maker.Picking)
        {
            var now = (maker.CandidateName, maker.CandidateBones, maker.CandidateVertices);
            if (pickShown.Equals(now) && pickName.text.Length > 0)
                return;
            pickShown = now;
            if (maker.CandidateName == null)
            {
                SetText(pickName, "Point at the dragon");
                SetText(pickInfo, "");
                return;
            }
            SetText(pickName, maker.CandidateName);
            SetText(pickInfo, $"{maker.CandidateBones} bones, {maker.CandidateVertices} points");
            return;
        }
        PartDefinition d = maker.Definition;
        if (d == null)
            return;
        if (fitShownFor != d) // a new part on the ball: the fields from its definition
        {
            fitShownFor = d;
            partName.value = d.Name;
            syncingSliders = true;
            cutSlider.value = CutSlider(d.Cut);
            sinkSlider.value = SinkSlider(d.Sink);
            syncingSliders = false;
            SetText(fitTitle, "New part");
            SetText(fitFrom, "cut at " + d.Bone + (maker.HasMirror ? " and its twin" : ""));
        }
        Show(cutValue, Mathf.RoundToInt((1 - d.Cut) * 100) + "%");
        Show(sinkValue, d.Sink.ToString("0.00", CultureInfo.InvariantCulture));
    }

    /// <summary>A spike, a little tilted: its lit side and its shaded side.</summary>
    private static Texture2D SpikeIcon(int n)
    {
        Vector2 tip = new(n * 0.6f, n * 0.93f), left = new(n * 0.3f, n * 0.1f), mid = new(n * 0.5f, n * 0.05f), right = new(n * 0.72f, n * 0.12f);
        return Icon(n, "Spike icon", new[] { new[] { tip, left, mid }, new[] { tip, mid, right } }, new[] { 1f, 0.6f });
    }

    /// <summary>A part's mesh drawn like the spike's icon: seen along its thinnest direction (a wing's membrane face
    /// on), its longest across (the vertices' principal axes), each triangle shaded by how squarely it faces the eye,
    /// nearest in front, outlined.</summary>
    private static Texture2D MeshIcon(int n, string name, Vector3[] v, int[] tri)
    {
        Texture2D t = new(n, n, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
        Color32[] pixels = new Color32[n * n];
        if (v == null || tri == null || v.Length == 0)
        {
            t.SetPixels32(pixels);
            t.Apply();
            return t;
        }
        // The principal axes: across (most spread), up, and the eye's (least).
        Vector3 mean = v.Aggregate(Vector3.zero, (sum, p) => sum + p) / v.Length;
        Matrix4x4 cov = Matrix4x4.zero;
        foreach (Vector3 p in v)
        {
            Vector3 d = p - mean;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    cov[i, j] += d[i] * d[j];
        }
        Vector3 Dominant(Matrix4x4 m, Vector3 start)
        {
            Vector3 x = start;
            for (int i = 0; i < 64; i++)
            {
                Vector3 y = m.MultiplyVector(x);
                if (y.sqrMagnitude < 1e-20f)
                    break;
                x = y.normalized;
            }
            return x;
        }
        Vector3 across = Dominant(cov, new Vector3(0.6f, 0.5f, 0.62f));
        Matrix4x4 rest = cov;
        float l1 = Vector3.Dot(across, cov.MultiplyVector(across));
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                rest[i, j] -= l1 * across[i] * across[j];
        Vector3 up = Vector3.ProjectOnPlane(Dominant(rest, Vector3.ProjectOnPlane(new Vector3(0.3f, 0.9f, 0.2f), across)), across);
        up = up.sqrMagnitude > 1e-10f ? up.normalized : Vector3.Cross(across, Vector3.right).normalized;
        Vector3 eye = Vector3.Cross(across, up);
        Vector3[] q = v.Select(p => new Vector3(Vector3.Dot(p - mean, across), Vector3.Dot(p - mean, up), Vector3.Dot(p - mean, eye))).ToArray();
        Bounds b = new(q[0], Vector3.zero);
        foreach (Vector3 p in q)
            b.Encapsulate(p);
        float span = Mathf.Max(b.size.x, b.size.y, 1e-5f), margin = n * 0.08f, k = (n - 2 * margin) / span;
        Vector2 offset = new(margin + (n - 2 * margin - b.size.x * k) / 2, margin + (n - 2 * margin - b.size.y * k) / 2);
        Vector3 P(int i) => new(offset.x + (q[i].x - b.min.x) * k, offset.y + (q[i].y - b.min.y) * k, q[i].z);
        float[] depth = Enumerable.Repeat(float.MaxValue, n * n).ToArray();
        float[] shade = new float[n * n];
        bool[] filled = new bool[n * n];
        for (int f = 0; f + 2 < tri.Length; f += 3)
        {
            Vector3 a = P(tri[f]), c = P(tri[f + 1]), d = P(tri[f + 2]);
            Vector3 normal = Vector3.Cross(q[tri[f + 1]] - q[tri[f]], q[tri[f + 2]] - q[tri[f]]);
            float facing = normal.sqrMagnitude < 1e-12f ? 0 : Mathf.Abs(normal.normalized.z);
            float area = (c.x - a.x) * (d.y - a.y) - (d.x - a.x) * (c.y - a.y);
            if (Mathf.Abs(area) < 1e-6f)
                continue;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, c.x, d.x))), x1 = Mathf.Min(n - 1, Mathf.CeilToInt(Mathf.Max(a.x, c.x, d.x)));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, c.y, d.y))), y1 = Mathf.Min(n - 1, Mathf.CeilToInt(Mathf.Max(a.y, c.y, d.y)));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w1 = ((d.x - c.x) * (py - c.y) - (d.y - c.y) * (px - c.x)) / area;
                    float w2 = ((a.x - d.x) * (py - d.y) - (a.y - d.y) * (px - d.x)) / area;
                    float w3 = 1 - w1 - w2;
                    if (w1 < 0 || w2 < 0 || w3 < 0)
                        continue;
                    float z = -(w1 * a.z + w2 * c.z + w3 * d.z); // the eye on the far side of the shortest axis
                    int at = y * n + x;
                    if (z >= depth[at])
                        continue;
                    depth[at] = z;
                    shade[at] = 0.55f + 0.45f * facing;
                    filled[at] = true;
                }
        }
        Color face = new(0.85f, 0.83f, 0.78f), edge = new(0.22f, 0.2f, 0.18f);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int at = y * n + x;
                if (!filled[at])
                    continue;
                bool rim = x == 0 || y == 0 || x == n - 1 || y == n - 1 || !filled[at - 1] || !filled[at + 1] || !filled[at - n] || !filled[at + n];
                Color c = rim ? edge : face * shade[at];
                c.a = 1;
                pixels[at] = c;
            }
        t.SetPixels32(pixels);
        t.Apply();
        return t;
    }

    /// <summary>Flat faces (convex, front to back) in shades of the parts' colour, outlined, on a clear background.</summary>
    private static Texture2D Icon(int n, string name, Vector2[][] faces, float[] shades)
    {
        Texture2D t = new(n, n, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
        Color face = new(0.85f, 0.83f, 0.78f), edge = new(0.22f, 0.2f, 0.18f);
        Color32[] pixels = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                Vector2 p = new(x + 0.5f, y + 0.5f);
                Color col = Color.clear;
                for (int f = 0; f < faces.Length; f++)
                    if (Inside(faces[f], p))
                    {
                        col = EdgeDistance(faces[f], p) < 1.6f ? edge : face * shades[f];
                        col.a = 1;
                        break;
                    }
                pixels[y * n + x] = col;
            }
        t.SetPixels32(pixels);
        t.Apply();
        return t;
    }

    private static bool Inside(Vector2[] poly, Vector2 p)
    {
        bool pos = false, neg = false;
        for (int i = 0; i < poly.Length; i++)
        {
            Vector2 a = poly[i], b = poly[(i + 1) % poly.Length];
            float cross = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            pos |= cross > 0;
            neg |= cross < 0;
        }
        return !(pos && neg);
    }

    private static float EdgeDistance(Vector2[] poly, Vector2 p)
    {
        float best = float.MaxValue;
        for (int i = 0; i < poly.Length; i++)
        {
            Vector2 a = poly[i], b = poly[(i + 1) % poly.Length], ab = b - a;
            float k = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            best = Mathf.Min(best, (a + ab * k - p).magnitude);
        }
        return best;
    }

    // ------------------------------------------------------------------ Paint: a scrolling panel of collapsible sections

    // The panel fills the inset: content (clipped) from x -156 to 124, the scrollbar right of it.
    private const int ScrollWidth = 280, HeaderHeight = 44;
    private const float ScrollX = -16, ClipTop = InsetTop - 8, ClipBottom = InsetBottom + 8;
    private const string ArrowPath = "Anchor-Center/TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate/BtnGraphicsDropDown/Background",
                         ScrollBarPath = "Anchor-Center/TabPageAudioVisual/PfUiGraphicSettings/GraphicsGroupTemplate/Options/Panel/VScrollBar";

    private sealed class Section
    {
        public Transform Header, Body;
        public float BodyHeight;
        public bool Open = true;
        public Transform Arrow;
        public UILabel Summary;
        // A map's section: its thumbnail, file path and Use default; Note: what's going on (in the header's summary).
        public Map? Map;
        public UITexture Thumb;
        // What its labels were last made for (they're made again only when one of these changes).
        public bool Shown, ShownReplaced;
        public string ShownFile, ShownNote;
        public UILabel Path;
        public KAButton Original;
        public string Note;
    }

    /// <summary>A page's scrolling panel and its sections.</summary>
    private sealed class Panel
    {
        public float Top;
        public Transform Content;
        public UIScrollView Scroll;
        public readonly List<Section> Sections = new();
    }

    private Panel paintPanel;

    private void BuildPaint(Transform page)
    {
        Panel panel = paintPanel = BuildPanel(page);
        AddSection(panel, "Colours", 208, BuildColours);
        foreach (Map m in new[] { Map.Detail, Map.Mask, Map.Normal })
            AddSection(panel, m.ToString(), 154, s => BuildMap(s, m));
        LayoutSections(panel);
        panel.Scroll.ResetPosition();
    }

    /// <summary>A clipped panel above the sidebar's, moved by a scroll view (wheel and scrollbar; no dragging: the
    /// palette takes drags).</summary>
    private Panel BuildPanel(Transform page, float top = ClipTop)
    {
        GameObject content = Child(page, "Scroll");
        UIPanel clip = content.AddComponent<UIPanel>();
        clip.depth = 21;
        clip.clipping = UIDrawCall.Clipping.SoftClip;
        clip.baseClipRegion = new Vector4(ScrollX, (top + ClipBottom) / 2, ScrollWidth, top - ClipBottom);
        clip.clipSoftness = new Vector2(0, 6);
        UIScrollView scroll = content.AddComponent<UIScrollView>();
        scroll.movement = UIScrollView.Movement.Vertical;
        scroll.dragEffect = UIScrollView.DragEffect.MomentumAndSpring;
        scroll.restrictWithinPanel = true;
        scroll.disableDragIfFits = true;
        scroll.scrollWheelFactor = 800f; // this NGUI scales wheel input by the UI root's tiny world scale (ModSettings)
        scroll.showScrollBars = UIScrollView.ShowCondition.OnlyIfNeeded;
        AddScrollBar(page, scroll, top);
        return new Panel { Top = top, Content = content.transform, Scroll = scroll };
    }

    /// <summary>The Graphics settings' scrollbar, right of the panel (in the sidebar's panel, which isn't clipped).</summary>
    private void AddScrollBar(Transform page, UIScrollView scroll, float top)
    {
        const float inset = 26; // room for the arrows at either end
        float height = top - ClipBottom - 2 * inset;
        GameObject bar = Copy(options, ScrollBarPath, page, "ScrollBar", ScrollX + ScrollWidth / 2f + 16, top - inset, g =>
        {
            foreach (string part in new[] { "Background", "Foreground" })
            {
                UIWidget w = g.transform.Find(part).GetComponent<UIWidget>();
                w.height = Mathf.RoundToInt(height);
                if (w.GetComponent<BoxCollider>() is { } c)
                    c.size = new Vector3(c.size.x, height, c.size.z);
            }
            g.transform.Find("ArrowDown").localPosition = new Vector3(0, -height - 14, 0);
            foreach (UIWidget w in g.GetComponentsInChildren<UIWidget>(true))
                w.enabled = true;
        });
        scroll.verticalScrollBar = bar.GetComponent<UIScrollBar>();
    }

    /// <summary>A section: a header row (arrow, title, a summary on the right) that opens and closes its body.</summary>
    private Section AddSection(Panel panel, string title, float bodyHeight, Action<Section> build)
    {
        Transform content = panel.Content;
        Section s = new() { BodyHeight = bodyHeight };
        int w = ScrollWidth - 4;
        GameObject header = Copy(options, TogglePath, content, "Header" + title, ScrollX, 0, g =>
        {
            g.transform.Find("IcoPlayerName")?.gameObject.SetActive(false);
            g.transform.Find("IcoCheckmark")?.gameObject.SetActive(false);
            UIWidget bg = g.transform.Find("Background").GetComponent<UIWidget>();
            bg.width = w;
            bg.height = HeaderHeight;
            UILabel label = g.GetComponentInChildren<UILabel>(true);
            label.pivot = UIWidget.Pivot.Left;
            label.alignment = NGUIText.Alignment.Left;
            label.transform.localPosition = new Vector3(-w / 2f + 38, 0, label.transform.localPosition.z);
            label.width = 150;
            label.height = HeaderHeight - 8;
            label.fontSize = 22;
            label.overflowMethod = UILabel.Overflow.ShrinkContent;
            BoxCollider box = g.GetComponent<BoxCollider>();
            box.size = new Vector3(w, HeaderHeight, box.size.z);
            box.center = Vector3.zero;
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true;
        });
        header.GetComponent<KAWidget>().SetText(title);
        int bgDepth = header.transform.Find("Background").GetComponent<UIWidget>().depth;
        UISprite arrow = Sprite(options, ArrowPath, header.transform, "Arrow", -w / 2f + 18, 0, 20, 17, bgDepth + 2);
        foreach (Collider c in arrow.GetComponents<Collider>())
            Object.DestroyImmediate(c);
        s.Arrow = arrow.transform;
        s.Summary = Label(header.transform, "Summary", w / 2f - 64, 0, 112, 30, 15, "", Faint);
        s.Summary.pivot = UIWidget.Pivot.Right;
        s.Summary.alignment = NGUIText.Alignment.Right;
        s.Summary.transform.localPosition = new Vector3(w / 2f - 10, 0, 0);
        s.Summary.depth = bgDepth + 2;
        s.Header = header.transform;
        OnClick(header, () =>
        {
            s.Open = !s.Open;
            LayoutSections(panel);
        });

        s.Body = Child(content, title + "Body").transform;
        panel.Sections.Add(s);
        build(s);
        return s;
    }

    /// <summary>Stacks the headers and the open sections' bodies from the top, then lets the scroll view re-measure.</summary>
    private void LayoutSections(Panel panel)
    {
        float y = panel.Top - 4;
        foreach (Section s in panel.Sections)
        {
            s.Header.localPosition = new Vector3(ScrollX, y - HeaderHeight / 2f, 0);
            s.Arrow.localRotation = Quaternion.Euler(0, 0, s.Open ? 0 : 90); // down when open, right when closed
            if (s.Header.GetComponent<KAToggleButton>() is { } toggle && toggle.IsChecked() == s.Open)
                toggle.SetChecked(!s.Open); // the row's own look: light when unchecked (open), dark when checked
            y -= HeaderHeight + 6;
            s.Body.gameObject.SetActive(s.Open);
            if (s.Open)
            {
                s.Body.localPosition = new Vector3(ScrollX, y, 0);
                y -= s.BodyHeight;
            }
            y -= 6;
        }
        panel.Scroll.InvalidateBounds();
        panel.Scroll.RestrictWithinBounds(true);
        panel.Scroll.UpdateScrollbars(true);
    }

    // ------------------------------------------------------------------ Paint: Colours

    private static readonly string[] SlotButtons = { "SkinColorBtn", "PatternColorBtn", "DetailColorBtn" };
    private UITexture palette;
    private Transform marker;
    private readonly KAToggleButton[] slotButtons = new KAToggleButton[3];
    private readonly UIWidget[] swatches = new UIWidget[3];
    private int slot;
    private bool picking, picked, markerPlaced;
    private Color32[] palettePixels;

    private void BuildColours(Section section)
    {
        Transform body = section.Body;
        // The customisation window's colour picker, as it is there, smaller (385 × 262 at full size).
        Transform colours = Child(body, "Colours").transform;
        colours.localPosition = new Vector3(0, -78, 0); // its frame from 6 below the header to 206
        colours.localScale = Vector3.one * 0.72f;
        GameObject picker = Copy(custom, PickerPath, colours, "Palette", 0, 0);
        palette = picker.transform.Find("Background").GetComponent<UITexture>();
        // Its frame (and the strip the slots stand on) taller at the bottom: the round slot buttons overhang it there.
        foreach (string part in new[] { "BkgInfoTooltip", "BkgBasePreviewBuy" })
        {
            UIWidget w = picker.transform.Find(part).GetComponent<UIWidget>();
            Vector3 at = w.transform.localPosition;
            w.height += 32;
            w.transform.localPosition = at - new Vector3(0, 16, 0);
        }
        UIEventListener.Get(picker).onPress += (_, down) => picking = down;
        marker = Copy(custom, MarkerPath, colours, "Marker", 0, 20).transform;
        Transform slotRow = Child(colours, "Slots").transform;
        for (int i = 0; i < 3; i++)
        {
            int s = i;
            GameObject b = Copy(custom, SlotsPath + SlotButtons[i], slotRow, Painter.Slots[i], (i - 1) * 84, -118); // centred: no Reset
            slotButtons[i] = b.GetComponent<KAToggleButton>();
            slotButtons[i]._Grouped = true;
            swatches[i] = b.transform.Find("Background").GetComponent<UIWidget>();
            OnClick(b, () => SelectSlot(s));
        }
        SelectSlot(0);
    }

    private void SelectSlot(int s)
    {
        slot = s;
        slotButtons[s].SetChecked(true);
        PlaceMarker();
    }

    // ------------------------------------------------------------------ Paint: Detail, Mask, Normal

    /// <summary>The map's image beside Change and Use default (one above the other), and under them where the image
    /// comes from. Use default is greyed out while the map is the game's own: going back to it isn't the same as
    /// changing to an exported copy of it.</summary>
    private void BuildMap(Section s, Map m)
    {
        Transform body = s.Body;
        s.Map = m;
        // The ovals can't be shorter than their rims (61): scaled to 0.72 they draw 44 high, from 4 below the header
        // to 48 and from 56 to 100; the image beside them, the path under them.
        s.Thumb = Thumb(body, "Thumb", -98, -52);
        Button(body, "Change", 40, -26, 170, 40, "Change…", 18, () => Change(s, m), scale: 0.72f);
        s.Original = Button(body, "Original", 40, -78, 170, 40, "Use default", 18, () =>
        {
            DevScene.Painter?.Restore(m);
            s.Note = null;
        }, scale: 0.72f);
        s.Path = Label(body, "Path", 0, -126, ScrollWidth - 12, 48, 14, "", Faint); // wrapped by hand, at its slashes
    }

    /// <summary>Picks an image file for a map in the system's file chooser (starting in the Textures folder).</summary>
    private void Change(Section s, Map m)
    {
        if (!FileDialog.Choose($"{m}: choose an image", Painter.TexturesDir, folder: false, file =>
            {
                s.Note = file == null || DevScene.Painter?.Replace(m, file) == true ? null : "couldn't read it";
            }))
        {
            s.Note = FileDialog.Busy ? "a chooser is open" : "no file chooser";
            return;
        }
        s.Note = "choosing…";
    }

    /// <summary>A path in lines of at most <paramref name="max"/> characters, broken after its slashes (NGUI only
    /// breaks at spaces, and shrinks the text to nothing rather than break a long word).</summary>
    private static string WrapPath(string path, int max)
    {
        System.Text.StringBuilder sb = new();
        int line = 0;
        foreach (string part in Regex.Split(path, "(?<=[/\\\\])"))
        {
            string p = part;
            while (p.Length > 0)
            {
                if (line > 0 && line + p.Length > max)
                {
                    sb.Append('\n');
                    line = 0;
                }
                int take = Math.Min(p.Length, max - line); // a part longer than a line is cut
                sb.Append(p, 0, take);
                line += take;
                p = p.Substring(take);
            }
        }
        return sb.ToString();
    }

    /// <summary>An item cell of the customisation window as a thumbnail: without its item's extras (price, lock,
    /// quantity...) or its rarity script.</summary>
    private UITexture Thumb(Transform parent, string name, float x, float y)
    {
        GameObject cell = Copy(custom, CellPath, parent, name, x, y, g =>
        {
            foreach (Transform c in g.transform.Cast<Transform>().ToList())
                if (c.name != "Background" && c.name != "TemplateBkg")
                    Object.DestroyImmediate(c.gameObject);
            foreach (MonoBehaviour b in g.GetComponents<MonoBehaviour>())
                if (b is not KAWidget)
                    Object.DestroyImmediate(b);
            foreach (Collider c in g.GetComponents<Collider>())
                Object.DestroyImmediate(c);
            g.transform.localScale = Vector3.one * 0.66f;
        });
        UITexture t = cell.transform.Find("Background").GetComponent<UITexture>();
        t.enabled = true;
        return t;
    }

    // ------------------------------------------------------------------ Paint: per frame

    private readonly Dictionary<UILabel, string> shownText = new();

    private void Show(UILabel label, string text)
    {
        if (shownText.TryGetValue(label, out string old) && old == text)
            return;
        shownText[label] = text;
        SetText(label, text);
    }

    private void TickPaint()
    {
        Painter painter = DevScene.Painter;
        if (painter == null || palette == null)
            return;
        float wheel = Input.mouseScrollDelta.y;
        if (HasMouse && wheel != 0 && !picking)
            paintPanel.Scroll.Scroll(wheel * 0.1f); // as NGUI's own wheel delta: a tenth per notch

        for (int i = 0; i < 3; i++)
            if (swatches[i].color != painter.GetColor(i))
                swatches[i].color = painter.GetColor(i);
        foreach (Section s in paintPanel.Sections)
        {
            if (s.Map is not { } m)
                continue;
            Texture t = painter.Preview(m);
            if (s.Thumb.mainTexture != t)
                s.Thumb.mainTexture = t;
            bool replaced = painter.IsReplaced(m);
            string file = painter.ReplacedFile(m);
            if (s.Shown && s.ShownReplaced == replaced && s.ShownFile == file && ReferenceEquals(s.ShownNote, s.Note))
                continue; // strings only when something changed
            (s.Shown, s.ShownReplaced, s.ShownFile, s.ShownNote) = (true, replaced, file, s.Note);
            Show(s.Path, replaced ? WrapPath(FileDialog.ToUnix(file) ?? file, 40) : "Default, in the dragon's bundle: " + painter.OriginalName(m));
            Show(s.Summary, s.Note ?? (replaced ? System.IO.Path.GetFileName(file) : "default"));
            if ((s.Original.GetState() == KAUIState.DISABLED) == replaced)
                s.Original.SetDisabled(!replaced);
        }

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
    private Transform playPage;
    private int builtClips; // how many clips the lists were made for
    private string category = "Idle", shownClip;
    private KAToggleButton loopToggle;

    private void BuildPlay(Transform page)
    {
        playPage = page;
        Transform column = Child(page, "Categories").transform;
        for (int i = 0; i < Categories.Length; i++)
        {
            string c = Categories[i];
            categoryTabs[c] = TabButton(column, "Cat" + c, -112, InsetTop - 36 - i * 54, 84, 46, c, 18, down: false, () => ShowCategory(c));
        }
        loopToggle = Toggle(page, "Loop", 0, -264, Width - 64, 50, "Loop", DevScene.Loop, on => DevScene.SetLoop(on));
        BuildClipLists();
        ShowCategory(category);
    }

    /// <summary>One button per clip, in its category's column (the clips arrive with the dragon; made again if they
    /// change). Scaled to 0.7, a button draws 43 high: 50 apart.</summary>
    private void BuildClipLists()
    {
        if (playPage == null || DevScene.Clips.Count == 0 || DevScene.Clips.Count == builtClips)
            return;
        foreach (GameObject list in clipLists.Values)
            Object.Destroy(list);
        clipLists.Clear();
        clipButtons.Clear();
        builtClips = DevScene.Clips.Count;
        shownClip = null;
        foreach (string c in Categories)
            clipLists[c] = Child(playPage, "Clips" + c);
        var byCategory = DevScene.Clips.Select((clip, index) => (clip, index)).GroupBy(x => Category(x.clip));
        foreach (var group in byCategory)
        {
            int row = 0;
            foreach (var (clip, index) in group.OrderBy(x => x.clip))
            {
                clipButtons[clip] = Button(clipLists[group.Key].transform, "Clip" + clip, 50, InsetTop - 30 - row++ * 50, 196, 40,
                    Pretty(clip), 17, () => DevScene.Play(DevScene.Pet, index), scale: 0.7f);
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
        // The playing clip's button in gold.
        foreach (var b in clipButtons)
            Highlight(b.Value, b.Key == clip);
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

    private UILabel Label(Transform parent, string name, float x, float y, int w, int h, int size, string text, Color? color = null, int lines = 0)
    {
        UILabel l = Copy(options, LabelPath, parent, name, x, y).GetComponent<UILabel>();
        l.overflowMethod = UILabel.Overflow.ShrinkContent;
        l.maxLineCount = lines; // first: with ShrinkContent its setter re-fits the label to its text (MakePixelPerfect)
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
                label.width = Mathf.Max(20, w - (w < 120 ? 16 : 36)); // the oval's ends: less room in a small one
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
    private KAButton Button(Transform parent, string name, float x, float y, int w, int h, string text, int fontSize, Action onClick,
                            float scale = 1)
    {
        // Its ovals can't be drawn shorter than their rims (61 high), so a smaller button is a scaled one: the sizes
        // here are as seen.
        GameObject go = Copy(options, ButtonPath, parent, name, x, y, g =>
        {
            Fit(g, Mathf.RoundToInt(w / scale), Mathf.RoundToInt(h / scale), Mathf.RoundToInt(fontSize / scale));
            g.transform.localScale = Vector3.one * scale;
        });
        KAButton b = go.GetComponent<KAButton>();
        b.SetText(text);
        OnClick(go, onClick);
        return b;
    }

    /// <summary>A tab (Settings: Gameplay). Siblings form a radio group. The game's tabs stand in a column, and their
    /// background fades out to the right, into the page beside them; <paramref name="down"/> turns that fade
    /// downwards, for a row of tabs over the page.</summary>
    private KAToggleButton TabButton(Transform parent, string name, float x, float y, int w, int h, string text, int fontSize, bool down, Action onClick)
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
            label.maxLineCount = 1; // shrunk to fit, not wrapped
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
