using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// A <b>Designs</b> tab in the game's dragon customize screen (<see cref="UiDragonCustomization"/>: the journal's
/// dragon page, the stables), under Saddles, Skins and Glow (the user, 2026-12-16; mockup
/// <c>docs/mockups/designs-tab.html</c>). Its grid, where the other tabs' items are: <b>New design</b>, <b>Original</b>
/// (the dragon as the game made it) and the designs for this dragon's model, the latest edited first. A click wears one
/// on this dragon (each dragon its own: <see cref="Designs.SetWorn"/>), on the preview at once. Under the grid, where
/// the colour picker is: the worn one, and <b>Edit in Studio</b>. New design asks where to start (the original look,
/// or a copy of what it wears) and opens the studio on it; <b>Back to game</b> comes back to this tab (your active
/// dragon; the journal only shows that one).
/// <para>
/// The tab button is the game's own (<c>CatTemplateBtn</c>, duplicated into the category menu as the game makes its
/// tabs), with an icon drawn here. The game marks the picked tab by disabling it (every click it doesn't know runs that
/// loop), so the tab's click goes through the game's code, and the cards' and Edit's clicks don't
/// (<see cref="Click"/>). While the tab is up, the item menu is switched off and the current tab's panel (the colour
/// picker, the glow's) hidden; another tab's click gives them back before the game handles it. The grid is a clipped
/// panel with a scroll view over the item menu's backing; the cards are copies of the item menu's <c>Template</c>
/// (the "+" is its own AddIcon), the panel below a copy of the colour picker's box, Edit a copy of Stats.
/// </para>
/// </summary>
[HarmonyPatch]
internal static class DesignsTab
{
    private const string Prefix = "DragonStudioDesigns";
    public const string TabName = Prefix + "Tab";
    private const string RootName = Prefix + "Root", CardName = Prefix + "Card:", EditName = Prefix + "Edit";
    private const string NewKey = "new", OriginalKey = "original";

    // The item menu's own grid (UiItemMenu's KAUIMenu (Clipped): clipped to 354 x 322 around (187.3, 101) in
    // Anchor-Center, three cards a row 117 apart from x 69, rows 134 apart from y 204.5: two rows show, then it
    // scrolls); the colour picker's box (ColorSelection/ColorPicker/BkgInfoTooltip: 385 x 246 around (203, -202)), its
    // darker strip 68 below.
    private static readonly Vector2 ClipCenter = new(187.3f, 101), ClipSize = new(354, 322), DetailCenter = new(203, -202);
    private const float FirstCardX = 69, CardStepX = 117, FirstRowY = 204.5f, CardStepY = 134, StripY = -68;
    private static readonly Color Gold = new(1f, 0.83f, 0.3f), Light = new(0.88f, 0.86f, 0.93f);

    private static readonly AccessTools.FieldRef<KAUISelectDragon, KAUISelectDragonMenu> menuOf =
        AccessTools.FieldRefAccess<KAUISelectDragon, KAUISelectDragonMenu>("mMenu");

    private sealed class View
    {
        public GameObject Root, Grid, Detail;
        public UIScrollView Scroll;
        public bool Shown;
        public string Built;      // what the grid and panel show; rebuilt when it changes
        public GameObject Spinner; // on the worn card while its look is being made
        public UILabel Line;      // under the title: who wears it, or "Loading..."
        public string LineText;
    }

    private static readonly ConditionalWeakTable<UiDragonCustomization, View> views = new();
    private static int openTabFor;      // the dragon whose Designs tab opens next (back from the studio)
    private static int returnPet;       // back from the studio: open the journal on this dragon's tab once the level is in
    private static string returnLevel;
    private static float returnUntil, returnSettle;
    private static string lastError;

    // ------------------------------------------------------------------ the game's window

    [HarmonyPatch(typeof(UiDragonCustomization), "Update"), HarmonyPostfix]
    private static void Tick(UiDragonCustomization __instance)
    {
        try
        {
            UiDragonCustomization w = __instance;
            if (GameSession.Active || w._MenuList == null || w._MenuList.Length == 0 || w._MenuList[0] == null)
                return;
            View v = views.GetOrCreateValue(w);
            RaisedPetData data = w.pPetData;
            bool can = data != null && !w._IsFirstTime && GameSession.IsStudioDragon(data);
            KAUIMenu cats = w._MenuList[0];
            KAWidget tab = Item(cats, TabName);
            if (tab == null && can && w._Tabs != null && w._Tabs.Any(t => Item(cats, t._BtnName) != null))
                tab = AddTab(w, cats);
            if (tab != null && tab.GetVisibility() != can)
                tab.SetVisibility(can);
            if (v.Shown)
            {
                if (can)
                    Keep(w, v);
                else
                    Hide(w, v, givePanelBack: true);
            }
            if (can && tab != null && openTabFor != 0 && openTabFor == data.RaisedPetID)
            {
                openTabFor = 0;
                w.OnClick(tab);
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>The cards' and Edit's clicks are ours alone (the game's would un-mark the picked tab); another tab's
    /// click first gives the item menu and its panel back.</summary>
    [HarmonyPatch(typeof(UiDragonCustomization), nameof(UiDragonCustomization.OnClick)), HarmonyPrefix]
    private static bool Click(UiDragonCustomization __instance, KAWidget inItem)
    {
        if (inItem == null)
            return true;
        try
        {
            string name = inItem.name;
            if (name.StartsWith(CardName))
            {
                Pick(__instance, name.Substring(CardName.Length));
                return false;
            }
            if (name == EditName)
            {
                if (Designs.WornFor(__instance.pPetData) is { } d)
                    GameSession.Open(__instance.pPetData, d);
                return false;
            }
            if (views.TryGetValue(__instance, out View v) && v.Shown && __instance._Tabs != null && __instance._Tabs.Any(t => t._BtnName == name))
                Hide(__instance, v, givePanelBack: false); // the game's SelectTab shows the clicked tab's panel
        }
        catch (Exception e)
        {
            Report(e);
        }
        return true;
    }

    [HarmonyPatch(typeof(UiDragonCustomization), nameof(UiDragonCustomization.OnClick)), HarmonyPostfix]
    private static void Clicked(UiDragonCustomization __instance, KAWidget inItem)
    {
        if (inItem == null || inItem.name != TabName)
            return;
        try
        {
            Show(__instance, views.GetOrCreateValue(__instance));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static KAWidget Item(KAUIMenu menu, string name)
    {
        for (int i = 0; i < menu.GetNumItems(); i++)
            if (menu.GetItemAt(i) is { } item && item != null && item.name == name)
                return item;
        return null;
    }

    /// <summary>The game's way (UiDragonCustomization.OnClick on its dragon button): a copy of CatTemplateBtn in the
    /// category menu, under the others.</summary>
    private static KAWidget AddTab(UiDragonCustomization w, KAUIMenu cats)
    {
        KAWidget tab = w.DuplicateWidget("CatTemplateBtn");
        if (tab == null)
            return null;
        tab.name = TabName;
        tab.SetVisibility(true);
        tab.SetTexture(Icons.Tab);
        if (tab._TooltipInfo != null)
            tab._TooltipInfo._Text = new LocaleString("Designs");
        cats.AddWidget(tab);
        return tab;
    }

    private static void Show(UiDragonCustomization w, View v)
    {
        v.Shown = true;
        KAUISelectDragonMenu menu = menuOf(w);
        if (menu != null)
        {
            menu._CurrentTab?.OnSelected(false, w);
            menu.gameObject.SetActive(false);
        }
        if (w.mPet != null && !w.mPet.pIsGlowDisabled) // as the game does leaving its Glow tab
        {
            w.mPet.pIsGlowDisabled = true;
            w.mPet.RemoveGlowEffect();
        }
        if (v.Root == null)
            Build(w, v);
        v.Root.SetActive(true);
        v.Built = null;
        Keep(w, v);
        v.Scroll.ResetPosition();
    }

    private static void Hide(UiDragonCustomization w, View v, bool givePanelBack)
    {
        v.Shown = false;
        if (v.Root != null)
            v.Root.SetActive(false);
        KAUISelectDragonMenu menu = menuOf(w);
        if (menu == null)
            return;
        menu.gameObject.SetActive(true);
        if (givePanelBack)
            menu._CurrentTab?.OnSelected(true, w);
    }

    /// <summary>Every frame while the tab is up: the game's panel stays hidden, and the grid follows the designs.</summary>
    private static void Keep(UiDragonCustomization w, View v)
    {
        KAUISelectDragonMenu menu = menuOf(w);
        if (menu != null)
        {
            if (menu.gameObject.activeSelf)
                menu.gameObject.SetActive(false);
            if (menu._CurrentTab?._SelectionPanel is { } panel && panel != null && panel.activeSelf)
                panel.SetActive(false);
        }
        RaisedPetData data = w.pPetData;
        Design worn = Designs.WornFor(data);
        string built = BuiltKey(data, worn);
        if (built != v.Built)
        {
            v.Built = built;
            Fill(w, v, data, worn);
        }
        // Picked, its look still being made (GameLooks: ready a piece a frame, then made in one): a spinner on its card.
        bool loading = GameLooks.IsLoading(data.RaisedPetID);
        if (v.Spinner != null)
        {
            if (v.Spinner.activeSelf != loading)
                v.Spinner.SetActive(loading);
            if (loading)
                v.Spinner.transform.Find("Arc").localRotation = Quaternion.Euler(0, 0, -Time.unscaledTime * 400f);
        }
        if (v.Line != null)
            v.Line.text = loading ? "Loading..." : v.LineText;
    }

    private static string BuiltKey(RaisedPetData data, Design worn) => data.RaisedPetID + "|" + data.Name + "|" + Designs.Version + "|" + worn?.Id;

    // ------------------------------------------------------------------ picking

    private static void Pick(UiDragonCustomization w, string key)
    {
        RaisedPetData data = w.pPetData;
        if (data == null || DragonModel.Of(data) is not { } model)
            return;
        if (key == NewKey)
        {
            NewDesign(data, model);
            return;
        }
        Design d = key == OriginalKey ? null : Designs.Find(key);
        if (d == null && key != OriginalKey)
            return;
        if (Designs.WornFor(data) == d)
            return;
        Designs.SetWorn(data, d);
        GameLooks.Refresh(data.RaisedPetID); // made from the next frame on: the pick is drawn first
        if (views.TryGetValue(w, out View v) && v.Root != null) // picked at once, its spinner on
        {
            v.Built = BuiltKey(data, d);
            Fill(w, v, data, d);
            Keep(w, v);
        }
        Plugin.Log.LogInfo($"designs tab: {data.Name} (pet {data.RaisedPetID}) wears {(d == null ? "its original look" : "\"" + d.Name + "\"")}");
    }

    /// <summary>Wearing nothing: a new design from the original look. Wearing one: asks, the original or a copy of it.</summary>
    private static void NewDesign(RaisedPetData data, DragonModel model)
    {
        Design worn = Designs.WornFor(data);
        if (worn == null)
        {
            Start(data, Designs.Create(model, data.Name + "'s design"));
            return;
        }
        KAUIGenericDB db = GameUtilities.CreateKAUIGenericDB("PfKAUIGenericDB", Prefix + "New");
        db.SetButtonVisibility(inYesBtn: true, inNoBtn: true, inOKBtn: false, inCloseBtn: true);
        db.SetText($"A new design for {data.Name}.\nStart from the original look, or from a copy of \"{worn.Name}\"?", interactive: false);
        if (db.FindItem("YesBtn") is { } yes)
            yes.SetText("Original");
        if (db.FindItem("NoBtn") is { } no)
            no.SetText("Copy");
        db._YesMessage = "original";
        db._NoMessage = "copy";
        db._CloseMessage = "close";
        db.OnMessageReceived += message =>
        {
            KAUI.RemoveExclusive(db);
            Object.Destroy(db.gameObject);
            if (message == "original")
                Start(data, Designs.Create(model, data.Name + "'s design"));
            else if (message == "copy")
                Start(data, Designs.Duplicate(worn));
        };
        KAUI.SetExclusive(db);
    }

    private static void Start(RaisedPetData data, Design d)
    {
        Designs.SetWorn(data, d);
        GameLooks.Refresh(data.RaisedPetID);
        GameSession.Open(data, d);
    }

    // ------------------------------------------------------------------ back from the studio

    /// <summary>Back to game: once the level is in again, the journal opens on this dragon's Designs tab, if it's the
    /// active dragon (the journal's dragon page only shows that one; otherwise you're back in the world).</summary>
    public static void ReturnTo(int raisedPetId, string level)
    {
        returnPet = raisedPetId;
        returnLevel = level;
        returnUntil = Time.realtimeSinceStartup + 120;
        returnSettle = 0;
    }

    /// <summary>The plugin's late update (<see cref="Hooks"/>).</summary>
    public static void LateUpdate()
    {
        if (returnPet == 0)
            return;
        try
        {
            float now = Time.realtimeSinceStartup;
            if (now > returnUntil)
            {
                returnPet = 0;
                return;
            }
            if (GameSession.Active || RsResourceManager.pLevelLoading || RsResourceManager.pLevelLoadingScreen ||
                RsResourceManager.pCurrentLevel != returnLevel || SanctuaryManager.pCurPetInstance == null || AvAvatar.pObject == null)
            {
                returnSettle = 0;
                return;
            }
            if (returnSettle == 0)
                returnSettle = now + 1.5f; // the level's own start (its UI, the dragon landing) first
            if (now < returnSettle)
                return;
            int pet = returnPet;
            returnPet = 0;
            if (SanctuaryManager.pCurPetInstance.pData?.RaisedPetID != pet)
                return;
            openTabFor = pet;
            JournalLoader.Load("EquipBtn", "CustomiseDragon", setDefaultMenuItem: true, null);
            Plugin.Log.LogInfo("designs tab: back from the studio, the journal on it");
        }
        catch (Exception e)
        {
            returnPet = 0;
            Report(e);
        }
    }

    // ------------------------------------------------------------------ building

    private static void Build(UiDragonCustomization w, View v)
    {
        Transform anchor = w.transform.Find("Anchor-Center");
        v.Root = Child(anchor, RootName);

        // The grid: a clipped panel over the item menu's backing, above the window's own panel.
        v.Grid = Child(v.Root.transform, "Grid");
        UIPanel clip = v.Grid.AddComponent<UIPanel>();
        UIPanel window = NGUITools.FindInParents<UIPanel>(anchor.gameObject);
        clip.depth = (window != null ? window.depth : 0) + 1;
        clip.clipping = UIDrawCall.Clipping.SoftClip;
        clip.baseClipRegion = new Vector4(ClipCenter.x, ClipCenter.y, ClipSize.x, ClipSize.y);
        clip.clipSoftness = Vector2.zero; // as the game's
        v.Scroll = v.Grid.AddComponent<UIScrollView>();
        v.Scroll.movement = UIScrollView.Movement.Vertical;
        v.Scroll.dragEffect = UIScrollView.DragEffect.MomentumAndSpring;
        v.Scroll.restrictWithinPanel = true;
        v.Scroll.disableDragIfFits = true;
        v.Scroll.scrollWheelFactor = 800f; // this NGUI scales wheel input by the UI root's tiny world scale (ModSettings)

        // The panel below: the colour picker's box and strip.
        v.Detail = Child(v.Root.transform, "Detail");
        v.Detail.transform.localPosition = DetailCenter;
        if (anchor.Find("ColorSelection/ColorPicker/BkgInfoTooltip") is { } box)
            Copy(box.gameObject, v.Detail.transform, "Box", Vector2.zero);
        if (anchor.Find("ColorSelection/ColorPicker/BkgBasePreviewBuy") is { } strip)
            Copy(strip.gameObject, v.Detail.transform, "Strip", new Vector2(0, StripY));
    }

    /// <summary>The cards and the panel, again.</summary>
    private static void Fill(UiDragonCustomization w, View v, RaisedPetData data, Design worn)
    {
        Transform anchor = w.transform.Find("Anchor-Center");
        foreach (Transform old in v.Grid.transform.Cast<Transform>().ToList())
            Object.Destroy(old.gameObject);
        if (v.Detail.transform.Find("Content") is { } oldContent)
            Object.Destroy(oldContent.gameObject);
        DragonModel model = DragonModel.Of(data).Value;

        var cards = new List<(string key, string label, Texture picture)>
        {
            (NewKey, "New design", null),
            (OriginalKey, "Original", ModelStage.SavedPortrait(model)),
        };
        foreach (Design d in Designs.Latest().Where(d => d.Model.Equals(model)))
            cards.Add((d.Id, d.Name, Picture(d.PictureFile)));
        string wornKey = worn?.Id ?? OriginalKey;
        GameObject template = anchor.Find("Template")?.gameObject;
        GameObject labelTemplate = anchor.Find("StatsBtn/Label")?.gameObject;
        v.Spinner = null;
        for (int i = 0; i < cards.Count && template != null; i++)
        {
            var c = cards[i];
            Vector2 at = new(FirstCardX + i % 3 * CardStepX, FirstRowY - i / 3 * CardStepY);
            GameObject card = Card(v, template, labelTemplate, c.key, c.label, c.picture, at, c.key == wornKey);
            if (c.key == wornKey)
                v.Spinner = Spinner(card.transform);
        }
        v.Scroll.ResetPosition();

        // The worn one, and Edit.
        Transform content = Child(v.Detail.transform, "Content").transform;
        string title = worn?.Name ?? "Original";
        string sub = worn != null ? $"{worn.Model.Title}, edited {worn.EditedText}" : $"{data.Name} as the game made it";
        string line = worn != null ? $"{data.Name} wears it" : "Pick a design to wear it, or make a new one";
        Text(labelTemplate, content, "Title", new Vector2(0, 84), 350, 34, 28, title, Gold);
        Text(labelTemplate, content, "Sub", new Vector2(0, 52), 350, 24, 18, sub, Light);
        v.Line = Text(labelTemplate, content, "Line", new Vector2(0, 24), 350, 24, 18, line, Light);
        v.LineText = line;
        if (worn != null && Colours(worn) is { Count: > 0 } colours)
        {
            Text(labelTemplate, content, "Colours", new Vector2(-48, -8), 110, 24, 18, "Colours", Light);
            for (int i = 0; i < colours.Count; i++)
            {
                UITexture dot = Child(content, "Colour" + i).AddComponent<UITexture>();
                dot.mainTexture = Icons.Dot;
                dot.width = dot.height = 26;
                dot.color = colours[i];
                dot.depth = 4;
                dot.transform.localPosition = new Vector2(22 + i * 34, -8);
            }
        }
        if (worn != null && anchor.Find("StatsBtn") is { } stats)
        {
            GameObject edit = Copy(stats.gameObject, content, EditName, new Vector2(0, StripY));
            Widen(edit, 76);
            edit.GetComponent<KAWidget>().SetText("Edit in Studio");
            edit.GetComponent<KAWidget>().SetVisibility(true);
        }
        SetLayer(v.Root, anchor.gameObject.layer);
    }

    /// <summary>A copy of the item menu's card: its frame and backing, the picture (or the "+"), a name, a check when worn.</summary>
    private static GameObject Card(View v, GameObject template, GameObject labelTemplate, string key, string label, Texture picture, Vector2 at, bool worn)
    {
        GameObject card = Copy(template, v.Grid.transform, CardName + key, at);
        card.GetComponent<KAWidget>().SetVisibility(true); // the template is hidden, and the game skips hidden widgets' clicks
        foreach (Transform part in card.transform)
            part.gameObject.SetActive(part.name is "TemplateBkg" or "CellBkg" or "Background" || part.name == "AddIcon" && key == NewKey);
        foreach (UIWidget widget in card.GetComponentsInChildren<UIWidget>(true))
            widget.enabled = true;
        if (card.transform.Find("Background")?.GetComponent<UITexture>() is { } pic)
        {
            pic.mainTexture = picture;
            pic.enabled = picture != null;
            pic.width = pic.height = 96;
        }
        if (card.transform.Find("AddIcon") is { } add)
            add.localPosition = new Vector3(0, 10, 0);
        if (card.transform.Find("TemplateBkg/Frame")?.GetComponent<UIWidget>() is { } frame)
            frame.color = worn ? Gold : Color.white;
        // The name on a dark strip along the picture's foot (no outline: this font draws its spaces then).
        UITexture caption = Child(card.transform, "Caption").AddComponent<UITexture>();
        caption.mainTexture = Texture2D.whiteTexture;
        caption.color = new Color(0, 0, 0, 0.6f);
        caption.width = 96;
        caption.height = 30;
        caption.depth = -2;
        caption.transform.localPosition = new Vector2(0, -33);
        Text(labelTemplate, card.transform, "Name", new Vector2(0, -33), 92, 30, 16, label, Color.white, lines: 2);
        if (worn)
        {
            UITexture check = Child(card.transform, "Worn").AddComponent<UITexture>();
            check.mainTexture = Icons.Check;
            check.width = check.height = 36;
            check.depth = 8;
            check.transform.localPosition = new Vector2(44, 42);
        }
        UIDragScrollView drag = card.AddComponent<UIDragScrollView>();
        drag.scrollView = v.Scroll;
        card.SetActive(true);
        return card;
    }

    /// <summary>Over the picture while the dragon's look is being made: the picture dimmed, an arc turning.</summary>
    private static GameObject Spinner(Transform card)
    {
        GameObject spinner = Child(card, "Loading");
        UITexture shade = Child(spinner.transform, "Shade").AddComponent<UITexture>();
        shade.mainTexture = Texture2D.whiteTexture;
        shade.color = new Color(0, 0, 0, 0.55f);
        shade.width = shade.height = 92;
        shade.depth = 7;
        UITexture arc = Child(spinner.transform, "Arc").AddComponent<UITexture>();
        arc.mainTexture = Icons.Arc;
        arc.width = arc.height = 44;
        arc.depth = 8;
        spinner.transform.localPosition = new Vector3(0, 6, 0);
        spinner.SetActive(false);
        return spinner;
    }

    /// <summary>Stats, wider (its backing, button and label).</summary>
    private static void Widen(GameObject button, int by)
    {
        foreach (string part in new[] { "Background", "Backing", "Label" })
            if (button.transform.Find(part)?.GetComponent<UIWidget>() is { } widget)
                widget.width += by;
        if (button.GetComponent<BoxCollider>() is { } box)
            box.size = new Vector3(box.size.x + by, box.size.y, box.size.z);
    }

    /// <summary>A label in the game's font (Stats'), made fresh: a copy of Stats' label resets its width once it starts
    /// (NGUI's upgrade of old labels), whatever's set. Shrinks to fit, on up to <paramref name="lines"/> lines.</summary>
    private static UILabel Text(GameObject template, Transform parent, string name, Vector2 at, int width, int height, int size, string text, Color color, int lines = 1)
    {
        if (template == null || template.GetComponent<UILabel>() is not { } from)
            return null;
        UILabel label = Child(parent, name).AddComponent<UILabel>();
        if (from.bitmapFont != null)
            label.bitmapFont = from.bitmapFont;
        else
            label.trueTypeFont = from.trueTypeFont;
        label.overflowMethod = UILabel.Overflow.ShrinkContent;
        label.multiLine = lines > 1;
        label.maxLineCount = lines;
        label.alignment = NGUIText.Alignment.Center;
        label.width = width;
        label.height = height;
        label.fontSize = size;
        label.color = color;
        label.depth = 6;
        label.text = text;
        label.transform.localPosition = at;
        return label;
    }

    private static GameObject Copy(GameObject from, Transform parent, string name, Vector2 at)
    {
        GameObject go = Object.Instantiate(from, parent, false);
        go.name = name;
        go.transform.localPosition = new Vector3(at.x, at.y, 0);
        go.SetActive(true);
        return go;
    }

    private static GameObject Child(Transform parent, string name)
    {
        GameObject go = new(name) { layer = parent.gameObject.layer };
        go.transform.SetParent(parent, false);
        return go;
    }

    private static void SetLayer(GameObject go, int layer)
    {
        go.layer = layer;
        foreach (Transform t in go.transform)
            SetLayer(t.gameObject, layer);
    }

    // ------------------------------------------------------------------ pictures, colours

    private static readonly Dictionary<string, (DateTime when, Texture2D texture)> pictures = new();

    /// <summary>A design's picture (taken when you leave it in the studio), read again when the file changes.</summary>
    private static Texture2D Picture(string file)
    {
        if (!File.Exists(file))
            return null;
        DateTime when = File.GetLastWriteTimeUtc(file);
        if (pictures.TryGetValue(file, out var had) && had.when == when && had.texture != null)
            return had.texture;
        Texture2D t = new(2, 2, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = Path.GetFileName(Path.GetDirectoryName(file)) };
        if (!t.LoadImage(File.ReadAllBytes(file)))
        {
            Object.Destroy(t);
            return null;
        }
        if (had.texture != null)
            Object.Destroy(had.texture);
        pictures[file] = (when, t);
        return t;
    }

    /// <summary>Its paint's three colours (Skin, Pattern, Details), as its paint.json has them.</summary>
    private static List<Color> Colours(Design d)
    {
        var colours = new List<Color>();
        if (!File.Exists(d.PaintFile))
            return colours;
        string json = File.ReadAllText(d.PaintFile);
        foreach (string slot in new[] { "Skin", "Pattern", "Details" })
            if (Regex.Match(json, "\"" + slot + "\"\\s*:\\s*\"(#[0-9A-Fa-f]{6})\"") is { Success: true } m &&
                ColorUtility.TryParseHtmlString(m.Groups[1].Value, out Color c))
                colours.Add(c);
        return colours;
    }

    // ------------------------------------------------------------------ hot reload, the mod off

    /// <summary>Takes this tab away from every open customize screen (an earlier build's: its clicks would run its code),
    /// giving the item menu and its panel back.</summary>
    public static void RemoveAll()
    {
        foreach (UiDragonCustomization w in Object.FindObjectsOfType<UiDragonCustomization>(true))
        {
            Transform root = w.transform.Find("Anchor-Center/" + RootName);
            bool wasShown = root != null && root.gameObject.activeSelf;
            if (root != null)
                Object.Destroy(root.gameObject);
            if (w._MenuList is { Length: > 0 } && w._MenuList[0] is { } cats && Item(cats, TabName) is { } tab)
            {
                cats.RemoveWidget(tab);
                Object.Destroy(tab.gameObject);
            }
            if (menuOf(w) is { } menu && menu != null && (wasShown || !menu.gameObject.activeSelf))
            {
                menu.gameObject.SetActive(true);
                menu._CurrentTab?.OnSelected(true, w);
            }
        }
    }

    private static void Report(Exception e)
    {
        string text = e.ToString();
        if (text == lastError)
            return;
        lastError = text;
        Plugin.Log.LogError("designs tab: " + text);
    }

    // ------------------------------------------------------------------ icons, drawn here (no game art)

    private static class Icons
    {
        private static Texture2D tab, check, dot, arc;
        private static readonly Color Ink = new(0.16f, 0.1f, 0.05f), Paper = new(0.98f, 0.95f, 0.87f);

        /// <summary>A pencil and a spark, white with a dark outline, as the game's tab icons are.</summary>
        public static Texture2D Tab => tab != null ? tab : tab = Draw(64, "DesignsTab", p =>
        {
            Vector2 a = new(25, 39), b = new(48, 16), tip = new(13, 51);
            Vector2 side = new Vector2(-(b - a).y, (b - a).x).normalized * 7;
            float body = Segment(p, a, b) - 7;
            float point = Triangle(p, tip, a + side, a - side);
            float spark = Mathf.Min(Segment(p, new(47, 37), new(47, 53)), Segment(p, new(39, 45), new(55, 45))) - 2.2f;
            float shape = Mathf.Min(Mathf.Min(body, point), spark);
            float band = Mathf.Abs(Vector2.Dot(p - (b - (b - a).normalized * 7), (b - a).normalized)) - 1.2f; // the eraser's band
            Color fill = band < 0 && body < 0 ? Ink : Paper;
            return Ink.Over(fill, Cover(shape)).WithAlpha(Cover(shape - 3));
        });

        /// <summary>Worn: a green disc with a white check.</summary>
        public static Texture2D Check => check != null ? check : check = Draw(40, "DesignsWorn", p =>
        {
            Vector2 c = new(20, 20);
            float disc = (p - c).magnitude - 18;
            float mark = Mathf.Min(Segment(p, new(11, 20), new(17, 27)), Segment(p, new(17, 27), new(29, 13))) - 2.6f;
            Color green = new(0.3f, 0.7f, 0.15f), rim = new(0.96f, 0.94f, 0.86f);
            Color col = rim.Over(green, Cover(disc + 2.5f));
            col = col.Over(Color.white, Cover(mark));
            return col.WithAlpha(Cover(disc));
        });

        /// <summary>Loading: three quarters of a ring, fading towards its tail (turned as it waits).</summary>
        public static Texture2D Arc => arc != null ? arc : arc = Draw(48, "DesignsLoading", p =>
        {
            Vector2 d = p - new Vector2(24, 24);
            float ring = Mathf.Abs(d.magnitude - 17) - 3.5f;
            float turn = Mathf.Repeat(Mathf.Atan2(d.y, d.x) / (2 * Mathf.PI), 1f); // 0..1 round the ring
            float tail = Mathf.Clamp01((turn - 0.25f) / 0.75f);
            return new Color(1f, 0.9f, 0.55f, Cover(ring) * tail);
        });

        /// <summary>A colour swatch: a white disc (tinted) with a darker rim.</summary>
        public static Texture2D Dot => dot != null ? dot : dot = Draw(32, "DesignsDot", p =>
        {
            float disc = (p - new Vector2(16, 16)).magnitude - 14;
            return new Color(0.35f, 0.35f, 0.35f).Over(Color.white, Cover(disc + 2)).WithAlpha(Cover(disc));
        });

        /// <summary>Pixels from a function of the point (y down, pixel centres).</summary>
        private static Texture2D Draw(int size, string name, Func<Vector2, Color> shade)
        {
            Texture2D t = new(size, size, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    pixels[y * size + x] = shade(new Vector2(x + 0.5f, size - (y + 0.5f)));
            t.SetPixels(pixels);
            t.Apply();
            Object.DontDestroyOnLoad(t);
            return t;
        }

        /// <summary>How much of a pixel a shape covers, from its signed distance (negative inside).</summary>
        private static float Cover(float distance) => Mathf.Clamp01(0.5f - distance);

        private static float Segment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float h = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return (p - a - ab * h).magnitude;
        }

        private static float Triangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d = Mathf.Min(Segment(p, a, b), Mathf.Min(Segment(p, b, c), Segment(p, c, a)));
            float s1 = Cross(b - a, p - a), s2 = Cross(c - b, p - b), s3 = Cross(a - c, p - c);
            bool inside = s1 >= 0 && s2 >= 0 && s3 >= 0 || s1 <= 0 && s2 <= 0 && s3 <= 0;
            return inside ? -d : d;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }

    private static Color Over(this Color under, Color over, float amount) => Color.Lerp(under, over, amount);

    private static Color WithAlpha(this Color c, float a) => new(c.r, c.g, c.b, a);
}
