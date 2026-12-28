using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using SoDMods.SodUi;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

internal enum StudioMode
{
    Shape,
    Paint,
    Play,
}

/// <summary>What's selected in Texture mode, which decides what its panel shows: the body's colours and maps, a part's
/// own colours, a decal's; nothing (a click off the dragon).</summary>
internal enum TexturePick
{
    None,
    Body,
    Part,
    Decal,
}

/// <summary>
/// The studio's UI: a bar along the top (title, the modes Shape / Texture / Animations, Show bones, help, Back to game;
/// laid out by SodUi),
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
    // (Width / 2, 0); it spans Top (right under the bar) to the screen's bottom, flush against the screen's edge (the
    // user's call: floating panels looked loose). Pages draw inside the inset: x within ±158, y from InsetTop to
    // InsetBottom. The right panel (Shape mode) is the same height, RightWidth wide, flush against the right edge.
    private const int Width = 352, BarHeight = 89, RightWidth = 320;
    private const int Height = 768 - BarHeight; // the panels: from under the bar to the bottom
    private const float Top = 384 - BarHeight, InsetTop = Top - 16, InsetBottom = Top - Height + 16;

    private static readonly Color Gold = new(1f, 0.83f, 0.3f), Faint = new(0.75f, 0.78f, 0.72f);

    private GameObject custom, options; // the loaded prefabs: only copied from
    private GameObject root, holder;
    private readonly Dictionary<StudioMode, GameObject> pages = new();
    private readonly Queue<Action> pending = new();
    private int layer;

    /// <summary>The sidebar's layer over the game (unused by the game): the game's UI camera draws only this then.</summary>
    public const int Layer = 20;

    /// <summary>The layer the studio's UI is on (<see cref="Layer"/> over the game; the UI camera's own in the dev boot).</summary>
    public int UiLayer => layer;
    private bool pressStartedHere;

    public StudioMode Mode { get; private set; } = StudioMode.Shape;
    public bool ShowBones { get; private set; }
    private bool sliding; // a slider (or anything on the UI) is being dragged: the sliders aren't set from the selection

    /// <summary>The mouse is on the sidebar, or a press that started there is still held: the editor and the camera
    /// leave it alone.</summary>
    public bool HasMouse { get; private set; }

    /// <summary>Is this screen point on the UI: a panel or the top bar? (A part dropped there is put back or gone.)</summary>
    public bool Covers(Vector2 screen) => root != null && (screen.x <= ViewLeft || screen.x >= ViewRight || screen.y >= ViewTop);

    private bool Built => root != null && root.activeInHierarchy;
    private static float Unit => Screen.height / 768f; // pixels per UI unit

    /// <summary>The view of the dragon is what the UI leaves free, in pixels: right of the left panel...</summary>
    public float ViewLeft => Built && !leftHidden ? Width * Unit : 0;

    /// <summary>...left of the right panel (when it's shown: Shape and Texture)...</summary>
    public float ViewRight => Built && HasRightPanel && !rightHidden
        ? Screen.width - RightWidth * Unit : Screen.width;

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
        sidebar = side.gameObject;
        side.localPosition = new Vector3(Width / 2f, 0, 0);

        // The panel itself (the Settings window's backdrop) is SodUi's (BuildLeft); the pages not moved to SodUi yet are
        // drawn over it from here, in the same place (this root's panel is drawn after it).
        StudioMode[] modes = { StudioMode.Shape, StudioMode.Paint, StudioMode.Play };
        foreach (StudioMode mode in modes)
            pages[mode] = Child(side, mode + "Page");
        BuildHelp();
        BuildTopBar(modes);
        BuildLeft();
        BuildRight();
        BuildDecalsPanel();
        BuildHint();
        BuildShape(pages[StudioMode.Shape].transform);
        BuildPaint(pages[StudioMode.Paint].transform);
        BuildPlay(pages[StudioMode.Play].transform);
        BuildPanelTabs();
        SetMode(Mode);
    }

    // ------------------------------------------------------------------ hiding the side panels

    // Kept across rebuilds (another design, a hot reload).
    // Per mode (the user, 2026-12-16: hiding a panel in Texture leaves Shape's as they are).
    private static readonly bool[] leftHiddenIn = new bool[3], rightHiddenIn = new bool[3];
    private bool leftHidden => leftHiddenIn[(int)Mode];
    private bool rightHidden => rightHiddenIn[(int)Mode];
    private GameObject sidebar; // the pages drawn over the left panel
    private UISprite leftArrow, rightArrow;

    private bool HasRightPanel => Mode == StudioMode.Shape || Mode == StudioMode.Paint;
    private const float ArrowY = Top - Height / 2f, ArrowOut = 14; // the panels' middle; out from their edge

    /// <summary>The side panels fold away when they're in the way (the user, 2026-12-16): an arrow (just the arrow) in
    /// the middle of each panel's inner edge hides it, and from the screen's edge brings it back; Tab hides or shows
    /// both. The view of the dragon (and a GIF) takes the room.</summary>
    private void BuildPanelTabs()
    {
        leftArrow = PanelArrow(Anchored("Anchor-Left-Tab", UIAnchor.Side.Left).transform, "HideLeft", () => SetPanels(!leftHidden, rightHidden));
        rightArrow = PanelArrow(Anchored("Anchor-Right-Tab", UIAnchor.Side.Right).transform, "HideRight", () => SetPanels(leftHidden, !rightHidden));
        SetPanels(leftHidden, rightHidden);
    }

    /// <summary>The dropdown's arrow, larger, clickable on a strip taller than it.</summary>
    private UISprite PanelArrow(Transform parent, string name, Action click)
    {
        UISprite arrow = Sprite(options, ArrowPath, parent, name, 0, ArrowY, 36, 30, 10);
        foreach (Collider c in arrow.GetComponents<Collider>())
            Object.DestroyImmediate(c);
        // Turned ±90° with the arrow: 84 along its own x is 84 high on screen.
        arrow.gameObject.AddComponent<BoxCollider>().size = new Vector3(84, 40, 1);
        OnClick(arrow.gameObject, click);
        return arrow;
    }

    /// <summary>The current mode's panels hidden or shown (the other modes keep theirs).</summary>
    private void SetPanels(bool hideLeft, bool hideRight)
    {
        leftHiddenIn[(int)Mode] = hideLeft;
        rightHiddenIn[(int)Mode] = hideRight;
        if (sidebar != null)
            sidebar.SetActive(!leftHidden);
        PlaceTabs();
    }

    /// <summary>Each arrow beside its panel's edge, or at the screen's edge when it's hidden, pointing where the panel
    /// goes (the arrow sprite points down: +90° turns it right).</summary>
    private void PlaceTabs()
    {
        if (leftArrow == null)
            return;
        leftArrow.transform.localPosition = new Vector3(leftHidden ? ArrowOut : Width + ArrowOut, ArrowY, 0);
        leftArrow.transform.localRotation = Quaternion.Euler(0, 0, leftHidden ? 90 : -90);
        rightArrow.gameObject.SetActive(HasRightPanel);
        rightArrow.transform.localPosition = new Vector3(rightHidden ? -ArrowOut : -(RightWidth + ArrowOut), ArrowY, 0);
        rightArrow.transform.localRotation = Quaternion.Euler(0, 0, rightHidden ? -90 : 90);
    }

    private void TickPanelTabs()
    {
        if (Input.GetKeyDown(KeyCode.Tab) && !UICamera.inputHasFocus && !HelpOpen && !ShareOpen)
        {
            bool hide = !leftHidden || HasRightPanel && !rightHidden;
            SetPanels(hide, hide);
        }
        if (rightArrow != null && rightArrow.gameObject.activeSelf != HasRightPanel)
            PlaceTabs();
        GameObject hovered = UICamera.hoveredObject;
        foreach (UISprite arrow in new[] { leftArrow, rightArrow })
            if (arrow != null)
            {
                Color want = hovered == arrow.gameObject ? Gold : Color.white;
                if (arrow.color != want)
                    arrow.color = want;
            }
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

    private const int HelpW = 1040, HelpH = 700, HelpRow = 22, HelpHeaderRow = 32;
    private const float HelpKeyWidth = 220, HelpTextWidth = 250, HelpColumnGap = 40;

    private GameObject helpWindow;

    /// <summary>The help window is open (the editors leave the keys alone then).</summary>
    public bool HelpOpen => helpWindow != null && helpWindow.activeSelf;

    // Each section: its title, then rows of what you do and what it does.
    private static readonly (string Title, (string Key, string Does)[] Rows)[] HelpLeft =
    {
        ("Camera", new[]
        {
            ("Right drag", "Orbit"),
            ("Shift+right or middle drag", "Pan"),
            ("W A S D", "Pan"),
            ("Wheel", "Zoom"),
            ("F", "Focus on the selection"),
            ("Tab, or a panel's arrow", "Hide / show the side panels"),
        }),
        ("Shape: selecting", new[]
        {
            ("Point at the dragon", "Its controls (and parts) light up"),
            ("Click", "Select it: its handles appear"),
            ("Click empty space", "Nothing selected"),
            ("Double-click a control", "Edit its bones (the rest greys out)"),
            ("Add new control (Advanced)", "Click its driver, then its bones"),
            ("Choose its bones (a control)", "What it acts on, and how"),
            ("Esc", "Up a level, or nothing selected"),
            ("M", "Mirror left / right on or off"),
            ("R / Ctrl+R", "Reset the selection / everything"),
            ("Show bones (Advanced)", "Draw the other bones, to pick them"),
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
            ("Click body, part or decal", "Select it: its colours show"),
            ("Drag a decal from the right", "Onto the dragon"),
            ("Slot, then palette", "Skin, Pattern, Details colours"),
            ("Change…", "Your own PNG for a map"),
            ("", "It reloads when you save the file"),
            ("Use default", "The game's own map again"),
        }),
        ("Preview", new[]
        {
            ("Click an animation", "Play it"),
            ("Space / Backspace", "Next / previous"),
        }),
        ("Saving", new[]
        {
            ("Automatic", "Per dragon model, as you go"),
            ("Back to game", "Your dragons of that model wear it"),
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

    // ------------------------------------------------------------------ Share: a window in the Settings window's look

    private const int Bottom = 124; // under the inset: the buttons' row and the rim
    private GameObject shareWindow;
    private UITexture sharePicture;
    private UILabel shareNote;

    /// <summary>The Share window is open (<see cref="ShareWindow"/> fills it).</summary>
    public bool ShareOpen => shareWindow != null && shareWindow.activeSelf;

    /// <summary>The Share window round a picture <paramref name="pw"/> x <paramref name="ph"/>, as the help window and
    /// the game's Settings window are (the user, 2026-12-16: like the window the Mods tab is in): the base, frame and
    /// title, the red X, the picture in the inset with its name and a line about it under it, and what shares it along
    /// the bottom, where Settings has its buttons. Under the top bar, over everything else.</summary>
    public void OpenShare(int pw, int ph, string name, string note, Action copy, Action close)
    {
        CloseShare();
        int insetW = Mathf.Max(pw + 40, 460), insetH = ph + 94;
        int w = insetW + 60, h = 84 + insetH + Bottom;
        shareWindow = Anchored("ShareWindow", UIAnchor.Side.Center);
        GameObject window = Child(shareWindow.transform, "Window");
        window.transform.localPosition = new Vector3(0, -BarHeight / 2, 0);
        window.AddComponent<UIPanel>().depth = 45; // over the panels and the help
        Transform t = window.transform;
        UISprite back = Sprite(options, BasePath, t, "Base", 0, 0, w, h, 0);
        Sprite(options, FramePath, t, "Frame", 0, 8, w - 24, h - 18, 1);
        float insetTop = h / 2f - 84;
        Sprite(options, InsetPath, t, "Inset", 0, insetTop - insetH / 2f, insetW, insetH, 2);
        back.gameObject.AddComponent<BoxCollider>().size = new Vector3(w, h, 1); // clicks on it stay off the dragon
        Label(t, "Title", 0, h / 2f - 44, 400, 40, 28, "Share").depth = 5;
        GameObject x = Copy(options, CloseButtonPath, t, "Close", w / 2f - 46, h / 2f - 46, g =>
        {
            foreach (UIWidget widget in g.GetComponentsInChildren<UIWidget>(true))
                widget.enabled = true;
        });
        OnClick(x, close);

        GameObject picture = Child(t, "Picture");
        picture.transform.localPosition = new Vector3(0, insetTop - 20 - ph / 2f, 0);
        sharePicture = picture.AddComponent<UITexture>();
        sharePicture.shader = Shader.Find("Unlit/Transparent Colored");
        sharePicture.width = pw;
        sharePicture.height = ph;
        sharePicture.depth = 4;
        float below = insetTop - 20 - ph;
        Label(t, "Name", 0, below - 22, insetW - 40, 26, 19, name, Color.white, lines: 1);
        shareNote = Label(t, "Note", 0, below - 50, insetW - 40, 24, 16, note, Faint, lines: 1);
        // Midway between the inset and the frame's bottom rim (17 up from the base's edge, about 14 thick).
        KAButton copyButton = Button(t, "Copy", 0, -h / 2f + (Bottom + 31) / 2f, 360, 54, "Copy image to clipboard", 22, copy, scale: 0.9f);
        foreach (UIWidget widget in copyButton.GetComponentsInChildren<UIWidget>(true))
            widget.depth += 10; // the button's widgets are at -2..1: over the base, frame and inset (0..2)
    }

    public void CloseShare()
    {
        if (shareWindow != null)
            Object.Destroy(shareWindow);
        shareWindow = null;
        sharePicture = null;
        shareNote = null;
    }

    public void SetSharePicture(Texture texture)
    {
        if (sharePicture != null && sharePicture.mainTexture != texture)
            sharePicture.mainTexture = texture;
    }

    public void SetShareNote(string text, bool lit)
    {
        if (shareNote == null)
            return;
        shareNote.color = lit ? Gold : Faint;
        SetText(shareNote, text);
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
        StudioMode.Play => "Preview",
        _ => mode.ToString(),
    };

    /// <summary>SodUi's name for the top bar (<see cref="Ui.Show"/>): its own root, in the studio's scene.</summary>
    public const string BarName = "dragon-studio-bar";

    /// <summary>The bar along the top, the screen's width: the title and species on the left; the modes in the middle,
    /// as in Spore's editors (the current one in gold); Show bones, the ? (the journal's help button) and, over the game,
    /// Back to game on the right. SodUi lays it out (the Settings window's base and frame, the groups fitted inside the
    /// frame by what they draw), on the studio's layer, over the panels (20) and under the help window (40).</summary>
    private void BuildTopBar(StudioMode[] modes)
    {
        // Its sizes as the user set them with knobs (2026-12-11).
        Ui.Show(BarName, Ui.Bar(height: BarHeight,
                left: Ui.Stack(
                    Ui.Label("Dragon Studio", 26, Color.white),
                    Ui.Label(BarTitle, 15, Faint)).Gap(5),
                center: Ui.Row(modes.Select(m => (Node)Ui.Button(Title(m), () => SetMode(m)).Lit(() => Mode == m)).ToArray())
                          .SameWidth().Gap(9),
                right: Ui.Row(
                    Ui.Button("Designs", DesignBrowser.Open),
                    Ui.HelpButton(() => SetHelp(!HelpOpen)),
                    GameSession.Active ? Ui.Button("Back to game", DevScene.RequestClose) : null).Gap(21))
            .Margin(9).Gap(80), Edge.Top, depth: 30, layer: layer);
    }

    private static string barTitle;
    private static int barVersion = -1;
    private static Design barDesign;

    /// <summary>Under "Dragon Studio": the design and its dragon ("Spiky Blue: Deadly Nadder (Broad Wing)").</summary>
    private static string BarTitle()
    {
        if (barTitle == null || barVersion != Designs.Version || barDesign != DevScene.Design)
        {
            barVersion = Designs.Version;
            barDesign = DevScene.Design;
            barTitle = barDesign != null ? $"{barDesign.Name}: {barDesign.Model.Title}" : DevScene.Model.Title;
        }
        return barTitle;
    }

    // ------------------------------------------------------------------ the right panel (Shape): shapes and controls

    public const string RightName = "dragon-studio-right";
    private string controlsSummary = "";

    /// <summary>On the right in Shape mode (SodUi): the shapes to drag onto the dragon (and New part), and the list of
    /// controls (folded: making and managing controls comes after editing them), scrolling in a panel flush against the
    /// screen's right side. The tiles are made again when the parts are (a part was saved), the rows when the controls
    /// change.</summary>
    private void BuildRight()
    {
        Node shapes = Ui.Section("Shapes", Ui.Stack(
                Ui.Each(() => DevScene.Parts, ShapeTiles).Columns(3, 12).Gap(10),
                Ui.Label("Drag a shape onto the dragon", 16, Faint))
            .Centered().Gap(10));
        // Advanced (folded): Show bones and the controls list, out of the way of everyday editing (the user, 2026-12-11).
        Node controls = Ui.Section("Advanced", Ui.Stack(
                Ui.Toggle("Show bones", () => ShowBones, on => ShowBones = on),
                Ui.Label("Controls", 17, Faint),
                Ui.Each(() => DevScene.Editor is { } e ? (e, e.ControlsVersion) : null, ControlRows).Gap(4),
                Ui.Button("Add new control", () => DevScene.Editor?.BeginNewControl()).Scale(ButtonScale)
                  .Disabled(() => DevScene.Editor is not { Making: false })).Gap(8))
            .Closed().Summary(() => controlsSummary);
        Ui.Show(RightName, Ui.Panel(Ui.Scroll(Ui.Stack(shapes, controls).Gap(12)), RightWidth, Height).If(() => Mode == StudioMode.Shape && !rightHidden),
            Edge.Right, depth: 10, layer: layer);
    }

    /// <summary>The shapes to add, as tiles, three to a row: the mod's own (the spike, the mushroom), then the player's
    /// (cut at a bone with New part), then New part itself. Press a shape and drag it onto the dragon.</summary>
    private IEnumerable<Node> ShapeTiles()
    {
        if (DevScene.Parts is not { } parts)
            yield break;
        foreach ((string key, string title, bool user) in parts.ShapeList.ToList())
        {
            string shape = key;
            yield return Ui.Tile(IconFor(parts, key, user), title).OnPress(() =>
            {
                if (DevScene.Editor is not ({ IsInside: true } or { Making: true })) // inside a control, or making one: only bones
                    DevScene.Parts?.BeginNew(shape);
            });
        }
        yield return Ui.Tile(null, "New part").Symbol("+", Gold).OnClick(() => DevScene.Maker?.BeginPick());
    }

    /// <summary>A row per control, nested ones indented: a tick (on / off), its name (click: select it; lit while
    /// selected), and for the player's own a close button (delete). The mod's own can only be switched off. What a row
    /// does goes only to the controls it was made for.</summary>
    private IEnumerable<Node> ControlRows()
    {
        if (DevScene.Editor is not { } editor)
            yield break;
        int version = editor.ControlsVersion, n = editor.ControlCount, on = 0;
        bool Current() => DevScene.Editor == editor && editor.ControlsVersion == version;
        void Act(Action<BoneEditor> a)
        {
            if (Current())
                a(editor);
        }
        for (int i = 0; i < n; i++)
        {
            int index = i;
            bool mine = !editor.ControlIsDefaultAt(i), isOn = editor.ControlOnAt(i);
            if (isOn)
                on++;
            yield return Ui.Row(
                    Ui.Tick(() => Current() && editor.ControlOnAt(index), v => Act(e => e.SetControlOn(index, v))),
                    Ui.ListRow(editor.ControlNameAt(i), () => Act(e => e.SelectControlAt(index)))
                      .Indent(18 * editor.ControlDepthAt(i)).Faded(!isOn).Lit(() => Current() && editor.ControlSelectedAt(index)),
                    mine ? Ui.CloseButton(() => Act(e => e.DeleteControl(index))) : null)
                .Gap(4);
        }
        controlsSummary = n == 0 ? "" : n - on == 0 ? $"{n}" : $"{on} on, {n - on} off";
        if (n == 0)
            yield return Ui.Label("None yet: Add new control", 16, Faint).Centered();
    }

    // ------------------------------------------------------------------ the hint line along the bottom

    private Transform hintAt;
    private UISprite hintBase;
    private UILabel hint;
    private (StudioMode, Selection, int, bool, string) hintShown;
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
        if (making == 0 && Mode == StudioMode.Shape && DevScene.Editor is { Making: true } shaper)
            making = 2 + shaper.MakerStep; // the control maker: 3 the driver, 4 its bones
        var now = (Mode, shownKind, making, DevScene.Editor?.InsideName != null,
                   Mode == StudioMode.Play ? GifRecorder.Status : Mode == StudioMode.Paint ? TexPick.ToString() : null);
        if (hintMade && hintShown.Equals(now))
            return;
        hintMade = true;
        hintShown = now;
        const string gap = "      ";
        SetText(hint, Mode switch
        {
            StudioMode.Paint => TexPick switch
            {
                TexturePick.Body => "Pick a slot, then its colour on the palette\nChange…: your own image for a map",
                TexturePick.Part => "Pick a slot, then its colour on the palette\nSame as the body: the body's colours again",
                TexturePick.Decal => "Drag it to move it" + gap + "Delete: remove it\nIts colour on the palette",
                _ => "Click the dragon's body, a part or a decal to paint it\nDrag a decal from the right onto the dragon",
            },
            StudioMode.Play when now.Item5 != null => now.Item5,
            StudioMode.Play => "Click an animation to play it\nSpace / Backspace: next / previous\nRecord GIF: one loop of it, to share",
            _ when making == 1 => "Point at the dragon: what a bone moves lights up\nClick: take it" + gap + "Esc: cancel",
            _ when making == 2 => "Name it, then Save part\nSpace / Backspace: its animations" + gap + "Esc: cancel",
            _ when making == 3 => "Point at the dragon: click the bone the control starts at\nthen Next: its bones" + gap + "Esc: cancel",
            _ when making == 4 => "Click bones (or a control inside it) to add or take them out\nDone" + gap + "Esc: cancel",
            _ => shownKind switch
            {
                Selection.Bone => "End arrow: length" + gap + "Ring or wheel: thickness\nR: reset" + gap + "M: mirror" + gap + "F: focus" + gap + "Esc: back",
                Selection.Control => "End arrow: length" + gap + "Ring: thickness" + gap + "Ball or wheel: size\nDouble-click: its bones" + gap + "R: reset" + gap + "M: mirror" + gap + "Esc: back",
                Selection.Part => "Arrows: move" + gap + "Tip arrow: length\nBall or wheel: size" + gap + "Delete: remove" + gap + "M: mirror",
                _ when now.Item4 => "Inside a control: point at one of its bones and click\nEsc, or double-click outside it: back out",
                _ => "Point at the dragon and click what lights up\nDouble-click: a control's bones" + gap + "Drag shapes in",
            },
        });
    }

    private void SetMode(StudioMode mode)
    {
        bool entering = mode == StudioMode.Paint && Mode != StudioMode.Paint;
        Mode = mode;
        foreach (var page in pages)
            page.Value.SetActive(page.Key == mode);
        SetPanels(leftHidden, rightHidden); // this mode's: hidden here, maybe not there
        if (entering) // Texture opens on what's selected: a part picked in Shape, a decal, else the body
            PickTexture(DevScene.Parts is { HasSelection: true } ? TexturePick.Part
                : DevScene.Painter?.Decals?.Selected != null ? TexturePick.Decal : TexturePick.Body);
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

    /// <summary>Is <paramref name="go"/> part of what SodUi shows under <paramref name="surface"/>?</summary>
    private static bool On(GameObject go, string surface) => Ui.Root(surface) is { } r && go.transform.IsChildOf(r.transform);

    public void Tick()
    {
        if (root == null)
            return;
        if (Mode == StudioMode.Play)
            TickGifButtons();
        GameObject hovered = UICamera.hoveredObject;
        // On a widget of ours, or anywhere over the panels and the bar (a panel's empty spots too: the wheel there
        // scrolls the panel, not the view).
        bool over = hovered != null && (hovered.transform.IsChildOf(root.transform) || On(hovered, BarName) || On(hovered, LeftName) ||
                                        On(hovered, RightName) || On(hovered, ControlMakerName) || On(hovered, DecalsName)) ||
                    Covers(Input.mousePosition) || Ui.DevToolsHaveMouse; // SodUi's F12 panel: not NGUI, so not hovered
        bool down = Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2);
        bool held = Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2);
        if (down)
            pressStartedHere = over;
        HasMouse = held ? pressStartedHere : over;
        sliding = held && pressStartedHere;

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
        }
        RefreshMaker();
        RefreshControlMaker();
        RefreshHint();
        FileDialog.Tick();
        if (Mode == StudioMode.Paint)
            TickPaint();
        RefreshPlay();
        RefreshTicks();
        TickHelp();
        TickPanelTabs();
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

    /// <summary>A factor's row as the selection has it: its slider's place (0 to 1, on a log scale: ×0.5 and ×2
    /// equally far from ×1) and its value as written beside it (a new text only when it changes: no garbage every
    /// frame, which means more frequent collections, which stall).</summary>
    private sealed class ValueRow
    {
        public float Min = 0.25f, Max = 4f, Place = 0.5f;
        public string Text = "×1.00";
        public int ShownHundredths = int.MinValue;
        public float Factor(float place) => Mathf.Exp(Mathf.Lerp(Mathf.Log(Min), Mathf.Log(Max), place));
    }

    public const string LeftName = "dragon-studio-left";
    private Selection shownKind = Selection.None;
    private bool makerBusy; // the part maker has the left panel (its page, by hand, over it)
    private string selTitle = "", selSub = "", deleteText = "Delete control";
    private readonly ValueRow boneLength = new(), boneThickness = new(), controlLength = new(), controlThickness = new(),
                              controlSize = new(), partSize = new(), partLength = new();
    private Action saveOnRelease; // a slider was dragged: saved once the button is up
    private (Selection, object, string, int, bool, bool) shownHeader;
    private bool headerShown;

    /// <summary>The Shape page by hand: only the part maker now (the selection is SodUi's, in BuildLeft).</summary>
    private void BuildShape(Transform page) => BuildNewPart(page);

    /// <summary>The left panel (SodUi), flush against the screen's left side under the bar. In Shape mode: a box naming
    /// what's selected (a control's name can be typed over), then that thing's values, options and actions; rarer
    /// actions at the bottom, under More. Its texts and values are kept by RefreshSelection; what's asked every frame
    /// is guarded (a click on Remove takes the selection away before the panel hides that page).</summary>
    private void BuildLeft()
    {
        BoneEditor E() => DevScene.Editor;
        BoneEditor Picked() => DevScene.Editor is { HasSelection: true } e ? e : null;
        Parts P() => DevScene.Parts is { HasSelection: true } p ? p : null;
        bool Is(Selection s) => shownKind == s;

        Node selection = Ui.Stack(
                Ui.Box(Ui.Stack(
                        Ui.Label(() => selTitle, 24).Centered().MaxWidth(PanelW - 24).If(() => !Is(Selection.Control)),
                        Ui.TextField(() => E() is { SelectedIsControl: true } e ? e.SelectedControlName : "", RenameControl)
                          .If(() => Is(Selection.Control)),
                        Ui.Label(() => selSub, 17, Faint).Centered())
                    .Centered().Gap(4)).Height(92),
                Ui.Stack(
                        Heading("The whole dragon"),
                        WideButton("Reset all proportions", () => E()?.ResetAll()))
                    .Gap(8).If(() => Is(Selection.None)),
                Ui.Stack(
                        FactorRow("Length", boneLength, f => EditBones(e => e.SetSelectedLength(f))),
                        FactorRow("Thickness", boneThickness, f => EditBones(e => e.SetSelectedRadius(f))),
                        MirrorToggle(),
                        SmallButton("Reset", () => E()?.ResetSelected()).Width(160).Align(0.5f),
                        Heading("More"),
                        WideButton("Make this bone a control", () => E()?.AddControl()).Disabled(() => !(Picked()?.CanAddControl ?? false)))
                    .Gap(8).If(() => Is(Selection.Bone)),
                Ui.Stack(
                        // Length and thickness go on every bone in it (on top of their own), size scales the whole branch.
                        FactorRow("Length", controlLength, f => EditBones(e => e.SetSelectedLength(f))),
                        FactorRow("Thickness", controlThickness, f => EditBones(e => e.SetSelectedRadius(f))),
                        FactorRow("Size", controlSize, f => EditBones(e => e.SetSelectedSize(f))),
                        MirrorToggle(),
                        Ui.Row(SmallButton("Reset", () => E()?.ResetSelected()), SmallButton("Edit its bones", () => E()?.EnterSelected())).Gap(16),
                        Heading("More"),
                        WideButton("Choose its bones", () => E()?.BeginChangeControl()),
                        Ui.Button(() => deleteText, () => E()?.RemoveControl()).Scale(ButtonScale))
                    .Gap(8).If(() => Is(Selection.Control)),
                Ui.Stack(
                        FactorRow("Size", partSize, f => EditParts(p => p.SetSelectedSize(f))),
                        FactorRow("Length", partLength, f => EditParts(p => p.SetSelectedLength(f))).If(() => P()?.SelectedCanLengthen ?? false),
                        // Mirrored: a twin on the other side, edited with it (M too).
                        RowToggle("Mirror left / right", () => P()?.SelectedMirroring ?? false, on => DevScene.Parts?.SetMirroring(on)),
                        // Which way it points (one or the other, like two radio buttons): out of the skin, or at its own
                        // angle. A click on a ticked one would untick it: the part's own setting decides, every frame.
                        Heading("Points"),
                        RowToggle("Along the skin", () => !(P()?.SelectedKeepsAngle ?? false), _ => DevScene.Parts?.SetKeepsAngle(false)),
                        RowToggle("Keeps its angle", () => P()?.SelectedKeepsAngle ?? false, _ => DevScene.Parts?.SetKeepsAngle(true)),
                        RowToggle("Moves with the other side", () => P()?.SelectedOtherSide ?? false, on => DevScene.Parts?.SetOtherSide(on))
                            .Disabled(() => !(P()?.SelectedHasSides ?? false)),
                        WideButton("Remove part", () => DevScene.Parts?.RemoveSelected()))
                    .Gap(8).If(() => Is(Selection.Part)))
            .Gap(12).If(() => Mode == StudioMode.Shape && !makerBusy && !(E()?.Making ?? false));

        Ui.Show(LeftName, Ui.Panel(selection, Width, Height).If(() => !leftHidden), Edge.Left, depth: 10, layer: layer);
        BuildControlMaker();
    }

    // ------------------------------------------------------------------ the control maker (left, over the panel)

    public const string ControlMakerName = "dragon-studio-control-maker";
    private readonly ValueRow cmLength = new(), cmSize = new(), cmThickness = new();
    private bool cmOpen, bonesBefore; // Show bones goes on while a control is made, and back as it was after

    /// <summary>Add new control / Choose its bones: a panel of its own over the left one. Step 1 (the driver is clicked
    /// on the dragon): a line saying so, Cancel, Next. Step 2 (its bones and the controls in it are clicked on the
    /// dragon): its name, its length, thickness and size to try out (put back when it's done), how its bones follow
    /// each, Cancel, Done.</summary>
    private void BuildControlMaker()
    {
        BoneEditor E() => DevScene.Editor;
        Node maker = Ui.Stack(
                Ui.Stack(
                        Ui.Label("Click the bone the control starts at:\nits driver.", 17, Faint).Centered(),
                        Ui.Row(SmallButton("Cancel", () => E()?.CancelMaker()),
                                SmallButton("Next", () => E()?.MakerNext()).Disabled(() => !(E()?.MakerHasDriver ?? false)))
                            .Gap(16))
                    .Gap(12).If(() => E() is { MakerStep: 1 }),
                Ui.Stack(
                        Ui.TextField(() => E()?.MakerName ?? "", n => E()?.SetMakerName(n)),
                        FactorRow("Length", cmLength, f => E()?.SetMakerValue(0, f)),
                        FactorRow("Thickness", cmThickness, f => E()?.SetMakerValue(2, f)),
                        FactorRow("Size", cmSize, f => E()?.SetMakerValue(1, f)),
                        WayRow("Length", 0), WayRow("Thickness", 2), WayRow("Size", 1),
                        Ui.Row(SmallButton("Cancel", () => E()?.CancelMaker()), SmallButton("Done", () => E()?.MakerDone())).Gap(16))
                    .Gap(10).If(() => E() is { MakerStep: 2 }))
            .Gap(12);
        Ui.Show(ControlMakerName, Ui.Panel(Ui.Scroll(maker), Width, Height).If(() => Mode == StudioMode.Shape && E() is { Making: true } && !leftHidden),
            Edge.Left, depth: 11, layer: layer);
    }

    /// <summary>How the control's bones follow one of its values (channel 0: length, 1: size, 2: thickness): a dropdown.</summary>
    private static Node WayRow(string name, int channel)
    {
        BoneEditor.Follow[] ways = BoneEditor.FollowChoices(channel);
        string[] texts = ways.Select(f => BoneEditor.FollowText(f, channel)).ToArray();
        return Ui.Row(Ui.Label(name, 19).Width(92),
                Ui.Dropdown(texts, () => DevScene.Editor is { Making: true } e ? Array.IndexOf(ways, e.MakerWay(channel)) : -1,
                    i => DevScene.Editor?.SetMakerWay(channel, ways[i])))
            .Gap(4);
    }

    /// <summary>Each frame: Show bones on while a control is made (its bones are picked where they're drawn), put back
    /// as it was once it's done; and the maker's sliders.</summary>
    private void RefreshControlMaker()
    {
        bool making = DevScene.Editor is { Making: true };
        if (making != cmOpen)
        {
            cmOpen = making;
            if (making)
                (bonesBefore, ShowBones) = (ShowBones, true);
            else
                ShowBones = bonesBefore;
        }
        if (DevScene.Editor is not { Making: true } e)
            return;
        Sync(cmLength, e.MakerValue(0), BoneEditor.FactorMin, BoneEditor.FactorMax);
        Sync(cmSize, e.MakerValue(1), e.MakerSizeMin, e.MakerSizeMax);
        Sync(cmThickness, e.MakerValue(2), BoneEditor.FactorMin, BoneEditor.FactorMax);
    }

    private const float ButtonScale = 0.7f; // the panel's buttons: the game's at 70% (about 44 high)

    private static Node Heading(string text) => Ui.Stack(Ui.Space(4), Ui.Label(text, 17, Faint));

    private static SoDMods.SodUi.Button WideButton(string text, Action onClick) => Ui.Button(text, onClick).Scale(ButtonScale);

    private static SoDMods.SodUi.Button SmallButton(string text, Action onClick) => Ui.Button(text, onClick).Scale(ButtonScale);

    private static SoDMods.SodUi.Toggle RowToggle(string text, Func<bool> get, Action<bool> set) => Ui.Toggle(text, get, set).Height(48).FontSize(22);

    private static SoDMods.SodUi.Toggle MirrorToggle() =>
        RowToggle("Mirror left / right", () => DevScene.Editor?.Mirror ?? true, SetEditorMirror);

    /// <summary>A row: its name on the left, the slider, the value (×1.00) on the right.</summary>
    private static Node FactorRow(string name, ValueRow row, Action<float> changed) =>
        Ui.Row(Ui.Label(name, 19).Width(92), Ui.Slider(() => row.Place, v => changed(row.Factor(v))), Ui.Label(() => row.Text, 18, Faint).Width(60))
          .Gap(4);

    /// <summary>The name box's text once typing ends: the control's new name. Typing ends before the editor sees the
    /// click that ended it (NGUI deselects in Update, SodUi takes it in its coroutine, the editor picks in LateUpdate),
    /// so the selected control is still the one the name was typed for.</summary>
    private static void RenameControl(string name)
    {
        if (DevScene.Editor is { SelectedIsControl: true } editor)
            editor.RenameControl(name);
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

    /// <summary>A row's slider place and value from the selection (the slider itself leaves it alone while dragged).</summary>
    private static void Sync(ValueRow row, float value, float min, float max)
    {
        row.Min = min;
        row.Max = max;
        row.Place = Mathf.InverseLerp(Mathf.Log(min), Mathf.Log(max), Mathf.Log(Mathf.Max(value, 1e-4f)));
        int hundredths = Mathf.RoundToInt(value * 100);
        if (hundredths != row.ShownHundredths)
        {
            row.ShownHundredths = hundredths;
            row.Text = "×" + F(value);
        }
    }

    /// <summary>What the left panel shows: the selected part, else the bone editor's control or bone, else nothing.
    /// Texts only when something they show changed; values every frame (they follow the handles, the wheel and the
    /// keys).</summary>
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
            headerShown = false;
        }

        switch (kind)
        {
            case Selection.Bone:
                Sync(boneLength, editor.SelectedLength, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Sync(boneThickness, editor.SelectedRadius, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Header((kind, editor.SelectedLabel, editor.InsideName, 0, editor.Mirror && editor.SelectedHasTwin, editor.CanAddControl), () =>
                {
                    selTitle = editor.SelectedLabel;
                    selSub = (editor.InsideName is { } inside ? "a bone of " + inside : "a bone in no control") +
                             (editor.Mirror && editor.SelectedHasTwin ? "\nand the other side" : "");
                });
                break;
            case Selection.Control:
                Sync(controlLength, editor.SelectedLength, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Sync(controlThickness, editor.SelectedRadius, BoneEditor.FactorMin, BoneEditor.FactorMax);
                Sync(controlSize, editor.SelectedSize, editor.SelectedSizeMin, editor.SelectedSizeMax);
                Header((kind, editor.SelectedControlKey, null, editor.SelectedControlBones, editor.Mirror && editor.SelectedControlHasTwin,
                        editor.SelectedControlIsDefault), () =>
                {
                    selTitle = "";
                    selSub = $"a control of {editor.SelectedControlBones} bones" +
                             (editor.Mirror && editor.SelectedControlHasTwin ? "\nand the other side" : "");
                    deleteText = editor.SelectedControlIsDefault ? "Turn this control off" : "Delete control";
                });
                break;
            case Selection.Part:
                Sync(partSize, parts.SelectedSize, Parts.SizeSliderMin, Parts.SizeSliderMax);
                if (parts.SelectedCanLengthen)
                    Sync(partLength, parts.SelectedLength, Parts.LengthMin, Parts.LengthMax);
                Header((kind, parts.SelectedKey, parts.SelectedBone, 0, parts.SelectedHasTwin, parts.SelectedHasSides), () =>
                {
                    selTitle = parts.SelectedName;
                    selSub = "a part on " + parts.SelectedBone + (parts.SelectedHasTwin ? "\nand its twin" : "");
                });
                break;
            default:
                Header((kind, null, editor?.InsideName, parts?.Count ?? 0, false, false), () =>
                {
                    bool inside = editor?.InsideName != null;
                    selTitle = inside ? "Inside: " + editor.InsideName : "Nothing selected";
                    selSub = inside ? "its bones and controls\nEsc: back out" : "Point at the dragon and click\nwhat lights up";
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

    private static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ Shape: the right panel's shapes and controls

    private const string CloseButtonPath = "PfUiHotKeysPopUp/Anchor-Center/BtnClose"; // Settings: the hotkeys popup's

    /// <summary>A text field (the part maker's; SodUi's TextField elsewhere): the customisation window's dragon name box, without its window's script (NGUI's UIInput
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
    private Texture2D IconFor(Parts parts, string key, bool user)
    {
        if (!user && iconOf.TryGetValue(key, out Texture2D own))
            return own;
        (Vector3[] v, int[] tri) = parts.ShapeMesh(key);
        if (!user)
            return iconOf[key] = Keep(key == Mushroom.Key ? MushroomIcon(128, v, tri) : SpikeIcon(128));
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
            makerBusy = busy;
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

    /// <summary>The mushroom in its own colours, from a little above, leaning as the spike does.</summary>
    private static Texture2D MushroomIcon(int n, Vector3[] v, int[] tri)
    {
        Quaternion seen = Quaternion.Euler(0, 0, 10) * Quaternion.Euler(20, 0, 0);
        return MeshIcon(n, "Mushroom icon", v.Select(p => seen * p).ToArray(), tri, Mushroom.FaceColors, standing: true);
    }

    /// <summary>A part's mesh drawn like the spike's icon: seen along its thinnest direction (a wing's membrane face
    /// on), its longest across (the vertices' principal axes), each triangle shaded by how squarely it faces the eye,
    /// nearest in front, outlined. In clay, or a colour per triangle (<paramref name="colors"/>).
    /// <paramref name="standing"/>: seen from the front (+z) as it stands instead.</summary>
    private static Texture2D MeshIcon(int n, string name, Vector3[] v, int[] tri, Color[] colors = null, bool standing = false)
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
        if (standing)
            (across, up) = (Vector3.right, Vector3.up);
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
        int[] shown = new int[n * n]; // the triangle there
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
                    shown[at] = f / 3;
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
                Color c = rim ? edge : (colors != null ? colors[shown[at]] : face) * shade[at];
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
        /// <summary>Shown only while this says so (Texture's tabs); null: always.</summary>
        public Func<bool> When;
        public bool WasShown = true;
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

    /// <summary>What's selected in Texture (<see cref="DevScene"/> picks it on a click): the panel shows its sections,
    /// under a title saying what it is (the user, 2026-12-16: in place of Body / Parts / Decals tabs).</summary>
    public TexturePick TexPick { get; private set; } = TexturePick.Body;
    private UILabel pickTitle, pickSub;

    private void BuildPaint(Transform page)
    {
        pickTitle = Label(page, "PickTitle", ScrollX, InsetTop - 18, ScrollWidth, 30, 22, "Body", Color.white, lines: 1);
        pickSub = Label(page, "PickSub", ScrollX, InsetTop - 42, ScrollWidth, 22, 15, "", Faint, lines: 1);
        Panel panel = paintPanel = BuildPanel(page, top: ClipTop - 50);
        AddSection(panel, "Colours", 208, BuildColours).When = ColoursShown;
        AddSection(panel, "Part", 152, BuildPartPaint).When = () => TexPick == TexturePick.Part;
        AddSection(panel, "Decal", 278, BuildDecal).When = () => TexPick == TexturePick.Decal;
        foreach (Map m in new[] { Map.Detail, Map.Mask, Map.Normal })
            AddSection(panel, m.ToString(), 154, s => BuildMap(s, m)).When = () => TexPick == TexturePick.Body;
        PickTexture(TexturePick.Body);
        panel.Scroll.ResetPosition();
    }

    public void PickTexture(TexturePick pick)
    {
        if (pick == TexPick && colourTarget != null)
            return;
        TexPick = pick;
        colourTarget = null; // the marker goes to the new target's colour
        if (paintPanel != null)
        {
            LayoutSections(paintPanel);
            paintPanel.Scroll.ResetPosition();
        }
    }

    /// <summary>The title over Texture's panel: what's selected.</summary>
    private void TickPickTitle()
    {
        Parts parts = DevScene.Parts;
        Decal d = DevScene.Painter?.Decals?.Selected;
        (string title, string sub) = TexPick switch
        {
            TexturePick.Body => ("Body", "the dragon's colours and images"),
            TexturePick.Part when parts is { HasSelection: true } => (parts.SelectedName, "a part"),
            TexturePick.Decal when d != null => (Decals.Title(d.Image), "a decal"),
            _ => ("Nothing selected", "Click the dragon, a part or a decal"),
        };
        Show(pickTitle, title);
        Show(pickSub, sub);
    }

    /// <summary>The palette shows for the body, and for a part or a decal that it can colour.</summary>
    private bool ColoursShown() => TexPick switch
    {
        TexturePick.Body => true,
        TexturePick.Part => DevScene.Parts is { SelectedPaintable: true },
        TexturePick.Decal => DevScene.Painter?.Decals?.Selected != null,
        _ => false,
    };

    // ------------------------------------------------------------------ Texture > Parts

    private UILabel partPaintLabel;
    private UISlider partPaintSize;
    private KAButton likeBody;
    private string partPaintShown;

    private void BuildPartPaint(Section s)
    {
        partPaintLabel = Label(s.Body, "Which", 0, -22, ScrollWidth - 16, 40, 16, "", Faint, lines: 2);
        // Its size here too, as a decal has (Shape's Size slider: the same value, the twin with it).
        Label(s.Body, "SizeLabel", -96, -62, 70, 30, 16, "Size", Faint);
        partPaintSize = Slider(s.Body, "Size", 30, -62, 170, v => EditParts(p => p.SetSelectedSize(Parts.SizeSliderMin * Mathf.Pow(Parts.SizeSliderMax / Parts.SizeSliderMin, v))));
        likeBody = Button(s.Body, "LikeBody", 0, -110, 220, 40, "Same as the body", 18, () => DevScene.Parts?.SelectedLikeBody(), scale: 0.72f);
    }

    private void TickPartPaint()
    {
        Parts parts = DevScene.Parts;
        string text = parts is not { HasSelection: true } ? "Click a part on the dragon to give it its own colours"
            : !parts.SelectedPaintable ? parts.SelectedName + ": it has no paint"
            : parts.SelectedPainted ? parts.SelectedName + ": its own colours"
            : parts.SelectedName + (parts.SelectedHasShapeColors ? ": the colours it came with" : ": the body's colours");
        if (text != partPaintShown)
        {
            partPaintShown = text;
            Show(partPaintLabel, text);
            if (likeBody.GetComponentInChildren<UILabel>(true) is { } back)
                Show(back, parts is { SelectedHasShapeColors: true } ? "Original colours" : "Same as the body");
        }
        if (parts is { HasSelection: true } && !Input.GetMouseButton(0))
        {
            syncingSliders = true;
            partPaintSize.value = Mathf.InverseLerp(Mathf.Log(Parts.SizeSliderMin), Mathf.Log(Parts.SizeSliderMax), Mathf.Log(Mathf.Max(parts.SelectedSize, 1e-4f)));
            syncingSliders = false;
        }
        bool can = parts is { SelectedPaintable: true, SelectedPainted: true };
        if ((likeBody.GetState() == KAUIState.DISABLED) == can)
            likeBody.SetDisabled(!can);
    }

    // ------------------------------------------------------------------ Texture > Decals

    public const string DecalsName = "dragon-studio-decals";
    private UILabel decalLabel;
    private UISlider decalSize, decalTurn, decalOpacity;
    private KAButton decalRemove, decalImage;
    private string decalShown;
    private const float MinDecal = Decals.MinSize, MaxDecal = Decals.MaxSize;
    private static readonly List<string> decalFiles = new(); // images chosen for decals (tiles after the shapes)
    private static int decalFilesVersion;

    private void BuildDecal(Section s)
    {
        Transform b = s.Body;
        decalLabel = Label(b, "Which", 0, -20, ScrollWidth - 16, 36, 16, "", Faint, lines: 2);
        Label(b, "SizeLabel", -96, -62, 70, 30, 16, "Size", Faint);
        decalSize = Slider(b, "Size", 30, -62, 170, v => EditDecal(d => d.Size = MinDecal * Mathf.Pow(MaxDecal / MinDecal, v)));
        Label(b, "TurnLabel", -96, -104, 70, 30, 16, "Turn", Faint);
        decalTurn = Slider(b, "Turn", 30, -104, 170, v => EditDecal(d => d.Angle = Mathf.Round(v * 360)));
        Label(b, "OpacityLabel", -96, -146, 70, 30, 16, "Opacity", Faint);
        decalOpacity = Slider(b, "Opacity", 30, -146, 170, v => EditDecal(d => d.Opacity = Mathf.Round(v * 100) / 100));
        decalImage = Button(b, "Image", 0, -194, 220, 40, "Change image…", 18, ChooseDecalImage, scale: 0.72f);
        decalRemove = Button(b, "Remove", 0, -242, 220, 40, "Remove", 18, () =>
        {
            Decals d = DevScene.Painter?.Decals;
            d?.Remove(d.Selected);
        }, scale: 0.72f);
    }

    private void EditDecal(Action<Decal> edit)
    {
        Decals decals = DevScene.Painter?.Decals;
        if (decals?.Selected is not { } d)
            return;
        edit(d);
        decals.Changed(d, save: false);
        saveOnRelease = () => decals.Save();
    }

    private void TickDecal()
    {
        Decals decals = DevScene.Painter?.Decals;
        Decal d = decals?.Selected;
        string text = decals == null ? "No body to paint on" : d == null
            ? (decals.All.Count == 0 ? "Drag a decal from the right onto the dragon" : "Click a decal on the dragon, or drag a new one on")
            : Decals.Title(d.Image) + "   (drag it to move it, Delete removes it)";
        if (text != decalShown)
        {
            decalShown = text;
            Show(decalLabel, text);
        }
        foreach (KAButton button in new[] { decalRemove, decalImage })
            if ((button.GetState() == KAUIState.DISABLED) == (d != null))
                button.SetDisabled(d == null);
        if (d != null && !Input.GetMouseButton(0))
        {
            syncingSliders = true;
            decalSize.value = Mathf.Log(d.Size / MinDecal) / Mathf.Log(MaxDecal / MinDecal);
            decalTurn.value = Mathf.Repeat(d.Angle, 360) / 360;
            decalOpacity.value = Mathf.Clamp01(d.Opacity);
            syncingSliders = false;
        }
    }

    /// <summary>An image for the selected decal (or, none selected, a new tile to drag on), from the Textures folder
    /// or anywhere: PNG with transparency, white parts take the decal's colour.</summary>
    private void ChooseDecalImage()
    {
        FileDialog.Choose("Decal: choose an image", Painter.TexturesDir, folder: false, file =>
        {
            if (string.IsNullOrEmpty(file))
                return; // cancelled
            string stored = string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)),
                System.IO.Path.GetFullPath(Painter.TexturesDir), StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetFileName(file) : file;
            if (!decalFiles.Contains(stored))
            {
                decalFiles.Add(stored);
                decalFilesVersion++;
            }
            Decals decals = DevScene.Painter?.Decals;
            if (decals?.Selected is { } d)
            {
                d.Image = stored;
                decals.Changed(d, save: true);
            }
        });
    }

    /// <summary>On the right in Texture: the shapes and your images, to drag onto the dragon.</summary>
    private void BuildDecalsPanel()
    {
        Node tiles = Ui.Section("Decals", Ui.Stack(
                Ui.Each(() => (decalFilesVersion, DevScene.Painter?.Decals), DecalTiles).Columns(3, 12).Gap(10),
                Ui.Label("Drag a decal onto the dragon", 16, Faint),
                Ui.Label("Your own: a PNG, its white\ntakes the decal's colour", 14, Faint).Centered())
            .Centered().Gap(10));
        Ui.Show(DecalsName, Ui.Panel(Ui.Scroll(tiles), RightWidth, Height).If(() => Mode == StudioMode.Paint && !rightHidden),
            Edge.Right, depth: 10, layer: layer);
    }

    private static readonly Dictionary<string, Texture2D> decalIcons = new();

    private IEnumerable<Node> DecalTiles()
    {
        foreach (string shape in Decals.Shapes)
        {
            string image = shape;
            yield return Ui.Tile(Decals.Icon(shape), Decals.Title(shape)).OnPress(() => DevScene.Painter?.Decals?.BeginPlacing(image));
        }
        foreach (string file in decalFiles)
        {
            string image = file;
            yield return Ui.Tile(FileIcon(file), Decals.Title(file)).OnPress(() => DevScene.Painter?.Decals?.BeginPlacing(image));
        }
        yield return Ui.Tile(null, "Your image").Symbol("+", new Color(0.98f, 0.73f, 0.21f)).OnClick(ChooseDecalImage);
    }

    private static Texture2D FileIcon(string image)
    {
        if (decalIcons.TryGetValue(image, out Texture2D had) && had != null)
            return had;
        string file = System.IO.Path.Combine(Painter.TexturesDir, image);
        Texture2D t = new(2, 2, TextureFormat.RGBA32, false);
        try
        {
            if (System.IO.File.Exists(file))
                t.LoadImage(System.IO.File.ReadAllBytes(file));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"decals: couldn't read {file}: {e.Message}");
        }
        return decalIcons[image] = t;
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

    /// <summary>A section's header row (Settings: a toggle row, with the Graphics dropdown's arrow and a summary on the
    /// right), <paramref name="w"/> wide.</summary>
    private (GameObject, Transform, UILabel) HeaderRow(Transform parent, string name, float x, int w, string title)
    {
        GameObject header = Copy(options, TogglePath, parent, name, x, 0, g =>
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
        UILabel summary = Label(header.transform, "Summary", w / 2f - 64, 0, 112, 30, 15, "", Faint);
        summary.pivot = UIWidget.Pivot.Right;
        summary.alignment = NGUIText.Alignment.Right;
        summary.transform.localPosition = new Vector3(w / 2f - 10, 0, 0);
        summary.depth = bgDepth + 2;
        return (header, arrow.transform, summary);
    }

    /// <summary>A section: a header row (arrow, title, a summary on the right) that opens and closes its body.</summary>
    private Section AddSection(Panel panel, string title, float bodyHeight, Action<Section> build)
    {
        Transform content = panel.Content;
        Section s = new() { BodyHeight = bodyHeight };
        (GameObject header, Transform arrow, UILabel summary) = HeaderRow(content, "Header" + title, panel.X, panel.W - 4, title);
        s.Arrow = arrow;
        s.Summary = summary;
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
            bool shown = s.When?.Invoke() ?? true;
            s.WasShown = shown;
            s.Header.gameObject.SetActive(shown);
            if (!shown)
            {
                s.Body.gameObject.SetActive(false);
                continue;
            }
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
    private Color lastPicked;
    private object colourTarget; // what the palette colours: the painter (the body), a part, a decal

    private object ColourTarget() => TexPick switch
    {
        TexturePick.Part when DevScene.Parts is { SelectedPaintable: true } parts => parts.SelectedKey,
        TexturePick.Decal when DevScene.Painter?.Decals?.Selected is { } d => d,
        _ => DevScene.Painter,
    };

    /// <summary>A slot's colour on what the palette colours now (a part without its own: the body's).</summary>
    private Color TargetColor(int i)
    {
        Painter painter = DevScene.Painter;
        if (painter == null)
            return Color.white;
        if (TexPick == TexturePick.Part && DevScene.Parts is { SelectedPaintable: true } parts)
            return parts.SelectedColors?[i] ?? painter.GetColor(i);
        if (TexPick == TexturePick.Decal && painter.Decals?.Selected is { } d)
            return d.Color;
        return painter.GetColor(i);
    }

    private void SetTargetColor(Color c, bool save)
    {
        Painter painter = DevScene.Painter;
        if (painter == null)
            return;
        c.a = 1;
        if (TexPick == TexturePick.Part && DevScene.Parts is { SelectedPaintable: true } parts)
            parts.SetSelectedColor(slot, c, new[] { painter.GetColor(0), painter.GetColor(1), painter.GetColor(2) }, save);
        else if (TexPick == TexturePick.Decal && painter.Decals?.Selected is { } d)
        {
            d.Color = c;
            painter.Decals.Changed(d, save);
        }
        else if (TexPick == TexturePick.Body)
            painter.SetColor(slot, c, save);
    }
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

        TickPickTitle();
        TickPartPaint();
        TickDecal();
        foreach (Section sec in paintPanel.Sections) // sections that come and go with what's selected
            if (sec.When != null && sec.When() != sec.WasShown)
            {
                LayoutSections(paintPanel);
                break;
            }
        object target = ColourTarget();
        if (!ReferenceEquals(target, colourTarget))
        {
            colourTarget = target;
            bool one = target is Decal; // a decal has one colour
            if (one)
                SelectSlot(0);
            for (int i = 1; i < 3; i++)
                slotButtons[i].gameObject.SetActive(!one);
            slotButtons[0].transform.localPosition = new Vector3(one ? 0 : -84, slotButtons[0].transform.localPosition.y, 0);
            string[] names = one ? new[] { "Colour" } : (TexPick == TexturePick.Part ? DevScene.Parts?.SelectedSlots : null) ?? Painter.Slots;
            for (int i = 0; i < names.Length; i++) // a mushroom's: Cap, Spots, Stem
                if (slotButtons[i].GetComponentInChildren<UILabel>(true) is { } called)
                    Show(called, names[i]);
            markerPlaced = false;
        }
        for (int i = 0; i < 3; i++)
            if (swatches[i].color != TargetColor(i))
                swatches[i].color = TargetColor(i);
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
            lastPicked = Pick();
            SetTargetColor(lastPicked, save: false);
            picked = true;
        }
        else
        {
            picking = false;
            if (picked) // released: save once
            {
                picked = false;
                SetTargetColor(lastPicked, save: true);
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
        Color32 want = TargetColor(slot);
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
    private KAButton recordGif;

    /// <summary>Record GIF waits for the one being made.</summary>
    private void TickGifButtons()
    {
        if (recordGif != null && (recordGif.GetState() == KAUIState.DISABLED) != GifRecorder.Busy)
            recordGif.SetDisabled(GifRecorder.Busy);
    }

    private void BuildPlay(Transform page)
    {
        playPage = page;
        Transform column = Child(page, "Categories").transform;
        for (int i = 0; i < Categories.Length; i++)
        {
            string c = Categories[i];
            categoryTabs[c] = TabButton(column, "Cat" + c, -112, InsetTop - 36 - i * 54, 84, 46, c, 18, down: false, () => ShowCategory(c));
        }
        recordGif = Button(page, "RecordGif", 0, InsetBottom + 46, Width - 64, 44, "Record GIF", 18, GifRecorder.Start, scale: 0.72f);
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
    internal static string Pretty(string clip)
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
