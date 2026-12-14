using System;
using System.Collections.Generic;
using System.Linq;
using SoDMods.SodUi;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// My Designs (the top bar's Designs): every design the player made, for any dragon, the latest edited first, in the
/// store's look like the dragon browser (the user's design, 2026-12-13: designs first; a new one starts by choosing
/// its dragon). A card per design (its picture, name and model, "In game" on the one its model wears), New design
/// (the dragon browser, to choose the model), a filter by dragon, and on the right the picked one: its name (type to
/// rename it), its picture, Edit (it opens in the studio; a double-click on its card too), Wear in game (the one its
/// model wears; again: none), Duplicate and Delete (a second click deletes).
/// </summary>
internal static class DesignBrowser
{
    public const string Name = "dragon-studio-designs";

    private const int Height = 728, SideWidth = 330, Gap = 12, TitleHeight = 60, RowHeight = 40, PictureSize = 250;
    private const float CardTall = 1.25f, DoubleClick = 0.4f, ArmedSeconds = 4;
    private static readonly Color Gold = new(0.98f, 0.73f, 0.21f), Faint = new(0.82f, 0.84f, 0.8f), Light = new(0.95f, 0.91f, 0.8f);

    private static string selected;   // a design's id
    private static string filter;     // a species (type name); null: all
    private static string armed;      // Delete clicked once on this design
    private static float armedUntil, lastClickTime;
    private static string lastClick;
    private static bool open, reopen;

    public static bool IsOpen => open && Ui.Root(Name) != null;

    public static void Open()
    {
        DevScene.TakePicture(); // the open design as it is now
        selected = DevScene.Design?.Id ?? Designs.Latest().FirstOrDefault()?.Id;
        armed = null;
        if (filter != null && Designs.All.All(d => d.Model.Type != filter))
            filter = null;
        open = true;
        float screenWidth = Screen.width * 768f / Screen.height;
        int width = Mathf.Min(1220, Mathf.FloorToInt(screenWidth) - 24);
        int insetHeight = Height - 16 - TitleHeight - 10 - RowHeight - 10 - 16;
        Node left = Ui.Stack(
            Ui.StoreTitle("My Designs").Size(TitleHeight, 30),
            Ui.Each(() => (Designs.Version, filter), FilterRow),
            Ui.StoreInset(Ui.Scroll(Ui.Each(() => (Designs.Version, filter), Cards).Columns(4, 10).Gap(10))).Height(insetHeight)).Gap(10);
        Node side = Ui.StoreSide(Ui.Each(() => (selected, Designs.Version, armed), Side), SideWidth, Height - 32);
        Ui.Show(Name, Ui.StoreWindow(Ui.Row(left, side).Gap(Gap), width, Height).OnClose(Close),
            Edge.Center, depth: 50, layer: DevScene.Ui?.UiLayer ?? -1);
    }

    public static void Close()
    {
        open = false;
        Ui.Hide(Name);
    }

    /// <summary>Per frame (the studio's): Esc closes it (unless the dragon browser over it took that Esc); a Delete
    /// clicked once lets go after a few seconds.</summary>
    public static void Tick(bool escape)
    {
        if (reopen && Ui.Root(StudioUi.BarName) != null) // the studio rebuilt round another design: its UI is back
        {
            reopen = false;
            Open();
        }
        if (!open)
            return;
        if (Ui.Root(Name) == null)
        {
            Close(); // the studio was rebuilt under it
            return;
        }
        if (escape && Input.GetKeyDown(KeyCode.Escape) && !UICamera.inputHasFocus && !Ui.PopupOpen)
        {
            Close();
            return;
        }
        if (armed != null && Time.unscaledTime > armedUntil)
            armed = null;
    }

    private static IEnumerable<Design> Shown() => Designs.Latest().Where(d => filter == null || d.Model.Type == filter);

    // ------------------------------------------------------------------ the list

    private static IEnumerable<Node> FilterRow()
    {
        int n = Designs.All.Count;
        List<string> kinds = Designs.Latest().Select(d => d.Model.Type).Distinct().OrderBy(DragonNames.Of, StringComparer.OrdinalIgnoreCase).ToList();
        string[] choices = new[] { "All dragons" }.Concat(kinds.Select(t => $"{DragonNames.Of(t)} ({Designs.All.Count(d => d.Model.Type == t)})")).ToArray();
        yield return Ui.Row(
            Ui.Label(n == 1 ? "1 design, the latest first" : $"{n} designs, the latest first", 16, Faint).Width(470),
            Ui.Label("Show", 16, Faint),
            Ui.Dropdown(choices, () => filter == null ? 0 : kinds.IndexOf(filter) + 1, i => SetFilter(i == 0 ? null : kinds[i - 1]))).Gap(10);
    }

    private static void SetFilter(string type)
    {
        filter = type;
        if (Designs.Find(selected) is { } d && filter != null && d.Model.Type != filter)
            selected = Shown().FirstOrDefault()?.Id;
    }

    private static IEnumerable<Node> Cards()
    {
        yield return Ui.StoreCard(null, "New design", NewDesign).Sub("Choose a dragon").Symbol("+", Gold).Tall(CardTall);
        foreach (Design d in Shown())
        {
            Design mine = d;
            yield return Ui.StoreCard(() => Picture(mine), d.Name, () => Click(mine))
                .Sub(d.Model.Title).Badge(() => mine.Worn ? "In game" : null).Lit(() => selected == mine.Id).Tall(CardTall);
        }
    }

    private static Texture Picture(Design d) => ModelStage.DesignPicture(d) ?? ModelStage.Portrait(d.Model);

    /// <summary>A card: picks it; a second click on it soon after opens it.</summary>
    private static void Click(Design d)
    {
        bool again = lastClick == d.Id && Time.unscaledTime - lastClickTime < DoubleClick;
        lastClick = d.Id;
        lastClickTime = Time.unscaledTime;
        if (again)
        {
            Edit(d);
            return;
        }
        selected = d.Id;
        armed = null;
    }

    // ------------------------------------------------------------------ the picked one

    private static IEnumerable<Node> Side()
    {
        if (Designs.Find(selected) is not { } d)
        {
            yield return Ui.Stack(Ui.Space(220), Ui.Label("No design picked.\nNew design starts one.", 18, Faint).Centered()).Centered(true);
            yield break;
        }
        bool worn = d.Worn;
        yield return Ui.Stack(
                Ui.TextField(() => d.Name, name => Designs.Rename(d, name)).Limit(28),
                Ui.Label(d.Model.Title, 17, Light).Centered(),
                Ui.Label("Edited " + d.EditedText, 14, Faint).Centered(),
                Ui.Picture(() => Picture(d), PictureSize, PictureSize),
                Ui.StoreButton("Edit", () => Edit(d)),
                Ui.Row(Ui.StoreTab(worn ? "Worn in game" : "Wear in game", () => Designs.SetWorn(d, !worn)).Lit(() => worn).FontSize(18)),
                Ui.Row(Ui.StoreTab("Duplicate", () => Duplicate(d)).FontSize(18),
                       Ui.StoreTab(armed == d.Id ? "Click again" : "Delete", () => Delete(d)).Lit(() => armed == d.Id).FontSize(18)).SameWidth().Gap(8),
                Ui.Label(worn ? "Your dragons of this model wear it." : "Double-click a design to edit it.", 14, Faint).Centered())
            .Centered(true).Gap(8);
    }

    private static void Edit(Design d)
    {
        Close();
        if (d != DevScene.Design)
            DevScene.Open(d);
    }

    private static void Duplicate(Design d)
    {
        selected = Designs.Duplicate(d).Id;
        armed = null;
    }

    /// <summary>The first click arms it; the second deletes. The design open in the studio: the studio opens the
    /// latest of the others (none left: a new one for the same dragon), and this window stays.</summary>
    private static void Delete(Design d)
    {
        if (armed != d.Id)
        {
            armed = d.Id;
            armedUntil = Time.unscaledTime + ArmedSeconds;
            return;
        }
        armed = null;
        bool inStudio = d == DevScene.Design;
        Designs.Delete(d);
        selected = Shown().FirstOrDefault()?.Id ?? Designs.Latest().FirstOrDefault()?.Id;
        if (!inStudio)
            return;
        Design next = Designs.LastOpened ?? Designs.Create(d.Model);
        DevScene.Open(next);
        reopen = true; // once the studio's UI is back (its layer is only known then)
    }

    // ------------------------------------------------------------------ a new one

    /// <summary>The dragon browser over this window: its Start design makes the design and opens it.</summary>
    private static void NewDesign() => DragonBrowser.Open();
}
