using System;
using System.Collections.Generic;
using System.Linq;
using SoDMods.SodUi;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// The dragon browser, for a new design (My Designs' New design): every dragon model the game has, found the way its
/// store finds dragons (the user's design, 2026-12-12, from the Dragon Eggs store): class tabs (All Dragons first:
/// the ones you have designs for at its front, the latest edited first), cards with each species' portrait
/// (<see cref="ModelStage.Portrait"/>) in a scrolling grid, and on the right the picked one in 3D (drag to turn it),
/// its stages (Baby, Broad Wing, Titan Wing: the ones it has a model for) and Start design, which makes a design for
/// that model and opens it in the studio. Made of SodUi's store parts (copies of the store's own widgets), over My
/// Designs; Esc or the red X closes it, back to My Designs.
/// </summary>
internal static class DragonBrowser
{
    public const string Name = "dragon-studio-browser";

    private const int Height = 728, SideWidth = 330, Gap = 12, TitleHeight = 60, PictureWidth = 300, PictureHeight = 360;
    private static readonly Color Gold = new(0.98f, 0.73f, 0.21f), Faint = new(0.82f, 0.84f, 0.8f);

    // The store's order of the classes.
    private static readonly DragonClass[] ClassOrder =
    {
        DragonClass.SHARP, DragonClass.MYSTERY, DragonClass.BOULDER, DragonClass.STOKER, DragonClass.TRACKER,
        DragonClass.STRIKE, DragonClass.TIDAL, DragonClass.FEAR,
    };

    private static DragonClass? tab;      // null: All Dragons
    private static string picked;         // a species (type name)
    private static RaisedPetStage stage;
    private static bool open;

    /// <summary>It's shown (the studio's editors and camera leave the mouse and keys alone).</summary>
    public static bool IsOpen => open && Ui.Root(Name) != null;

    public static void Open()
    {
        if (SanctuaryData.pInstance?._PetTypes == null)
            return;
        DragonModel current = DevScene.Model;
        picked = current.Type;
        stage = current.Stage;
        open = true;
        float screenWidth = Screen.width * 768f / Screen.height;
        int width = Mathf.Min(1220, Mathf.FloorToInt(screenWidth) - 24);
        int insetHeight = Height - 16 - TitleHeight - 10 - 82 - 10 - 16;

        Node left = Ui.Stack(
            Ui.StoreTitle("Choose a Dragon for Your Design").Size(TitleHeight, 30),
            Ui.Each(() => 0, Tabs).Columns(4, 10).Gap(6),
            Ui.StoreInset(Ui.Scroll(Ui.Each(() => tab, Cards).Columns(5, 10).Gap(10))).Height(insetHeight)).Gap(10);
        Node side = Ui.StoreSide(Ui.Stack(
                Ui.Label(() => DragonNames.Of(picked), 24, Gold).Centered(),
                Ui.Label(() => ClassName(Info(picked)?._DragonClass), 16, Faint).Centered(),
                Ui.Each(() => picked, StageTabs),
                Ui.Picture(() => ModelStage.PreviewTexture, PictureWidth, PictureHeight).Premultiplied()
                  .OnDrag(d => ModelStage.Turn(d.x)),
                Ui.StoreButton("Start design", Choose).Disabled(() => picked == null))
            .Centered(true).Gap(8), SideWidth, Height - 32);
        Ui.Show(Name, Ui.StoreWindow(Ui.Row(left, side).Gap(Gap), width, Height).OnClose(Close),
            Edge.Center, depth: 60, layer: DevScene.Ui?.UiLayer ?? -1);
        ShowPreview();
        ModelStage.First(TypesShown().Select(t => t._Name));
    }

    public static void Close()
    {
        open = false;
        Ui.Hide(Name);
        ModelStage.StopPreview();
    }

    /// <summary>Per frame (the studio's): Esc closes it; the preview turns.</summary>
    public static void Tick()
    {
        if (!open)
            return;
        if (Ui.Root(Name) == null)
        {
            Close(); // the studio was rebuilt under it
            return;
        }
        if (Input.GetKeyDown(KeyCode.Escape) && !UICamera.inputHasFocus)
        {
            Close();
            return;
        }
        ModelStage.TickPreview();
    }

    private static SanctuaryPetTypeInfo Info(string type) => type == null ? null : SanctuaryData.FindSanctuaryPetTypeInfo(type);

    private static string ClassName(DragonClass? c)
    {
        if (c == null)
            return "";
        DragonClassInfo info = SanctuaryData.GetDragonClassInfo(c.Value);
        return info?._InfoText?.GetLocalizedString() is { Length: > 0 } text ? text : c.Value.ToString();
    }

    // ------------------------------------------------------------------ tabs and cards

    private static IEnumerable<Node> Tabs()
    {
        yield return Ui.StoreTab("All Dragons", () => SetTab(null)).Lit(() => tab == null);
        HashSet<DragonClass> present = new(SanctuaryData.pInstance._PetTypes.Select(t => t._DragonClass));
        foreach (DragonClass c in ClassOrder.Where(present.Contains))
        {
            DragonClass mine = c;
            yield return Ui.StoreTab(ClassName(c), () => SetTab(mine)).Lit(() => tab == mine);
        }
    }

    private static void SetTab(DragonClass? c)
    {
        tab = c;
        ModelStage.First(TypesShown().Select(t => t._Name));
    }

    /// <summary>The species the open tab shows: a class's in name order; All Dragons, the ones with designs first.</summary>
    private static List<SanctuaryPetTypeInfo> TypesShown()
    {
        IEnumerable<SanctuaryPetTypeInfo> all = SanctuaryData.pInstance._PetTypes
            .Where(t => DragonModel.StagesOf(t).Count > 0)
            .Where(t => tab == null || t._DragonClass == tab.Value)
            .OrderBy(t => DragonNames.Of(t._Name), StringComparer.OrdinalIgnoreCase);
        if (tab != null)
            return all.ToList();
        List<string> recent = Designs.Latest().Select(d => d.Model.Type).Distinct().ToList();
        return all.OrderBy(t => recent.IndexOf(t._Name) is var i && i >= 0 ? i : int.MaxValue).ToList();
    }

    private static IEnumerable<Node> Cards()
    {
        foreach (SanctuaryPetTypeInfo type in TypesShown())
        {
            string name = type._Name;
            DragonModel main = DragonModel.MainOf(type);
            yield return Ui.StoreCard(() => ModelStage.Portrait(main), DragonNames.Of(name), () => Pick(name))
                .Lit(() => picked == name);
        }
    }

    private static void Pick(string type)
    {
        if (picked == type)
            return;
        picked = type;
        List<RaisedPetStage> stages = DragonModel.StagesOf(Info(type));
        // The stage picked before, if this one has it; else its Broad Wing (or its only model).
        if (!stages.Contains(stage))
            stage = stages.Contains(RaisedPetStage.ADULT) ? RaisedPetStage.ADULT : stages.FirstOrDefault();
        ShowPreview();
    }

    private static IEnumerable<Node> StageTabs()
    {
        List<RaisedPetStage> stages = DragonModel.StagesOf(Info(picked));
        yield return Ui.Row(stages.Select(s => (Node)Ui.StoreTab(DragonModel.StageName(s), () =>
        {
            stage = s;
            ShowPreview();
        }).Lit(() => stage == s).FontSize(18)).ToArray()).Gap(6);
    }

    private static void ShowPreview()
    {
        if (picked == null)
            return;
        float pixelsPerUnit = Screen.height / 768f;
        ModelStage.Preview(new DragonModel(picked, stage), Mathf.RoundToInt(PictureWidth * pixelsPerUnit), Mathf.RoundToInt(PictureHeight * pixelsPerUnit));
    }

    /// <summary>Start design: a new design for the picked model, open in the studio.</summary>
    private static void Choose()
    {
        if (picked == null)
            return;
        Design d = Designs.Create(new DragonModel(picked, stage));
        Close();
        DesignBrowser.Close();
        DevScene.Open(d);
    }
}
