using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SoDMods.DragonStudio;

/// <summary>
/// A dragon model the studio opens: a species (the game's pet type, "DeadlyNadder") at a growth stage with a model of
/// its own: Baby, Broad Wing (adult) or Titan Wing. Child and Short Wing aren't models of their own: the game shows
/// the Broad Wing's model smaller (86 of the 91 species), and the few whose data names another model name another
/// species' by mistake (Scuttleclaw's child is a Tide Glider, Moldruffle's a Shockjaw). Everything the studio saves is
/// per model, under <see cref="Key"/>.
/// </summary>
internal readonly struct DragonModel : IEquatable<DragonModel>
{
    public readonly string Type;
    public readonly RaisedPetStage Stage;

    public DragonModel(string type, RaisedPetStage stage)
    {
        Type = type;
        Stage = stage;
    }

    /// <summary>The studio's first dragon, and where it starts when nothing else was opened.</summary>
    public static readonly DragonModel Default = new("DeadlyNadder", RaisedPetStage.ADULT);

    /// <summary>The stages that have models, in growth order; the first a species has of these is its own model
    /// (a Night Fury's baby is its adult's model: it has only a Broad Wing).</summary>
    private static readonly RaisedPetStage[] ModelStages = { RaisedPetStage.ADULT, RaisedPetStage.BABY, RaisedPetStage.TITAN };

    /// <summary>The files' name: the species alone for the Broad Wing (the studio's files from before it knew other
    /// models keep working), "Nightmare-Baby" or "Nightmare-Titan" for the others.</summary>
    public string Key => Stage == RaisedPetStage.ADULT ? Type : Type + "-" + StageWord(Stage);

    private static string StageWord(RaisedPetStage s) => s switch
    {
        RaisedPetStage.BABY => "Baby",
        RaisedPetStage.CHILD => "Child",
        RaisedPetStage.TEEN => "Teen",
        RaisedPetStage.TITAN => "Titan",
        _ => s.ToString(),
    };

    /// <summary>What the game calls a stage.</summary>
    public static string StageName(RaisedPetStage s) => s switch
    {
        RaisedPetStage.BABY => "Baby",
        RaisedPetStage.CHILD => "Child",
        RaisedPetStage.TEEN => "Short Wing",
        RaisedPetStage.ADULT => "Broad Wing",
        RaisedPetStage.TITAN => "Titan Wing",
        _ => s.ToString(),
    };

    /// <summary>The species' data (null until the game's pet types are loaded, or for a species it doesn't have).</summary>
    public SanctuaryPetTypeInfo Info => SanctuaryData.pInstance != null ? SanctuaryData.FindSanctuaryPetTypeInfo(Type) : null;

    /// <summary>The model's resource ("RS_SHARED/DWDeadlyNadderDO.unity3d/PfDWDeadlyNadder").</summary>
    public string Prefab => PrefabOf(Info, Stage);

    /// <summary>The bundle the species' models are in ("RS_SHARED/DWDeadlyNadderDO.unity3d"): one per species.</summary>
    public string Bundle => BundleOf(Prefab);

    public string Name => DragonNames.Of(Type);
    public string Title => $"{Name} ({StageName(Stage)})";

    public static string PrefabOf(SanctuaryPetTypeInfo type, RaisedPetStage stage)
    {
        int age = RaisedPetData.GetAgeIndex(stage);
        if (type?._AgeData == null || age >= type._AgeData.Length)
            return null;
        SantuayPetResourceInfo[] res = type._AgeData[age]._PetResList;
        return res != null && res.Length > 0 && !string.IsNullOrEmpty(res[0]._Prefab) ? res[0]._Prefab : null;
    }

    public static string BundleOf(string prefab)
    {
        if (string.IsNullOrEmpty(prefab))
            return null;
        int cut = prefab.LastIndexOf('/');
        return cut > 0 ? prefab.Substring(0, cut) : null;
    }

    /// <summary>The stages of this species that have a model of their own, in growth order.</summary>
    public static List<RaisedPetStage> StagesOf(SanctuaryPetTypeInfo type)
    {
        List<RaisedPetStage> stages = new();
        HashSet<string> seen = new();
        foreach (RaisedPetStage s in ModelStages)
            if (PrefabOf(type, s) is { } prefab && seen.Add(prefab))
                stages.Add(s);
        stages.Sort();
        return stages;
    }

    /// <summary>The species' main model: its Broad Wing, or its first if it has none.</summary>
    public static DragonModel MainOf(SanctuaryPetTypeInfo type)
    {
        List<RaisedPetStage> stages = StagesOf(type);
        return new DragonModel(type._Name, stages.Contains(RaisedPetStage.ADULT) || stages.Count == 0 ? RaisedPetStage.ADULT : stages[0]);
    }

    /// <summary>The model a dragon in the game shows; null when its stage shows another's (a Short Wing shows the Broad
    /// Wing's model, smaller: the studio doesn't open those yet).</summary>
    public static DragonModel? Of(RaisedPetData dragon)
    {
        if (dragon == null || SanctuaryData.pInstance == null)
            return null;
        SanctuaryPetTypeInfo type = SanctuaryData.FindSanctuaryPetTypeInfo(dragon.PetTypeID);
        if (type == null || !StagesOf(type).Contains(dragon.pStage))
            return null;
        return new DragonModel(type._Name, dragon.pStage);
    }

    /// <summary>"DeadlyNadder ADULT" (what <see cref="RecentModels"/> writes) back to a model.</summary>
    public static bool TryParse(string text, out DragonModel model)
    {
        model = default;
        string[] parts = (text ?? "").Trim().Split(' ');
        if (parts.Length != 2 || parts[0].Length == 0 || !Enum.IsDefined(typeof(RaisedPetStage), parts[1]))
            return false;
        model = new DragonModel(parts[0], (RaisedPetStage)Enum.Parse(typeof(RaisedPetStage), parts[1]));
        return true;
    }

    public override string ToString() => Type + " " + Stage;
    public bool Equals(DragonModel other) => Type == other.Type && Stage == other.Stage;
    public override bool Equals(object obj) => obj is DragonModel m && Equals(m);
    public override int GetHashCode() => (Type?.GetHashCode() ?? 0) * 31 + (int)Stage;
    public static bool operator ==(DragonModel a, DragonModel b) => a.Equals(b);
    public static bool operator !=(DragonModel a, DragonModel b) => !a.Equals(b);
}

/// <summary>What the studio calls each species: the game's name, with what tells them apart where two share one
/// (the three Night Lights: "Night Light (Black Blue)"; "Hobgobbler (Special)").</summary>
internal static class DragonNames
{
    private static Dictionary<string, string> names;

    public static string Of(string type)
    {
        if (names == null && SanctuaryData.pInstance?._PetTypes is { Length: > 0 } types)
            names = Build(types);
        return names != null && names.TryGetValue(type, out string n) ? n : Spaced(type);
    }

    private static Dictionary<string, string> Build(SanctuaryPetTypeInfo[] types)
    {
        Dictionary<string, string> game = types.ToDictionary(t => t._Name, t => t._NameText?.GetLocalizedString() is { Length: > 0 } n ? n : Spaced(t._Name));
        Dictionary<string, string> result = new();
        foreach (var group in game.GroupBy(p => p.Value))
        foreach (var pair in group)
        {
            if (group.Count() == 1)
            {
                result[pair.Key] = pair.Value;
                continue;
            }
            // What the species' own name has beyond the shared one: "NightlightBlackBlue" past "Night Light".
            string squashed = pair.Value.Replace(" ", "");
            string extra = pair.Key.StartsWith(squashed, StringComparison.OrdinalIgnoreCase) ? pair.Key.Substring(squashed.Length) : pair.Key;
            result[pair.Key] = extra.Length > 0 ? $"{pair.Value} ({Spaced(extra)})" : pair.Value;
        }
        return result;
    }

    /// <summary>"DeadlyNadder" → "Deadly Nadder".</summary>
    public static string Spaced(string type)
    {
        StringBuilder sb = new();
        for (int i = 0; i < (type ?? "").Length; i++)
        {
            if (i > 0 && char.IsUpper(type[i]) && !char.IsUpper(type[i - 1]))
                sb.Append(' ');
            sb.Append(type[i]);
        }
        return sb.ToString();
    }
}

/// <summary>The models opened in the studio, the latest first (<c>BepInEx/config/DragonStudio/recent.txt</c>): the
/// studio opens the latest again, and the browser lists their species first.</summary>
internal static class RecentModels
{
    private const int Keep = 30;

    private static string FilePath => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), "recent.txt");

    public static List<DragonModel> All()
    {
        List<DragonModel> list = new();
        try
        {
            if (File.Exists(FilePath))
                foreach (string line in File.ReadAllLines(FilePath))
                    if (DragonModel.TryParse(line, out DragonModel m) && !list.Contains(m))
                        list.Add(m);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning("recent dragons: " + e.Message);
        }
        return list;
    }

    /// <summary>The latest one opened, or the Broad Wing Nadder.</summary>
    public static DragonModel Latest => All() is { Count: > 0 } list ? list[0] : DragonModel.Default;

    public static void Opened(DragonModel model)
    {
        List<DragonModel> list = All();
        list.Remove(model);
        list.Insert(0, model);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllLines(FilePath, list.Take(Keep).Select(m => m.ToString()).ToArray());
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning("recent dragons: " + e.Message);
        }
    }
}
