using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SoDMods.DragonStudio;

/// <summary>
/// One of the player's designs: a name, the dragon model it's for, and its shape, parts and paint, in a folder of its
/// own (<c>BepInEx/config/DragonStudio/designs/&lt;Id&gt;/</c>: <c>design.json</c>, <c>shape.json</c>,
/// <c>parts.json</c>, <c>paint.json</c>, <c>picture.png</c>). The part shapes made with New part and the controls
/// stay per model (<c>&lt;Model&gt;.part-shapes.json</c>, <c>controls/</c>): every design of a model shares them.
/// </summary>
internal sealed class Design
{
    public string Id;   // its folder's name: when it was made ("2026-12-13_19-30-12")
    public string Name;
    public DragonModel Model;

    public string Folder => Path.Combine(Designs.Root, Id);
    public string InfoFile => Path.Combine(Folder, "design.json");
    public string ShapeFile => Path.Combine(Folder, "shape.json");
    public string PartsFile => Path.Combine(Folder, "parts.json");
    public string PaintFile => Path.Combine(Folder, "paint.json");
    public string PictureFile => Path.Combine(Folder, "picture.png");
    public string DecalsFile => Path.Combine(Folder, "decals.json"); // written by the painter's Decals

    /// <summary>When its shape, parts or paint last changed (none yet: when it was made).</summary>
    public DateTime Edited
    {
        get
        {
            DateTime latest = DateTime.MinValue;
            foreach (string f in new[] { ShapeFile, PartsFile, PaintFile, DecalsFile })
                if (File.Exists(f) && File.GetLastWriteTime(f) > latest)
                    latest = File.GetLastWriteTime(f);
            if (latest != DateTime.MinValue)
                return latest;
            foreach (string f in new[] { InfoFile })
                if (File.Exists(f) && File.GetLastWriteTime(f) > latest)
                    latest = File.GetLastWriteTime(f);
            return latest;
        }
    }

    /// <summary>"today, 14:02", "yesterday", "3 days ago", "12 Nov".</summary>
    public string EditedText
    {
        get
        {
            DateTime when = Edited;
            int days = (DateTime.Today - when.Date).Days;
            return days <= 0 ? "today, " + when.ToString("HH:mm", CultureInfo.InvariantCulture)
                : days == 1 ? "yesterday"
                : days < 7 ? days + " days ago"
                : when.ToString("d MMM", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Some dragon wears it (its own pick, or, from before picks were per dragon, its model's).</summary>
    public bool Worn => Designs.IsWorn(this);
}

/// <summary>The designs (<see cref="Design"/>), which one each dragon wears in the game, and the one opened last
/// (<c>last.txt</c>). <c>worn.txt</c>: a line per dragon picked in its Designs tab, "pet &lt;RaisedPetID&gt; &lt;id&gt;"
/// ("none": as the game made it); and, from before designs were worn per dragon (the user, 2026-12-16: per dragon, not
/// per species), a line per model, "DeadlyNadder ADULT &lt;id&gt;", which every dragon of that model without a pick of
/// its own still wears (so nobody's dragon changed when this came in). The files from before designs
/// (<c>&lt;Model&gt;.json</c>, <c>.parts.json</c>, <c>.paint.json</c>) become a design each, worn, the first time.</summary>
internal static class Designs
{
    public static string Config => Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio");
    public static string Root => Path.Combine(Config, "designs");
    private static string WornPath => Path.Combine(Config, "worn.txt");
    private static string LastPath => Path.Combine(Config, "last.txt");
    private static string DeletedRoot => Path.Combine(Config, "deleted");

    private static List<Design> all;
    private static Dictionary<string, string> worn; // model ("DeadlyNadder ADULT") -> design id: from before picks per dragon
    private static Dictionary<int, string> petWorn; // RaisedPetID -> design id, or None
    private const string None = "none";

    /// <summary>Changes whenever a design is made, renamed, deleted or worn (what the designs window follows).</summary>
    public static int Version { get; private set; }

    public static IReadOnlyList<Design> All
    {
        get
        {
            if (all == null)
                Read();
            return all;
        }
    }

    /// <summary>Newest edit first.</summary>
    public static List<Design> Latest() => All.OrderByDescending(d => d.Edited).ToList();

    public static Design Find(string id) => All.FirstOrDefault(d => d.Id == id);

    /// <summary>The one opened last, or the last edited (null: none yet).</summary>
    public static Design LastOpened
    {
        get
        {
            string id = File.Exists(LastPath) ? File.ReadAllText(LastPath).Trim() : null;
            return Find(id) ?? Latest().FirstOrDefault();
        }
    }

    public static void Opened(Design d) => Write(LastPath, d.Id);

    /// <summary>The design this dragon wears in the game (null: it looks as the game made it): its own pick, else its
    /// model's from before picks were per dragon. Only one for the model it is now (grown up: as the game made it).</summary>
    public static Design WornFor(RaisedPetData dragon)
    {
        if (all == null)
            Read();
        if (dragon == null || DragonModel.Of(dragon) is not { } model)
            return null;
        Design d = petWorn.TryGetValue(dragon.RaisedPetID, out string id)
            ? id == None ? null : Find(id)
            : worn.TryGetValue(model.ToString(), out string old) ? Find(old) : null;
        return d != null && d.Model.Equals(model) ? d : null;
    }

    /// <summary>This dragon wears this design from now on (null: as the game made it).</summary>
    public static void SetWorn(RaisedPetData dragon, Design d)
    {
        if (all == null)
            Read();
        petWorn[dragon.RaisedPetID] = d?.Id ?? None;
        WriteWorn();
        Version++;
    }

    public static bool IsWorn(Design d)
    {
        if (all == null)
            Read();
        return petWorn.ContainsValue(d.Id) || worn.ContainsValue(d.Id);
    }

    private static void WriteWorn() =>
        Write(WornPath, string.Join("\n", worn.Select(kv => kv.Key + " " + kv.Value)
            .Concat(petWorn.Select(kv => "pet " + kv.Key + " " + kv.Value)).ToArray()) + "\n");

    /// <summary>A new, empty design for this model ("My Monstrous Nightmare", "My Baby Gronckle 2").</summary>
    public static Design Create(DragonModel model, string name = null)
    {
        Design d = new() { Id = NewId(), Name = UniqueName(name ?? DefaultName(model)), Model = model };
        Directory.CreateDirectory(d.Folder);
        WriteInfo(d);
        all.Add(d);
        Version++;
        return d;
    }

    public static string DefaultName(DragonModel model) => "My " + model.Stage switch
    {
        RaisedPetStage.BABY => "Baby ",
        RaisedPetStage.TITAN => "Titan ",
        _ => "",
    } + model.Name;

    /// <summary>A copy, files and all ("Spiky Blue copy").</summary>
    public static Design Duplicate(Design from)
    {
        Design d = new() { Id = NewId(), Name = UniqueName(from.Name + " copy"), Model = from.Model };
        Directory.CreateDirectory(d.Folder);
        foreach (string f in Directory.GetFiles(from.Folder))
            if (Path.GetFileName(f) != "design.json")
                File.Copy(f, Path.Combine(d.Folder, Path.GetFileName(f)));
        WriteInfo(d);
        all.Add(d);
        Version++;
        return d;
    }

    public static void Rename(Design d, string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name == d.Name)
            return;
        d.Name = UniqueName(name, d);
        WriteInfo(d);
        Version++;
    }

    /// <summary>Gone from the designs: its folder goes to <c>deleted/</c> (not used, kept in case), and the dragons that
    /// wore it look as the game made them.</summary>
    public static void Delete(Design d)
    {
        if (d.Worn)
        {
            foreach (int pet in petWorn.Where(kv => kv.Value == d.Id).Select(kv => kv.Key).ToList())
                petWorn[pet] = None;
            foreach (string model in worn.Where(kv => kv.Value == d.Id).Select(kv => kv.Key).ToList())
                worn.Remove(model);
            WriteWorn();
        }
        Directory.CreateDirectory(DeletedRoot);
        string to = Path.Combine(DeletedRoot, d.Id);
        for (int i = 2; Directory.Exists(to); i++)
            to = Path.Combine(DeletedRoot, d.Id + "_" + i);
        Directory.Move(d.Folder, to);
        all.Remove(d);
        Version++;
    }

    public static string UniqueName(string name, Design except = null)
    {
        string n = name;
        for (int i = 2; All.Any(d => d != except && string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase)); i++)
            n = name + " " + i;
        return n;
    }

    // ------------------------------------------------------------------ files

    private static void Read()
    {
        all = new List<Design>();
        worn = new Dictionary<string, string>();
        petWorn = new Dictionary<int, string>();
        try
        {
            if (!Directory.Exists(Root))
                Migrate();
            foreach (string folder in Directory.GetDirectories(Root))
                if (ReadInfo(Path.GetFileName(folder)) is { } d)
                    all.Add(d);
            if (File.Exists(WornPath))
                foreach (string line in File.ReadAllLines(WornPath))
                {
                    string[] w = line.Trim().Split(' ');
                    if (w.Length != 3)
                        continue;
                    if (w[0] == "pet")
                    {
                        if (int.TryParse(w[1], out int pet) && (w[2] == None || all.Any(d => d.Id == w[2])))
                            petWorn[pet] = w[2];
                    }
                    else if (all.Any(d => d.Id == w[2]))
                        worn[w[0] + " " + w[1]] = w[2];
                }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("designs: " + e);
        }
    }

    private static Design ReadInfo(string id)
    {
        string file = Path.Combine(Path.Combine(Root, id), "design.json");
        if (!File.Exists(file))
            return null;
        string text = File.ReadAllText(file);
        string name = Field(text, "name"), species = Field(text, "species"), stage = Field(text, "stage");
        if (species == null || !DragonModel.TryParse(species + " " + (stage ?? "ADULT"), out DragonModel model))
            return null;
        return new Design { Id = id, Name = string.IsNullOrEmpty(name) ? DefaultName(model) : name, Model = model };
    }

    private static string Field(string json, string name)
    {
        Match m = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
    }

    private static void WriteInfo(Design d)
    {
        StringBuilder sb = new();
        sb.Append("{\n  \"name\": \"").Append(Escape(d.Name)).Append("\",\n");
        sb.Append("  \"species\": \"").Append(Escape(d.Model.Type)).Append("\",\n");
        sb.Append("  \"stage\": \"").Append(d.Model.Stage).Append("\"\n}\n");
        Write(d.InfoFile, sb.ToString());
    }

    private static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    /// <summary>When it's made, to the second ("2026-12-13_19-30-12": no ':' on NTFS); "_2" on if that's taken.</summary>
    private static string NewId()
    {
        string id = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        string n = id;
        for (int i = 2; Directory.Exists(Path.Combine(Root, n)); i++)
            n = id + "_" + i;
        return n;
    }

    /// <summary>The files from before designs, one set per model (<c>DeadlyNadder.json</c>, <c>.parts.json</c>,
    /// <c>.paint.json</c>; "Humbanger-Titan.json" for a Titan Wing), moved into a design each, worn.</summary>
    private static void Migrate()
    {
        Directory.CreateDirectory(Root);
        var found = new Dictionary<string, Dictionary<string, string>>(); // model key -> (file in the design -> old file)
        foreach (string file in Directory.GetFiles(Config, "*.json"))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".part-shapes.json"))
                continue;
            (string key, string to) = name.EndsWith(".parts.json") ? (name.Substring(0, name.Length - 11), "parts.json")
                : name.EndsWith(".paint.json") ? (name.Substring(0, name.Length - 11), "paint.json")
                : (name.Substring(0, name.Length - 5), "shape.json");
            if (key.Contains('.'))
                continue;
            if (!found.TryGetValue(key, out var files))
                found[key] = files = new Dictionary<string, string>();
            files[to] = file;
        }
        foreach (var kv in found)
        {
            if (!DragonModel.TryParseKey(kv.Key, out DragonModel model))
                continue;
            Design d = new() { Id = NewId(), Name = DefaultName(model), Model = model };
            Directory.CreateDirectory(d.Folder);
            foreach (var f in kv.Value)
                File.Move(f.Value, Path.Combine(d.Folder, f.Key));
            WriteInfo(d);
            worn[model.ToString()] = d.Id;
            Plugin.Log.LogInfo($"designs: {kv.Key}'s files are now the design \"{d.Name}\" ({d.Id}), worn");
        }
        if (worn.Count > 0)
            Write(WornPath, string.Join("\n", worn.Select(kv => kv.Key + " " + kv.Value).ToArray()) + "\n");
        // The studio's list of models opened (before designs): the latest one that has a design now is opened first.
        string recent = Path.Combine(Config, "recent.txt");
        if (File.Exists(recent))
        {
            foreach (string line in File.ReadAllLines(recent))
                if (worn.TryGetValue(line.Trim(), out string id))
                {
                    Write(LastPath, id);
                    break;
                }
            File.Delete(recent);
        }
    }
}
