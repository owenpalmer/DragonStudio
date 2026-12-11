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
/// The studio's UI: a bar along the top (title, the modes Shape / Texture / Animations, Show bones, help, Back to game),
/// a panel on the left with one page per mode (in Shape: what's selected, its values, options and actions), a panel on
/// the right in Shape mode (the shapes to drag on, the list of controls) and a line of hints along the bottom for
/// what's selected. It's made only of copies of the game's own widgets, taken from two windows' prefabs that load in the dev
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

    // Layout in UI pixels: the game's UI camera shows 768 of them from top to bottom, whatever the window's size. The
    // top bar is BarHeight high, the whole width. The left panel's origin is the screen's left middle plus
    // (Margin + Width / 2, 0); it spans 314 (top) to -374. Pages draw inside the inset: x within ±158, y from 298 to
    // -358. The right panel (Shape mode) is the same height, RightWidth wide, Margin from the right edge.
    private const int Width = 352, Height = 688, Margin = 12, BarHeight = 64, RightWidth = 320;
    private const float Top = 384 - BarHeight - 6, InsetTop = Top - 16, InsetBottom = Top - Height + 16;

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
    private bool sliding; // a slider (or anything on the UI) is being dragged: the sliders aren't set from the selection

    /// <summary>The mouse is on the sidebar, or a press that started there is still held: the editor and the camera
    /// leave it alone.</summary>
    public bool HasMouse { get; private set; }

    /// <summary>Is this screen point on the UI: a panel or the top bar? (A part dropped there is put back or gone.)</summary>
    public bool Covers(Vector2 screen) => root != null && (screen.x <= ViewLeft || screen.x >= ViewRight || screen.y >= ViewTop);

    private bool Built => root != null && root.activeInHierarchy;
    private static float Unit => Screen.height / 768f; // pixels per UI unit

    /// <summary>The view of the dragon is what the UI leaves free, in pixels: right of the left panel...</summary>
    public float ViewLeft => Built ? (Margin + Width) * Unit : 0;

    /// <summary>...left of the right panel (when it's shown: Shape mode)...</summary>
    public float ViewRight => Built && rightBar != null && rightBar.activeSelf ? Screen.width - (Margin + RightWidth) * Unit : Screen.width;

    /// <summary>...and below the top bar (from the screen's bottom).</summary>
    public float ViewTop => Built ? Screen.height - BarHeight * Unit : Screen.height;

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
        BuildHelp();
        BuildTopBar(modes);
        BuildRight();
        BuildHint();
        BuildShape(pages[StudioMode.Shape].transform);
        BuildPaint(pages[StudioMode.Paint].transform);
        BuildPlay(pages[StudioMode.Play].transform);
        SetMode(Mode);
    }

    /// <summary>A child of the UI's root kept at one side or corner of the screen.</summary>
    private GameObject Anchored(string name, UIAnchor.Side side)
    {
        GameObject go = Child(root.transform, name);
        UIAnchor a = go.AddComponent<UIAnchor>();
        a.side = side;
        a.runOnlyOnce = false;
        return go;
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
            ("Right drag (or left)", "Orbit"),
            ("Middle drag", "Pan"),
            ("Wheel", "Zoom"),
            ("F", "Focus on the selection"),
        }),
        ("Shape: selecting", new[]
        {
            ("Click a control, bone, part", "Select it: its handles appear"),
            ("Hover the dragon", "It holds its default pose"),
            ("Click empty space", "Nothing selected, it animates"),
            ("Double-click a control", "Edit its bones"),
            ("Esc", "Up a level, or nothing selected"),
            ("M", "Mirror left / right on or off"),
            ("R / Ctrl+R", "Reset the selection / everything"),
            ("Show bones", "Bones and controls on or off"),
        }),
        ("Shape: the handles", new[]
        {
            ("End arrow", "Length"),
            ("Ring", "Thickness (bone, control)"),
            ("Ball", "Size (control, part): drag out"),
            ("Four arrows", "Move a part over the skin"),
            ("Wheel on the selection", "Its thickness or size"),
            ("Delete", "Remove the selected part"),
        }),
    };

    private static readonly (string Title, (string Key, string Does)[] Rows)[] HelpRight =
    {
        ("Shape: adding parts", new[]
        {
            ("Drag a shape in", "Add it to the dragon"),
            ("Drop it off the dragon", "It goes back (a new one: gone)"),
            ("New part", "A shape cut from the dragon:"),
            ("Point at the dragon", "What a bone moves lights up"),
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
        ("Saving", new[]
        {
            ("Automatic", "Per species, as you go"),
            ("Back to game", "Broad Wing Nadders wear it"),
            ("", "Only you see it: not online"),
        }),
    };

    /// <summary>The help window (its ? button is on the top bar): the Settings window's backdrop, the hotkeys popup's
    /// close button, and what each mouse move and key does.</summary>
    private void BuildHelp()
    {
        GameObject centre = Anchored("Anchor-Center", UIAnchor.Side.Center);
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
    private UILabel HelpLabel(Transform parent, string name, float x, float y, float width, int size, string text, Color color,
                              int height = HelpRow)
    {
        UILabel l = Label(parent, name, x + width / 2, y, Mathf.RoundToInt(width), height, size, text, color, lines: 1);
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

    private UISprite barBase, barFrame;
    private BoxCollider barBlock;
    private int barWidth;
    private KAToggleButton showBonesToggle;

    /// <summary>The bar along the top, the screen's width: the title and species on the left; the modes in the middle,
    /// as in Spore's editors (the current one in gold); Show bones, the ? (the journal's help button) and, over the game,
    /// Back to game on the right. On the Settings window's dark base in its metal frame, like the panels.</summary>
    private void BuildTopBar(StudioMode[] modes)
    {
        Transform top = Anchored("Anchor-Top", UIAnchor.Side.Top).transform;
        const float y = -BarHeight / 2f;
        barBase = Sprite(options, BasePath, top, "BarBase", 0, y, 1200, BarHeight, -30);
        barFrame = Sprite(options, FramePath, top, "BarFrame", 0, y + 3, 1200 - 14, BarHeight - 8, -29);
        barBlock = barBase.gameObject.AddComponent<BoxCollider>(); // clicks on it stay off the dragon
        FitBar();
        const int w = 132, gap = 8;
        for (int i = 0; i < modes.Length; i++)
        {
            StudioMode mode = modes[i];
            modeButtons[mode] = Button(top, "Mode" + mode, (i - (modes.Length - 1) / 2f) * (w + gap), y, w, 42,
                Title(mode), 21, () => SetMode(mode), scale: 0.8f);
        }

        Transform left = Anchored("Anchor-TopLeft", UIAnchor.Side.TopLeft).transform;
        HelpLabel(left, "Title", Margin + 16, -20, 320, 21, "Dragon Studio", Color.white, height: 24);
        HelpLabel(left, "Species", Margin + 16, -39, 320, 14, DevScene.SpeciesTitle, Faint, height: 16);

        Transform right = Anchored("Anchor-TopRight", UIAnchor.Side.TopRight).transform;
        float x = -Margin - 4;
        if (GameSession.Active)
        {
            Button(right, "BackToGame", x - 76, y, 152, 42, "Back to game", 19, DevScene.RequestClose, scale: 0.8f);
            x -= 164;
        }
        helpButton = Sprite(custom, HelpSpritePath, right, "HelpButton", x - 26, y, 54, 47, 10);
        helpButton.spriteName = HelpUp;
        helpButton.gameObject.AddComponent<BoxCollider>().size = new Vector3(54, 47, 1);
        UIEventListener events = UIEventListener.Get(helpButton.gameObject);
        events.onHover += (_, over) => helpButton.spriteName = over ? HelpLit : HelpUp;
        events.onPress += (_, down) => helpButton.spriteName = down ? HelpDown : HelpLit;
        OnClick(helpButton.gameObject, () => SetHelp(!HelpOpen));
        x -= 64;
        showBonesToggle = Toggle(right, "ShowBones", x - 88, y, 176, 42, "Show bones", ShowBones, on => ShowBones = on);
    }

    /// <summary>The bar's sprites as wide as the screen (in UI units: 768 high, so the width follows the window's shape).</summary>
    private void FitBar()
    {
        int width = Mathf.CeilToInt(Screen.width / Unit) + 4;
        if (width == barWidth || barBase == null)
            return;
        barWidth = width;
        barBase.width = width;
        barFrame.width = width - 14;
        barBlock.size = new Vector3(width, BarHeight, 1);
    }

    // ------------------------------------------------------------------ the right panel (Shape): shapes and controls

    private GameObject rightBar;
    private Panel libraryPanel;
    private Section shapesSection, controlsSection;
    private const float RightScrollX = -14;
    private const int RightScrollWidth = RightWidth - 76;

    /// <summary>On the right in Shape mode: the shapes to drag onto the dragon (and New part), and the list of controls
    /// (folded: making and managing controls comes after editing them). A scrolling panel like the left one's.</summary>
    private void BuildRight()
    {
        Transform anchor = Anchored("Anchor-Right", UIAnchor.Side.Right).transform;
        rightBar = Child(anchor, "RightPanel");
        Transform side = rightBar.transform;
        side.localPosition = new Vector3(-(Margin + RightWidth / 2f), 0, 0);
        float middle = Top - Height / 2f;
        UISprite b = Sprite(options, BasePath, side, "Base", 0, middle, RightWidth, Height, -30);
        Sprite(options, FramePath, side, "Frame", 0, middle + 8, RightWidth - 24, Height - 18, -29);
        Sprite(options, InsetPath, side, "Inset", 0, (InsetTop + InsetBottom) / 2, RightWidth - 36, Mathf.RoundToInt(InsetTop - InsetBottom), -28);
        b.gameObject.AddComponent<BoxCollider>().size = new Vector3(RightWidth, Height, 1); // clicks on it stay off the dragon
        libraryPanel = BuildPanel(side, ClipTop, RightScrollX, RightScrollWidth);
        shapesSection = AddSection(libraryPanel, "Shapes", 160, _ => { }); // filled per Parts (RefreshShapeTiles)
        controlsSection = AddSection(libraryPanel, "Controls", 52, _ => { }); // filled per editor (BuildControlRows)
        controlsSection.Open = false;
        LayoutSections(libraryPanel);
        libraryPanel.Scroll.ResetPosition();
    }

    // ------------------------------------------------------------------ the hint line along the bottom

    private Transform hintAt;
    private UISprite hintBase;
    private UILabel hint;
    private (StudioMode, Selection, int, bool) hintShown;
    private bool hintMade;
    private float hintLeft = -1, hintRight = -1;

    /// <summary>One line (two if need be) of what the mouse and keys do with what's selected, along the bottom of the
    /// view (the ? window has them all). It takes no clicks: the dragon is under it.</summary>
    private void BuildHint()
    {
        hintAt = Child(Anchored("Anchor-Bottom", UIAnchor.Side.Bottom).transform, "Hint").transform;
        hintBase = Sprite(options, InsetPath, hintAt, "Base", 0, 30, 500, 48, -30);
        hint = Label(hintAt, "Text", 0, 30, 480, 40, 17, "", lines: 2);
    }

    private void RefreshHint()
    {
        // Centred in the view, as wide as it (it changes with the right panel and the window).
        float left = ViewLeft / Unit, right = ViewRight / Unit, width = Screen.width / Unit;
        if (left != hintLeft || right != hintRight)
        {
            hintLeft = left;
            hintRight = right;
            hintAt.localPosition = new Vector3((left + right) / 2 - width / 2, 0, 0);
            int w = Mathf.RoundToInt(right - left - 28);
            hintBase.width = w;
            hint.width = w - 24;
        }
        PartMaker maker = DevScene.Maker;
        int making = maker is { Busy: true } && Mode == StudioMode.Shape ? maker.Picking ? 1 : 2 : 0;
        var now = (Mode, shownKind, making, DevScene.Editor?.InsideName != null);
        if (hintMade && hintShown.Equals(now))
            return;
        hintMade = true;
        hintShown = now;
        const string gap = "      ";
        SetText(hint, Mode switch
        {
            StudioMode.Paint => "Pick a slot, then its colour on the palette\nChange…: your own image for a map",
            StudioMode.Play => "Click an animation to play it\nSpace / Backspace: next / previous",
            _ when making == 1 => "Point at the dragon: what a bone moves lights up\nClick: take it" + gap + "Esc: cancel",
            _ when making == 2 => "Name it, then Save part\nSpace / Backspace: its animations" + gap + "Esc: cancel",
            _ => shownKind switch
            {
                Selection.Bone => "End arrow: length" + gap + "Ring or wheel: thickness\nR: reset" + gap + "M: mirror" + gap + "F: focus" + gap + "Esc: back",
                Selection.Control => "End arrow: length" + gap + "Ring: thickness" + gap + "Ball or wheel: size\nDouble-click: its bones" + gap + "R: reset" + gap + "M: mirror" + gap + "Esc: back",
                Selection.Part => "Arrows: move" + gap + "Tip arrow: length\nBall or wheel: size" + gap + "Delete: remove" + gap + "M: mirror",
                _ when now.Item4 => "Inside a control: click one of its bones\nEsc, or double-click empty space: back out",
                _ => "Click a control, a bone or a part to edit it\nDouble-click a control: its bones" + gap + "Drag shapes in",
            },
        });
    }

    private void SetMode(StudioMode mode)
    {
        Mode = mode;
        foreach (var page in pages)
            page.Value.SetActive(page.Key == mode);
        if (rightBar != null)
            rightBar.SetActive(mode == StudioMode.Shape);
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
        sliding = held && pressStartedHere;
        FitBar();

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
        if (saveOnRelease != null && !Input.GetMouseButton(0))
        {
            Action save = saveOnRelease;
            saveOnRelease = null;
            save();
        }
        if (Mode == StudioMode.Shape)
        {
            RefreshSelection();
            RefreshLibrary();
        }
        RefreshMaker();
        RefreshHint();
        if (showBonesToggle != null && showBonesToggle.IsChecked() != ShowBones)
            showBonesToggle.SetChecked(ShowBones);
        FileDialog.Tick();
        if (Mode == StudioMode.Paint)
            TickPaint();
        RefreshPlay();
        RefreshTicks();
        TickHelp();
    }

    // ------------------------------------------------------------------ Shape: the left panel, what's selected

    private const string NameFieldPath = "Anchor-Center/DragonDetails/TxtEditDragonName"; // in the customisation window
    private const int PanelW = Width - 52; // the left panel's rows, centred
    private const float BoxY = InsetTop - 52, TitleY = InsetTop - 30, SubY = InsetTop - 74, RowsTop = InsetTop - 128;

    /// <summary>What the left panel shows: the kind of thing selected (the bone editor's or the parts').</summary>
    private enum Selection
    {
        None,
        Bone,
        Control,
        Part,
    }

    /// <summary>A slider for a factor, on a log scale (×0.5 and ×2 equally far from ×1), its value written beside it.</summary>
    private sealed class ValueRow
    {
        public GameObject Go;
        public UISlider Slider;
        public UILabel Value;
        public float Min = 0.25f, Max = 4f;
        public int ShownHundredths = int.MinValue;
    }

    private GameObject selectionPage, noneGroup, boneGroup, controlGroup, partGroup;
    private Selection shownKind = (Selection)(-1);
    private UILabel selTitle, selSub;
    private UIInput controlName;
    private object nameFor; // the control whose name the field holds
    private ValueRow boneLength, boneThickness, controlLength, controlThickness, controlSize, partSize, partLength;
    private KAToggleButton boneMirror, controlMirror, partMirror, alongSkin, keepsAngle, otherSide;
    private KAButton makeControl, deleteControl;
    private UILabel deleteControlText;
    private Action saveOnRelease; // a slider was dragged: saved once the button is up
    private (Selection, object, string, int, bool, bool) shownHeader;
    private bool headerShown;

    /// <summary>The Shape page: a box naming what's selected (a control's name can be typed over), then that thing's
    /// values, options and actions; rarer actions at the bottom, under More. In place of all that while a part is being
    /// made: the part maker's steps.</summary>
    private void BuildShape(Transform page)
    {
        selectionPage = Child(page, "Selection");
        Transform t = selectionPage.transform;
        Box(t, "SelBox", 0, BoxY, PanelW, 92);
        selTitle = Label(t, "Title", 0, TitleY, PanelW - 20, 36, 24, "");
        controlName = NameField(t, "ControlName", 0, TitleY - 4, PanelW - 32);
        controlName.gameObject.SetActive(false);
        selSub = Label(t, "Sub", 0, SubY, PanelW - 20, 40, 17, "", Faint, lines: 2);
        noneGroup = BuildNothing(t);
        boneGroup = BuildBone(t);
        controlGroup = BuildControl(t);
        partGroup = BuildPart(t);
        BuildNewPart(page);
    }

    private GameObject BuildNothing(Transform parent)
    {
        GameObject g = Child(parent, "Nothing");
        Transform t = g.transform;
        HelpLabel(t, "Whole", -PanelW / 2f + 4, RowsTop, PanelW, 17, "The whole dragon", Faint, height: 26);
        Button(t, "ResetAll", 0, RowsTop - 42, PanelW - 20, 40, "Reset all proportions", 18, () => DevScene.Editor?.ResetAll(), scale: 0.72f);
        return g;
    }

    private GameObject BuildBone(Transform parent)
    {
        GameObject g = Child(parent, "Bone");
        Transform t = g.transform;
        boneLength = FactorRow(t, "Length", RowsTop, f => EditBones(e => e.SetSelectedLength(f)));
        boneThickness = FactorRow(t, "Thickness", RowsTop - 50, f => EditBones(e => e.SetSelectedRadius(f)));
        boneMirror = Toggle(t, "Mirror", 0, RowsTop - 106, PanelW, 48, "Mirror left / right", true, SetEditorMirror);
        Button(t, "Reset", 0, RowsTop - 160, 160, 40, "Reset", 18, () => DevScene.Editor?.ResetSelected(), scale: 0.72f);
        HelpLabel(t, "More", -PanelW / 2f + 4, RowsTop - 214, PanelW, 17, "More", Faint, height: 26);
        makeControl = Button(t, "MakeControl", 0, RowsTop - 252, PanelW - 20, 40, "Make this bone a control", 18,
            () => DevScene.Editor?.AddControl(), scale: 0.72f);
        return g;
    }

    private GameObject BuildControl(Transform parent)
    {
        GameObject g = Child(parent, "Control");
        Transform t = g.transform;
        // Length and thickness go on every bone in it (on top of their own), size scales the whole branch.
        controlLength = FactorRow(t, "Length", RowsTop, f => EditBones(e => e.SetSelectedLength(f)));
        controlThickness = FactorRow(t, "Thickness", RowsTop - 50, f => EditBones(e => e.SetSelectedRadius(f)));
        controlSize = FactorRow(t, "Size", RowsTop - 100, f => EditBones(e => e.SetSelectedSize(f)));
        controlMirror = Toggle(t, "Mirror", 0, RowsTop - 156, PanelW, 48, "Mirror left / right", true, SetEditorMirror);
        Button(t, "Reset", -77, RowsTop - 210, 142, 40, "Reset", 18, () => DevScene.Editor?.ResetSelected(), scale: 0.72f);
        Button(t, "EditBones", 77, RowsTop - 210, 142, 40, "Edit its bones", 18, () => DevScene.Editor?.EnterSelected(), scale: 0.72f);
        HelpLabel(t, "More", -PanelW / 2f + 4, RowsTop - 264, PanelW, 17, "More", Faint, height: 26);
        deleteControl = Button(t, "Delete", 0, RowsTop - 302, PanelW - 20, 40, "Delete control", 18,
            () => DevScene.Editor?.RemoveControl(), scale: 0.72f);
        deleteControlText = deleteControl.GetComponentInChildren<UILabel>(true);
        return g;
    }

    private GameObject BuildPart(Transform parent)
    {
        GameObject g = Child(parent, "Part");
        Transform t = g.transform;
        partSize = FactorRow(t, "Size", RowsTop, f => EditParts(p => p.SetSelectedSize(f)));
        partLength = FactorRow(t, "Length", RowsTop - 50, f => EditParts(p => p.SetSelectedLength(f)));
        // Mirrored: a twin on the other side, edited with it (M too).
        partMirror = Toggle(t, "Mirror", 0, RowsTop - 106, PanelW, 48, "Mirror left / right", false, on => DevScene.Parts?.SetMirroring(on));
        // Which way it points (one or the other, like two radio buttons): out of the skin, or at its own angle.
        HelpLabel(t, "Points", -PanelW / 2f + 4, RowsTop - 150, PanelW, 17, "Points", Faint, height: 26);
        alongSkin = Toggle(t, "AlongSkin", 0, RowsTop - 186, PanelW, 48, "Along the skin", false, _ => DevScene.Parts?.SetKeepsAngle(false));
        keepsAngle = Toggle(t, "KeepsAngle", 0, RowsTop - 236, PanelW, 48, "Keeps its angle", false, _ => DevScene.Parts?.SetKeepsAngle(true));
        otherSide = Toggle(t, "OtherSide", 0, RowsTop - 292, PanelW, 48, "Moves with the other side", false, on => DevScene.Parts?.SetOtherSide(on));
        Button(t, "Remove", 0, RowsTop - 352, PanelW - 20, 40, "Remove part", 18, () => DevScene.Parts?.RemoveSelected(), scale: 0.72f);
        return g;
    }

    private static void SetEditorMirror(bool on)
    {
        if (DevScene.Editor != null)
            DevScene.Editor.Mirror = on;
    }

    private void EditBones(Action<BoneEditor> edit)
    {
        if (DevScene.Editor is not { } editor)
            return;
        edit(editor);
        saveOnRelease = () => DevScene.Editor?.Commit();
    }

    private void EditParts(Action<Parts> edit)
    {
        if (DevScene.Parts is not { } parts)
            return;
        edit(parts);
        saveOnRelease = () => DevScene.Parts?.Commit();
    }

    /// <summary>A row: its name on the left, the slider, the value (×1.00) on the right.</summary>
    private ValueRow FactorRow(Transform parent, string name, float y, Action<float> changed)
    {
        ValueRow row = new() { Go = Child(parent, name) };
        Transform t = row.Go.transform;
        HelpLabel(t, "Label", -PanelW / 2f + 4, y, 92, 19, name, Color.white, height: 30);
        row.Slider = Slider(t, "Slider", 12, y, 140, v => changed(Mathf.Exp(Mathf.Lerp(Mathf.Log(row.Min), Mathf.Log(row.Max), v))));
        row.Value = Label(t, "Value", PanelW / 2f - 30, y, 60, 28, 18, "", Faint);
        return row;
    }

    /// <summary>A row's slider and value from the selection (not while a slider is being dragged).</summary>
    private void Sync(ValueRow row, float value, float min, float max)
    {
        row.Min = min;
        row.Max = max;
        if (!sliding)
        {
            float v = Mathf.InverseLerp(Mathf.Log(min), Mathf.Log(max), Mathf.Log(Mathf.Max(value, 1e-4f)));
            if (Mathf.Abs(row.Slider.value - v) > 0.002f)
            {
                syncingSliders = true;
                row.Slider.value = v;
                syncingSliders = false;
            }
        }
        int hundredths = Mathf.RoundToInt(value * 100);
        if (hundredths != row.ShownHundredths)
        {
            row.ShownHundredths = hundredths;
            SetText(row.Value, "×" + F(value));
        }
    }

    private static void Check(KAToggleButton toggle, bool on)
    {
        if (toggle.IsChecked() != on)
            toggle.SetChecked(on);
    }

    /// <summary>The left panel for what's selected now: the selected part, else the bone editor's control or bone, else
    /// nothing. Texts only when something they show changed (garbage every frame means more frequent collections, which
    /// stall); sliders and ticks every frame (they follow the handles, the wheel and the keys).</summary>
    private void RefreshSelection()
    {
        BoneEditor editor = DevScene.Editor;
        Parts parts = DevScene.Parts;
        Selection kind = parts is { HasSelection: true } ? Selection.Part
            : editor is { SelectedIsControl: true } ? Selection.Control
            : editor is { HasSelection: true } ? Selection.Bone
            : Selection.None;
        if (kind != shownKind)
        {
            shownKind = kind;
            noneGroup.SetActive(kind == Selection.None);
            boneGroup.SetActive(kind == Selection.Bone);
            controlGroup.SetActive(kind == Selection.Control);
            partGroup.SetActive(kind == Selection.Part);
            controlName.gameObject.SetActive(kind == Selection.Control);
            headerShown = false;
        }
        if (editor != null)
            RefreshControlName(editor, kind == Selection.Control);

        switch (kind)
        {
            case Selection.Bone:
                Sync(boneLength, editor.SelectedLength, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Sync(boneThickness, editor.SelectedRadius, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Check(boneMirror, editor.Mirror);
                Header((kind, editor.SelectedLabel, editor.InsideName, 0, editor.Mirror && editor.SelectedHasTwin, editor.CanAddControl), () =>
                {
                    SetText(selTitle, editor.SelectedLabel);
                    SetText(selSub, (editor.InsideName is { } inside ? "a bone of " + inside : "a bone in no control") +
                                    (editor.Mirror && editor.SelectedHasTwin ? "\nand the other side" : ""));
                    makeControl.SetDisabled(!editor.CanAddControl);
                });
                break;
            case Selection.Control:
                Sync(controlLength, editor.SelectedLength, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Sync(controlThickness, editor.SelectedRadius, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Sync(controlSize, editor.SelectedSize, editor.SelectedSizeMin, editor.SelectedSizeMax);
                Check(controlMirror, editor.Mirror);
                Header((kind, editor.SelectedControlKey, null, editor.SelectedControlBones, editor.Mirror && editor.SelectedControlHasTwin,
                        editor.SelectedControlIsDefault), () =>
                {
                    SetText(selTitle, "");
                    SetText(selSub, $"a control of {editor.SelectedControlBones} bones" +
                                    (editor.Mirror && editor.SelectedControlHasTwin ? "\nand the other side" : ""));
                    SetText(deleteControlText, editor.SelectedControlIsDefault ? "Turn this control off" : "Delete control");
                });
                break;
            case Selection.Part:
                Sync(partSize, parts.SelectedSize, Parts.SizeSliderMin, Parts.SizeSliderMax);
                if (parts.SelectedCanLengthen)
                    Sync(partLength, parts.SelectedLength, Parts.LengthMin, Parts.LengthMax);
                // A click on a ticked one unticks it: the part's own setting decides, every frame.
                bool keeps = parts.SelectedKeepsAngle;
                Check(alongSkin, !keeps);
                Check(keepsAngle, keeps);
                Check(otherSide, parts.SelectedOtherSide);
                Check(partMirror, parts.SelectedMirroring);
                Header((kind, parts.SelectedKey, parts.SelectedBone, 0, parts.SelectedHasTwin, parts.SelectedHasSides), () =>
                {
                    SetText(selTitle, parts.SelectedName);
                    SetText(selSub, "a part on " + parts.SelectedBone + (parts.SelectedHasTwin ? "\nand its twin" : ""));
                    partLength.Go.SetActive(parts.SelectedCanLengthen);
                    otherSide.SetDisabled(!parts.SelectedHasSides);
                });
                break;
            default:
                Header((kind, null, editor?.InsideName, parts?.Count ?? 0, false, false), () =>
                {
                    bool inside = editor?.InsideName != null;
                    SetText(selTitle, inside ? "Inside: " + editor.InsideName : "Nothing selected");
                    SetText(selSub, inside ? "its bones and controls\nEsc: back out" : "Click a control, a bone or a part\non the dragon");
                });
                break;
        }
    }

    /// <summary>Runs <paramref name="show"/> when what the header shows has changed.</summary>
    private void Header((Selection, object, string, int, bool, bool) now, Action show)
    {
        if (headerShown && shownHeader.Equals(now))
            return;
        headerShown = true;
        shownHeader = now;
        show();
    }

    /// <summary>The control's name field: while it's typed into, it's left alone. Once it isn't (Enter, a click
    /// elsewhere), what it holds names the control it was filled for: still the selected one, as the editor handles a
    /// click on another control after this, in the same frame. Then it follows the selection.</summary>
    private void RefreshControlName(BoneEditor editor, bool control)
    {
        if (controlName.isSelected)
            return;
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

    private static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ Shape: the right panel's shapes and controls

    private void RefreshLibrary()
    {
        if (DevScene.Parts is { } parts)
            RefreshShapeTiles(parts);
        if (DevScene.Editor is { } editor)
        {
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
        }
        float wheel = Input.mouseScrollDelta.y;
        if (HasMouse && wheel != 0 && Input.mousePosition.x >= ViewRight)
            libraryPanel.Scroll.Scroll(wheel * 0.1f);
    }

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
        int width = libraryPanel.W - 12;
        float left = -width / 2f;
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
            float from = left + RowHeight + 4, to = width / 2f - (mine ? RowHeight : 0);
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
            Label(row.transform, "Text", 0, -26, width - 10, 44, 16, "None yet: select a bone, then\nMake this bone a control", Faint, lines: 2);
        }
        controlsSection.BodyHeight = n == 0 ? 52 : 4 + n * (RowHeight + RowGap);
        Show(controlsSection.Summary, n == 0 ? "" : n - on == 0 ? $"{n}" : $"{on} on, {n - on} off");
        LayoutSections(libraryPanel);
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

    private readonly List<Texture2D> icons = new();
    private readonly Dictionary<string, Texture2D> iconOf = new(); // by shape key and mesh (made once per cut)
    private readonly List<GameObject> shapeTiles = new();
    private Parts tilesFor;
    private string tilesShown;
    private const int TileColumns = 3, TileRow = 104;
    private const float TileScale = 0.6f;

    /// <summary>The shapes to add, as tiles (the customisation window's cells), three to a row: the mod's own (the
    /// spike), then the player's (cut at a bone with New part), then New part itself. Press a shape and drag it onto the
    /// dragon. Made again when the parts are (a part was saved) or the shapes change.</summary>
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
        float step = libraryPanel.W / (float)TileColumns;
        float X(int i) => -libraryPanel.W / 2f + (i % TileColumns + 0.5f) * step;
        float Y(int i) => -50 - i / TileColumns * TileRow;
        for (int i = 0; i < list.Count; i++)
        {
            (string key, string title, bool user) = list[i];
            ShapeTile(body, key, title, X(i), Y(i), IconFor(parts, key, user));
        }
        int last = list.Count;
        GameObject add = Child(body, "NewPart");
        shapeTiles.Add(add);
        UITexture tile = Thumb(add.transform, "Icon", X(last), Y(last));
        tile.transform.parent.localScale = Vector3.one * TileScale;
        NGUITools.AddWidgetCollider(tile.gameObject);
        OnClick(tile.gameObject, () => DevScene.Maker?.BeginPick());
        Label(add.transform, "Plus", X(last), Y(last) + 2, 60, 60, 52, "+", Gold);
        Label(add.transform, "Name", X(last), Y(last) - 50, Mathf.RoundToInt(step), 24, 17, "New part");
        int rows = last / TileColumns + 1;
        float below = -rows * TileRow - 12;
        Label(add.transform, "Hint", 0, below - 14, libraryPanel.W - 10, 26, 16, "Drag a shape onto the dragon", Faint);
        shapesSection.BodyHeight = -below + 34;
        LayoutSections(libraryPanel);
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
        tile.transform.parent.localScale = Vector3.one * TileScale;
        tile.mainTexture = icon;
        NGUITools.AddWidgetCollider(tile.gameObject);
        UIEventListener.Get(tile.gameObject).onPress += (_, down) =>
        {
            if (down)
                pending.Enqueue(() => DevScene.Parts?.BeginNew(shape));
        };
        Label(holder.transform, "Name", x, y - 50, Mathf.RoundToInt(libraryPanel.W / (float)TileColumns), 24, 17, title);
    }

    // ------------------------------------------------------------------ Shape > New part (the part maker)

    private const string SliderPath = "Anchor-Center/TabPageAudioVisual/PfUiAudioSettings/MusicGroup/Slider";
    private GameObject newPartPage, pickGroup, fitGroup;
    private UILabel pickName, pickInfo, fitTitle, fitFrom, cutValue, sinkValue;
    private UIInput partName;
    private UISlider cutSlider, sinkSlider;
    private object fitShownFor;
    private (string, int, int) pickShown;
    private bool syncingSliders;

    /// <summary>In place of the selection while a part is being made (<see cref="PartMaker"/>): the pick step's
    /// instructions and the bone under the mouse, then the ball step's name, sliders, Save and Cancel.</summary>
    private void BuildNewPart(Transform page)
    {
        newPartPage = Child(page, "NewPart");
        const int w = PanelW;
        pickGroup = Child(newPartPage.transform, "Pick");
        Transform pick = pickGroup.transform;
        Label(pick, "Title", 0f, InsetTop - 34, w, 40, 28, "New part");
        Label(pick, "How", 0f, InsetTop - 120, w, 110, 18,
            "Point at the dragon: the skin that moves with the bone under the mouse lights up, and everything under that bone.\nClick to take it.", Faint, lines: 6);
        Box(pick, "BoneBox", 0f, InsetTop - 250, w, 104);
        pickName = Label(pick, "Bone", 0f, InsetTop - 222, w - 20, 36, 24, "");
        pickInfo = Label(pick, "Info", 0f, InsetTop - 270, w - 20, 50, 17, "", Faint, lines: 2);
        Button(pick, "Cancel", 0f, InsetBottom + 40, w - 20, 40, "Cancel", 18, () => DevScene.Maker?.End(), scale: 0.72f);

        fitGroup = Child(newPartPage.transform, "Fit");
        Transform fit = fitGroup.transform;
        fitTitle = Label(fit, "Title", 0f, InsetTop - 34, w, 40, 28, "New part");
        fitFrom = Label(fit, "From", 0f, InsetTop - 70, w, 26, 17, "", Faint);
        Label(fit, "NameLabel", 0f, InsetTop - 110, w, 26, 19, "Name");
        partName = NameField(fit, "Name", 0f, InsetTop - 144, w - 12);
        Label(fit, "CutLabel", 0f, InsetTop - 196, w, 26, 19, "How much body comes with it");
        cutSlider = Slider(fit, "Cut", 0f - 24, InsetTop - 230, w - 70, v => DevScene.Maker?.SetCut(CutAt(v)));
        cutValue = Label(fit, "CutValue", 0f + w / 2f - 26, InsetTop - 230, 50, 26, 18, "");
        Label(fit, "SinkLabel", 0f, InsetTop - 276, w, 26, 19, "How deep it sits in the body");
        sinkSlider = Slider(fit, "Sink", 0f - 24, InsetTop - 310, w - 70, v => DevScene.Maker?.SetSink(SinkAt(v)));
        sinkValue = Label(fit, "SinkValue", 0f + w / 2f - 26, InsetTop - 310, 50, 26, 18, "");
        Label(fit, "Play", 0f, InsetTop - 372, w, 54, 17,
            "It plays the dragon's animations:\nSpace / Backspace for the next one.", Faint, lines: 2);
        Button(fit, "Save", 0f, InsetBottom + 92, w - 20, 44, "Save part", 20, () =>
        {
            if (DevScene.Maker is not { } maker)
                return;
            maker.SetName(partName.value);
            maker.Save();
        }, scale: 0.76f);
        Button(fit, "Cancel", 0f, InsetBottom + 40, w - 20, 40, "Cancel", 18, () => DevScene.Maker?.End(), scale: 0.72f);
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
        // NGUI also calls onChange on the slider's first frame (when its page is shown: a new selection's, with the
        // value the last one left): only a value set by the mouse counts.
        EventDelegate.Add(slider.onChange, () =>
        {
            if (!syncingSliders && Input.GetMouseButton(0))
                changed(slider.value);
        });
        return slider;
    }

    private void RefreshMaker()
    {
        PartMaker maker = DevScene.Maker;
        bool busy = maker != null && maker.Busy && Mode == StudioMode.Shape;
        if (newPartPage == null)
            return;
        if (newPartPage.activeSelf != busy)
        {
            newPartPage.SetActive(busy);
            selectionPage.SetActive(!busy);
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
    private const int ScrollWidth = 280, HeaderHeight = 44, SectionWidth = ScrollWidth - 12;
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

    /// <summary>A page's scrolling panel and its sections: X is its middle, W its width (the scrollbar right of it).</summary>
    private sealed class Panel
    {
        public float Top, X;
        public int W;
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
    private Panel BuildPanel(Transform page, float top = ClipTop, float x = ScrollX, int width = ScrollWidth)
    {
        GameObject content = Child(page, "Scroll");
        UIPanel clip = content.AddComponent<UIPanel>();
        clip.depth = 21;
        clip.clipping = UIDrawCall.Clipping.SoftClip;
        clip.baseClipRegion = new Vector4(x, (top + ClipBottom) / 2, width, top - ClipBottom);
        clip.clipSoftness = new Vector2(0, 6);
        UIScrollView scroll = content.AddComponent<UIScrollView>();
        scroll.movement = UIScrollView.Movement.Vertical;
        scroll.dragEffect = UIScrollView.DragEffect.MomentumAndSpring;
        scroll.restrictWithinPanel = true;
        scroll.disableDragIfFits = true;
        scroll.scrollWheelFactor = 800f; // this NGUI scales wheel input by the UI root's tiny world scale (ModSettings)
        scroll.showScrollBars = UIScrollView.ShowCondition.OnlyIfNeeded;
        AddScrollBar(page, scroll, top, x + width / 2f + 16);
        return new Panel { Top = top, X = x, W = width, Content = content.transform, Scroll = scroll };
    }

    /// <summary>The Graphics settings' scrollbar, right of the panel (in the sidebar's panel, which isn't clipped).</summary>
    private void AddScrollBar(Transform page, UIScrollView scroll, float top, float x)
    {
        const float inset = 26; // room for the arrows at either end
        float height = top - ClipBottom - 2 * inset;
        GameObject bar = Copy(options, ScrollBarPath, page, "ScrollBar", x, top - inset, g =>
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
        int w = panel.W - 4;
        GameObject header = Copy(options, TogglePath, content, "Header" + title, panel.X, 0, g =>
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
            s.Header.localPosition = new Vector3(panel.X, y - HeaderHeight / 2f, 0);
            s.Arrow.localRotation = Quaternion.Euler(0, 0, s.Open ? 0 : 90); // down when open, right when closed
            if (s.Header.GetComponent<KAToggleButton>() is { } toggle && toggle.IsChecked() == s.Open)
                toggle.SetChecked(!s.Open); // the row's own look: light when unchecked (open), dark when checked
            y -= HeaderHeight + 6;
            s.Body.gameObject.SetActive(s.Open);
            if (s.Open)
            {
                s.Body.localPosition = new Vector3(panel.X, y, 0);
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
        loopToggle = Toggle(page, "Loop", 0, InsetBottom + 46, Width - 64, 50, "Loop", DevScene.Loop, on => DevScene.SetLoop(on));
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
