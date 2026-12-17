using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BepInEx.Bootstrap;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The development scene: an empty Unity scene ("DragonStudio") with lights, a ground plane, an orbiting camera and
/// one dragon: <see cref="Design"/>'s model (the design opened last; My Designs opens others), built the
/// way the store's 3D preview builds one (KAUIStoreChoose3D.CreatePet: a stand-in RaisedPetData, the model's prefab and
/// an animation set from the asset server, SanctuaryPet.Init).
/// Everything lives under the root object "DragonStudio"; the dragon is "DragonStudio/Dragon" once it animates.
/// Per-frame work runs in the plugin's LateUpdate hook (<see cref="Hooks"/>): hot-reloaded builds can't add
/// MonoBehaviours. Loading runs as a coroutine on the plugin component.
/// </summary>
internal static class DevScene
{
    public const string SceneName = "DragonStudio", RootName = "DragonStudio";
    private const string AnimSet = "Full"; // RS_SHARED/DW<Species>Anim<Set>: Basic (store), Player (your pet), Full

    private static Design design;

    /// <summary>The design the studio edits: the one opened last, at first (<see cref="Designs.LastOpened"/>; none
    /// yet: a new one for the Broad Wing Nadder). Null until the dragon loads.</summary>
    public static Design Design => design;

    /// <summary>Its dragon model.</summary>
    public static DragonModel Model => design?.Model ?? DragonModel.Default;

    /// <summary>The name the model's own files go under (part shapes, controls: <see cref="DragonModel.Key"/>).</summary>
    public static string Species => Model.Key;

    /// <summary>The plugin instance BepInEx loaded (the first build), which runs our coroutines.</summary>
    internal static MonoBehaviour Host => Chainloader.PluginInfos[Plugin.Guid].Instance;

    public static bool IsOpen => SceneManager.GetSceneByName(SceneName).IsValid();

    public static SanctuaryPet Pet { get; private set; }
    public static BoneEditor Editor { get; private set; }
    public static StudioUi Ui { get; private set; }
    public static Painter Painter { get; private set; }
    internal static Parts Parts { get; private set; }
    internal static PartMaker Maker { get; private set; }
    private static Transform prefab; // the dragon's, at rest (bone parts are cut from it)
    private static Camera camera;
    internal static Camera StudioCamera => camera;
    private static Transform ground;
    private static bool closeRequested;

    /// <summary>Where the stage stands: the world's origin in the dev boot, far below the level over the game.</summary>
    private static Vector3 Origin => GameSession.Active ? GameSession.Origin : Vector3.zero;

    /// <summary>Replaces the startup scene with the dev scene. Called once, by the dev boot.</summary>
    public static void Open()
    {
        Scene startup = SceneManager.GetActiveScene();
        Scene scene = SceneManager.GetSceneByName(SceneName);
        if (!scene.IsValid())
            scene = SceneManager.CreateScene(SceneName);
        SceneManager.SetActiveScene(scene);
        // The game would replace the startup scene the same way (LoadLevel -> LoadScene("Transition"), single mode);
        // its managers are DontDestroyOnLoad and stay.
        if (startup != scene && startup.isLoaded)
            SceneManager.UnloadSceneAsync(startup);
        AvAvatar.SetActive(inActive: false);
        Build();
    }

    /// <summary>Opens the studio from the running game (<see cref="GameSession"/> unloads the level once this scene is
    /// the active one), on the design that dragon's model wears (none: a new one, worn: it's that dragon you came to
    /// design).</summary>
    public static void OpenOverGame(RaisedPetData dragon)
    {
        if (DragonModel.Of(dragon) is { } shown)
        {
            design = Designs.WornFor(shown);
            if (design == null)
            {
                design = Designs.Create(shown);
                Designs.SetWorn(design, true);
            }
        }
        Scene scene = SceneManager.GetSceneByName(SceneName);
        if (!scene.IsValid())
            scene = SceneManager.CreateScene(SceneName);
        Build();
    }

    /// <summary>Back to the game: everything the studio made goes. Its scene, the only one left, goes when the game
    /// loads the level again (single mode; Unity won't unload the last scene itself).</summary>
    public static void CloseOverGame() => Teardown();

    /// <summary>The parts again, from the files (a part was made or changed in Add new part).</summary>
    public static void ReloadParts()
    {
        if (Pet == null)
            return;
        Parts?.Dispose();
        Parts = new Parts(Pet, Species, prefab, design.PartsFile, Editor);
    }

    /// <summary>Another design in the studio (My Designs' Edit, a new one): the scene is built again around it.</summary>
    public static void Open(Design next)
    {
        design = next;
        Build();
    }

    /// <summary>A moment after the dragon loads (the design on it): its picture, for My Designs.</summary>
    private static IEnumerator PictureSoon()
    {
        for (int i = 0; i < 15; i++)
            yield return null;
        TakePicture();
    }

    /// <summary>The design's picture (My Designs' cards), from the studio's dragon as it is now.</summary>
    public static void TakePicture()
    {
        if (Pet == null || design == null || !System.IO.Directory.Exists(design.Folder))
            return;
        try
        {
            ModelStage.Photograph(Pet.gameObject, design);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning("design picture: " + e.Message);
        }
    }

    /// <summary>The Back to game button: closes at the start of the next frame (not inside the sidebar's own click).</summary>
    public static void RequestClose() => closeRequested = true;

    /// <summary>(Re)builds the scene's contents: the boot, and every hot reload.</summary>
    public static string Build()
    {
        Teardown();
        Scene scene = SceneManager.GetSceneByName(SceneName);
        SceneManager.SetActiveScene(scene);
        closeRequested = false;
        GameObject root = new(RootName);
        root.transform.position = Origin;
        pivot = Origin + new Vector3(0, 1.5f, 0);
        floorLow = false;
        floorAlpha = floorAlphaShown = 1;
        floorLooks.Clear();
        texturePress = false;
        pressedDecal = lastDecal = null;
        camera = BuildStage(root.transform);
        // The game draws its own cursor (UICursorManager, a UI widget) and hides the system one; its cursor manager
        // lives in the startup and game scenes, not here, so show the system cursor.
        Cursor.visible = true;
        if (GameSession.Active)
            GameSession.KeepGameHidden();
        else
            Lighten(); // the dev boot only: the game's own session needs its physics and frame rate
        Hooks.Set(Tick, null, OnPostRender); // labels and help: the sidebar (NGUI)
        Host.StartCoroutine(LoadDragon(root.transform));
        Host.StartCoroutine(Backdrop.Build(ground)); // grass and the game's paved circle (taken once, then kept)
        Ui = new StudioUi();
        Host.StartCoroutine(Ui.Load()); // its objects are a root of this scene too
        return "dev scene built";
    }

    /// <summary>Less work per second, for a slow, hot laptop (measured on one: an Iris Xe, under Wine):
    /// <list type="bullet">
    /// <item>No physics steps. Nothing here falls or collides, but each 20 ms step cost 3 to 8 ms (Wine's thread
    /// synchronisation is slow), and a long frame makes Unity run more steps to catch up, which makes it longer: frames
    /// of 50 to 70 ms. Raycasts (NGUI finds the widget under the mouse with them) still see colliders where they are
    /// now, with the transforms synced before each query.</item>
    /// <item>30 frames a second. At 60 the laptop ran at 90+ °C and its firmware dropped every core to 200 MHz for
    /// 3 to 4 s about every 12 s (the whole desktop crawls then); at 30 the game takes 68% of a core instead of 112%
    /// and that stopped.</item>
    /// </list>
    /// The dev boot replaces the game's session, so nothing needs these back.</summary>
    private static void Lighten()
    {
        Physics.autoSimulation = false;
        Physics.autoSyncTransforms = true;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 30;
    }

    /// <summary>Stops our coroutines and hooks and destroys what the previous build made.</summary>
    public static void Teardown()
    {
        TakePicture(); // the design as it's left
        Host.StopAllCoroutines();
        Hooks.Clear();
        Scene scene = SceneManager.GetSceneByName(SceneName);
        if (!scene.IsValid())
            return;
        foreach (GameObject go in scene.GetRootGameObjects())
            Object.Destroy(go);
        SoDMods.SodUi.Ui.Hide(StudioUi.BarName); // their roots were in the scene too
        SoDMods.SodUi.Ui.Hide(StudioUi.LeftName);
        SoDMods.SodUi.Ui.Hide(StudioUi.RightName);
        SoDMods.SodUi.Ui.Hide(StudioUi.DecalsName);
        DragonBrowser.Close();
        DesignBrowser.Close();
        ShareWindow.Close();
        Pet = null;
        Editor?.Dispose();
        Editor = null;
        Painter?.Dispose();
        Painter = null;
        Maker?.Dispose();
        Maker = null;
        Parts?.Dispose();
        Parts = null;
        Ui = null;
    }

    // ------------------------------------------------------------------ per frame

    private static string lastError;

    /// <summary>LateUpdate: after the animation, before skinning. The editor poses the bones, then the camera moves.</summary>
    private static void Tick()
    {
        try
        {
            if (closeRequested)
            {
                closeRequested = false;
                GameSession.Close();
                return;
            }
            if (camera == null)
                return;
            if (GameSession.Active)
            {
                GameSession.KeepGameHidden();
                Cursor.visible = true; // the game's cursor (a UI widget) is hidden with its windows
            }
            bool helpWasOpen = Ui?.HelpOpen ?? false; // Esc that closes it does nothing else
            bool choosing = DragonBrowser.IsOpen;     // so does the dragon browser's, and My Designs'
            bool browsing = choosing || DesignBrowser.IsOpen || ShareWindow.IsOpen;
            Ui?.Tick();
            DragonBrowser.Tick();
            DesignBrowser.Tick(escape: !choosing);
            ShareWindow.Tick();
            browsing |= DragonBrowser.IsOpen || DesignBrowser.IsOpen || ShareWindow.IsOpen;
            bool uiHasMouse = Ui != null && Ui.HasMouse || browsing;
            bool shape = Ui == null || Ui.Mode == StudioMode.Shape;
            bool typing = UICamera.inputHasFocus || helpWasOpen || (Ui?.HelpOpen ?? false) || browsing; // a control's name, the help, the browser
            if (Maker != null)
            {
                if (Maker.Busy && !shape)
                    Maker.End(); // another mode: the new part is dropped
                Maker.MouseBlocked = uiHasMouse;
                Maker.KeysBlocked = typing;
            }
            bool making = Maker?.Busy ?? false;
            // Shape mode: bones, controls and parts on the dragon at once, one of them selected. What's under the mouse:
            // a drag in progress, then the selection's handles, then a part, then a bone or control.
            bool texture = Ui != null && Ui.Mode == StudioMode.Paint;
            if (Parts != null)
            {
                Parts.Active = shape && !making;
                Parts.Painting = texture; // a click picks a part to colour
                Parts.OverUi = Ui != null && Ui.Covers(Input.mousePosition);
                Parts.KeysBlocked = typing;
            }
            if (Editor != null)
            {
                Editor.Active = shape && !(Maker?.Fitting ?? false);
                Editor.ShowBones = Ui != null && Ui.ShowBones;
                Editor.HoldStill = texture; // Shape and Texture: still; Animations: playing
                Editor.Quiet = making;
                Editor.MouseBlocked = uiHasMouse || making || (Parts?.OwnsLeftButton ?? false);
                Editor.ObjectsBlocked = Parts?.HasMouse ?? false; // last frame's: parts are picked after the editor poses
                Editor.KeysBlocked = typing || making;
            }
            Editor?.Tick(camera);
            if (Parts != null) // the editor's handles (this frame's) win over parts; inside a control, only its bones
            {
                bool inside = Editor != null && Editor.Active && (Editor.IsInside || Editor.Making); // or making a control
                Parts.MouseBlocked = uiHasMouse || (Editor != null && Editor.Active && Editor.OwnsMouse) || inside;
                Parts.Greyed = inside ? Editor.Greyed : null;
                if (inside && Parts.HasSelection)
                    Parts.Deselect();
            }
            Parts?.Tick(camera); // on the dragon as the editor posed it
            Maker?.Tick(camera, Parts);
            // A part under the mouse is in front of the skin: it, not a decal under it.
            Painter?.Decals?.Tick(camera, active: texture, mouseBlocked: uiHasMouse || (Parts?.HasMouse ?? false), keysBlocked: typing);
            if (texture)
                PickForTexture(uiHasMouse);
            Painter?.Tick();
            PlaceGround();
            GifRecorder.Tick();
            bool keys = !typing;
            if (keys && shape && !making && Input.GetKeyDown(KeyCode.M)) // the selected part's mirroring, or the bones'
            {
                if (Parts is { HasSelection: true })
                    Parts.SetMirroring(!Parts.SelectedMirroring);
                else if (Editor != null)
                    Editor.Mirror = !Editor.Mirror;
            }
            if (keys && shape && !making && !SoDMods.SodUi.Ui.PopupOpen && Input.GetKeyDown(KeyCode.Escape)) // up a level: the part, out of a control (an open dropdown takes Esc)
            {
                if (Parts is { HasSelection: true })
                    Parts.Deselect();
                else
                    Editor?.Back();
            }
            if (keys && Input.GetKeyDown(KeyCode.F))
                FrameSelected();
            if (keys && Input.GetKeyDown(KeyCode.Space))
                Play(Pet, ClipIndex + 1);
            if (keys && Input.GetKeyDown(KeyCode.Backspace))
                Play(Pet, ClipIndex - 1);
            UpdateCamera(mouse: !uiHasMouse,
                wheelZooms: (Editor == null || !Editor.Active || !Editor.OwnsWheel) && !(Parts?.OwnsWheel ?? false),
                keys: keys && !making);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void OnPostRender(Camera rendering)
    {
        try
        {
            if (rendering == camera)
            {
                Editor?.Draw(camera);
                Maker?.Draw(camera);
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>Logs an exception from the per-frame code once (not every frame).</summary>
    private static void Report(Exception e)
    {
        string text = e.ToString();
        if (text == lastError)
            return;
        lastError = text;
        Plugin.Log.LogError("dev scene: " + text);
    }

    // ------------------------------------------------------------------ the floor, and the floor in flight

    private const float FlyDrop = 4;         // metres the floor goes down while the dragon flies
    private const float FloorFadeSeconds = 0.35f;
    private static bool floorLow;            // where the floor is: down, for flight
    private static float floorAlpha = 1, floorAlphaShown = 1;
    private static readonly Dictionary<Material, (Shader Shader, int Queue)> floorLooks = new();

    /// <summary>The feet stay on the ground: it moves to meet them. In a flight animation (Preview) the floor fades out,
    /// goes <see cref="FlyDrop"/> down and fades back in, so the dragon flies over it (the user, 2026-12-14); back on
    /// the ground, the same the other way.</summary>
    private static void PlaceGround()
    {
        if (ground == null)
            return;
        bool flying = Ui != null && Ui.Mode == StudioMode.Play && StudioUi.Category(Clip) == "Flight";
        float step = Time.unscaledDeltaTime / FloorFadeSeconds;
        if (flying != floorLow)
        {
            floorAlpha = Mathf.Max(0, floorAlpha - step);
            if (floorAlpha == 0)
                floorLow = flying;
        }
        else
            floorAlpha = Mathf.Min(1, floorAlpha + step);
        float y = floorLow ? (Editor?.RestShift ?? 0) - FlyDrop : Editor?.GroundShift ?? 0; // in the air: no footsteps
        ground.localPosition = new Vector3(0, y, 0);
        FadeFloor(floorAlpha);
    }

    /// <summary>The floor's materials at <paramref name="alpha"/>: see-through (the game's transparent diffuse, the
    /// slab drawn after the grass) while fading, their own shaders again when whole.</summary>
    private static void FadeFloor(float alpha)
    {
        if (alpha == floorAlphaShown)
            return;
        floorAlphaShown = alpha;
        bool whole = alpha >= 1;
        Shader see = whole ? null : FindShader("Legacy Shaders/Transparent/Diffuse", "Unlit/Transparent");
        foreach (Renderer r in ground.GetComponentsInChildren<Renderer>(true))
        {
            Material m = r.sharedMaterial;
            if (m == null)
                continue;
            if (!floorLooks.TryGetValue(m, out var look))
                floorLooks[m] = look = (m.shader, m.renderQueue);
            m.shader = whole || see == null ? look.Shader : see;
            m.renderQueue = whole ? look.Queue : 3000 + (r.name == "Backdrop platform" ? 1 : 0);
            Color c = m.color;
            c.a = alpha;
            m.color = c;
        }
    }

    // ------------------------------------------------------------------ stage

    private static Camera BuildStage(Transform root)
    {
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.55f, 0.6f, 0.7f);
        RenderSettings.ambientEquatorColor = new Color(0.45f, 0.45f, 0.45f);
        RenderSettings.ambientGroundColor = new Color(0.25f, 0.23f, 0.2f);
        // Distance fog in the sky's horizon colour: the grass fades into the sky, no edge. Squared exponential: the build
        // has no linear fog variants (the game's levels don't use it). 0.006: 0.5% at 12 m, 7% at 45, 96% at 300.
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = 0.006f;
        RenderSettings.fogColor = Sky.Horizon;

        // Cheap on a slow machine (shadows and HDR halved the frame rate, 57 → 28 fps): no shadows, one per-pixel light
        // (the key); fill and rim per vertex.
        AddLight(root, "Key light", new Vector3(50, -35, 0), new Color(1f, 0.95f, 0.88f), 1.1f);
        AddLight(root, "Fill light", new Vector3(25, 150, 0), new Color(0.7f, 0.78f, 1f), 0.45f).renderMode = LightRenderMode.ForceVertex;
        AddLight(root, "Rim light", new Vector3(15, 80, 0), Color.white, 0.3f).renderMode = LightRenderMode.ForceVertex;

        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane); // 10 x 10 m
        ground.name = "Ground";
        ground.transform.SetParent(root, false);
        ground.transform.localScale = new Vector3(6, 1, 6);
        DevScene.ground = ground.transform;
        Renderer groundRenderer = ground.GetComponent<Renderer>();
        Shader shader = FindShader("Legacy Shaders/Diffuse", "Diffuse", "Mobile/Diffuse", "Standard", "Unlit/Texture");
        if (shader != null)
            groundRenderer.material = new Material(shader);
        Material material = groundRenderer.material;
        material.color = Color.white;
        material.mainTexture = Checker();
        material.mainTextureScale = new Vector2(30, 30); // 1 m squares on the 60 m plane
        if (material.HasProperty("_Glossiness"))
            material.SetFloat("_Glossiness", 0.1f);

        GameObject cameraObject = new("Camera") { tag = "MainCamera" };
        cameraObject.transform.SetParent(root, false);
        Camera cam = cameraObject.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.19f, 0.21f, 0.25f);
        cam.fieldOfView = 35;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 500;
        cam.allowHDR = false;
        cam.allowMSAA = false;
        // Not the UI layers (the game's 2D and 3D NGUI, its loading screen, the sidebar's).
        cam.cullingMask = ~((1 << StudioUi.Layer) | (1 << ModelStage.Layer) | (1 << 29) | (1 << 30) | (1 << 31));
        if (!GameSession.Active) // over the game, its own listener (the level's camera's) keeps working
            cameraObject.AddComponent<AudioListener>();
        lastMouse = Input.mousePosition;
        PlaceCamera(cam);
        Host.StartCoroutine(Sky.Put(cam, -(Quaternion.Euler(50, -35, 0) * Vector3.forward))); // its sun: the key light's
        return cam;
    }

    private static Light AddLight(Transform root, string name, Vector3 euler, Color color, float intensity)
    {
        GameObject go = new(name);
        go.transform.SetParent(root, false);
        go.transform.rotation = Quaternion.Euler(euler);
        Light light = go.AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = color;
        light.intensity = intensity;
        light.cullingMask = ~(1 << ModelStage.Layer); // the browser's dragons have lights of their own
        return light;
    }

    internal static Shader FindShader(params string[] names) =>
        names.Select(Shader.Find).FirstOrDefault(s => s != null && s.isSupported);

    private static Texture2D Checker()
    {
        Texture2D tex = new(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
        Color a = new(0.42f, 0.44f, 0.46f), b = new(0.36f, 0.38f, 0.40f);
        tex.SetPixels(new[] { a, b, b, a });
        tex.Apply();
        return tex;
    }

    // ------------------------------------------------------------------ dragon

    private static IEnumerator LoadDragon(Transform root)
    {
        // Pet types (SanctuaryData) come from a data bundle that the hub's SanctuaryManager or the profile screen
        // would load; load it the same way when it isn't there yet. (Their code default, PfSanctuaryData, isn't on
        // the server: the scenes set the DO one.)
        if (SanctuaryData.pInstance == null)
        {
            const string bundle = "RS_DATA/PfSanctuaryDataDO.unity3d", asset = "PfSanctuaryDataDO";
            bool done = false;
            RsResourceManager.LoadAssetFromBundle(bundle, asset, (url, ev, progress, obj, data) =>
            {
                if (ev == RsResourceLoadEvent.COMPLETE)
                {
                    RsResourceManager.SetDontDestroy(bundle, inDontDestroy: true);
                    Object.Instantiate((GameObject)obj); // SanctuaryData.Awake: pInstance, DontDestroyOnLoad
                    done = true;
                }
                else if (ev == RsResourceLoadEvent.ERROR)
                {
                    Plugin.Log.LogError("dev scene: couldn't load " + bundle);
                    done = true;
                }
            }, typeof(GameObject));
            while (!done)
                yield return null;
            Timeline.Mark("pet types loaded");
        }

        if (design == null || !System.IO.Directory.Exists(design.Folder))
            design = Designs.LastOpened ?? Designs.Create(DragonModel.Default);
        Design opened = design;
        DragonModel opening = opened.Model;
        SanctuaryPetTypeInfo type = opening.Info;
        if (type == null)
        {
            Plugin.Log.LogError($"dev scene: no pet type {opening.Type}");
            yield break;
        }
        string prefab = opening.Prefab ?? "";
        RaisedPetData data = RaisedPetData.CreateCustomizedPetData(type._TypeID, opening.Stage, prefab, Gender.Male, null, noColorMap: true);
        data.pNoSave = true;
        data.Name = type._Name;

        StudioPetItemData item = new(data, AnimSet, Origin);
        item.LoadResource();
        while (item.Pet == null && !item.Failed)
            yield return null;
        if (item.Failed)
            yield break;
        SanctuaryPet pet = item.Pet;
        // SanctuaryPet.Update adds the animation set's clips once their bundles are in, then sets mPetLoadDone. Wait
        // for that, not just for clips: the prefab has two of its own (IdleSit, PhotoPose), and Present switches the
        // pet's scripts off, so clips that haven't arrived by then never do (with a cold cache that's 39 of 41).
        var loadDone = HarmonyLib.AccessTools.FieldRefAccess<SanctuaryPet, bool>("mPetLoadDone");
        float giveUp = Time.realtimeSinceStartup + 30;
        while (pet != null && !loadDone(pet) && Time.realtimeSinceStartup < giveUp)
            yield return null;
        if (pet != null && !loadDone(pet))
            Plugin.Log.LogWarning("dev scene: the animation set didn't finish loading in 30 s");
        if (pet == null)
            yield break;
        yield return null;

        Present(pet, root);
        Pet = pet;
        Editor = new BoneEditor(pet, item.m3DData._Prefab, Species, opened.ShapeFile);
        Painter = new Painter(pet, Species, opened.PaintFile);
        DevScene.prefab = item.m3DData._Prefab;
        Parts = new Parts(pet, Species, DevScene.prefab, opened.PartsFile, Editor);
        Maker = new PartMaker(pet, Species);
        Designs.Opened(opened); // the studio opens it again next time (not one that failed to load)
        Host.StartCoroutine(PictureSoon());
        Timeline.Mark("dragon animating");
        Plugin.Log.LogInfo($"dev scene: {type._Name} ({prefab}, anim set {AnimSet}, {pet.animation.GetClipCount()} clips, " +
                           $"{Editor.BoneCount} bones) ready; " + Timeline.Summary());
        Frame();
    }

    /// <summary>What the store's preview does with a fresh pet (KAUIStoreChoose3D.SetPet), then the pet's own game
    /// logic (AI, following the avatar, meters) is switched off: the dev scene only wants the model and its animation.</summary>
    private static void Present(SanctuaryPet pet, Transform root)
    {
        pet.name = "Dragon";
        pet.transform.SetParent(root, true);
        pet.transform.SetPositionAndRotation(root.position, Quaternion.identity);
        foreach (Rigidbody body in pet.GetComponentsInChildren<Rigidbody>()) // over the game, physics runs
            body.isKinematic = true;
        pet._IdleAnimName = pet._AnimNameIdle;
        foreach (AIBehavior_PrefabRef ai in pet.GetComponentsInChildren<AIBehavior_PrefabRef>())
            ai.gameObject.SetActive(false);
        if (pet.GetComponent<UnityEngine.AI.NavMeshAgent>() is { } agent)
            agent.enabled = false;
        foreach (MonoBehaviour behaviour in pet.GetComponents<MonoBehaviour>())
            behaviour.enabled = false;
        Clips = pet.animation.Cast<AnimationState>().Select(s => s.name).OrderBy(n => n).ToList();
        // The species' idle (_AnimNameIdle) is a sit for the Nadder; a designer wants to see it standing.
        idleIndex = Clips.IndexOf(StandingIdle);
        if (idleIndex < 0)
            idleIndex = Math.Max(0, Clips.IndexOf(pet._AnimNameIdle));
        Play(pet, idleIndex);
    }

    // ------------------------------------------------------------------ animation

    private const string StandingIdle = "IdleStand";
    public static List<string> Clips { get; private set; } = new();
    public static int ClipIndex { get; private set; }
    public static string Clip => ClipIndex < Clips.Count ? Clips[ClipIndex] : "";
    private static int idleIndex;

    // Every clip loops (the user, 2026-12-14: no Loop switch; a GIF is one loop of it).

    // ------------------------------------------------------------------ Texture: what's selected

    private static bool texturePress;
    private static Vector2 texturePressAt;
    private static Decal pressedDecal, lastDecal;

    /// <summary>Texture: what's selected decides what the left panel shows (the user, 2026-12-16: no Body / Parts /
    /// Decals tabs). A click picks a part (in front of the skin), else a decal, else the body; off the dragon, nothing.
    /// A decal is picked as soon as it's pressed (to drag it) or dropped on from the right. Parts pick on their own
    /// (<see cref="Parts.Painting"/>) and decals too (<see cref="Decals.Tick"/>); this keeps one of them at a time.</summary>
    private static void PickForTexture(bool mouseBlocked)
    {
        Decals decals = Painter?.Decals;
        Decal now = decals?.Selected;
        if (now != null && now != lastDecal)
            PickTexture(TexturePick.Decal);
        lastDecal = decals?.Selected;
        Vector2 mouse = Input.mousePosition;
        if (Input.GetMouseButtonDown(0) && !mouseBlocked)
        {
            texturePress = true;
            texturePressAt = mouse;
            pressedDecal = decals?.Hovered;
        }
        if (texturePress && !Input.GetMouseButton(0))
        {
            texturePress = false;
            if ((mouse - texturePressAt).magnitude < 5 * Screen.height / 600f) // a click, not a drag
                PickTexture(Parts is { HasSelection: true } ? TexturePick.Part
                    : pressedDecal != null && decals?.Selected == pressedDecal ? TexturePick.Decal
                    : decals != null && camera != null && decals.OnBody(camera.ScreenPointToRay(mouse)) ? TexturePick.Body
                    : TexturePick.None);
            pressedDecal = null;
        }
        // Gone from under it: a decal removed, a part deleted.
        if (Ui.TexPick == TexturePick.Decal && decals?.Selected == null || Ui.TexPick == TexturePick.Part && Parts is not { HasSelection: true })
            PickTexture(TexturePick.None);
    }

    private static void PickTexture(TexturePick pick)
    {
        if (pick != TexturePick.Part && Parts is { HasSelection: true })
            Parts.Deselect();
        Decals decals = Painter?.Decals;
        if (pick != TexturePick.Decal)
            decals?.Deselect();
        lastDecal = decals?.Selected;
        Ui?.PickTexture(pick);
    }

    public static void Play(SanctuaryPet pet, int index)
    {
        if (pet == null || Clips.Count == 0 || GifRecorder.Busy && pet == Pet) // not halfway through a GIF
            return;
        ClipIndex = (index % Clips.Count + Clips.Count) % Clips.Count;
        AnimationState state = pet.animation[Clip];
        state.wrapMode = WrapMode.Loop;
        state.time = 0; // from the start, also when it's already playing
        // StopAll: SanctuaryPet.ApplyAnimation puts the flight clips on layer 1, which a plain cross-fade leaves playing.
        pet.animation.CrossFade(Clip, 0.2f, PlayMode.StopAll);
        Plugin.Log.LogInfo($"dev scene: playing {Clip} ({ClipIndex + 1}/{Clips.Count})");
    }

    // ------------------------------------------------------------------ camera

    private static Vector3 pivot = new(0, 1.5f, 0);
    private static float yaw = 215, pitch = 12, distance = 14;
    private static Vector3 lastMouse;

    /// <summary>Aims the camera at the dragon: the bounds of its skeleton in the current pose (a skinned mesh's own
    /// bounds are fixed and sized for every animation, 14 m for the Nadder).</summary>
    private static void Frame()
    {
        if (Maker?.FrameBounds is { } making)
        {
            FrameOn(making);
            return;
        }
        if (Pet == null || camera == null)
            return;
        Transform[] bones = Pet.GetComponentsInChildren<SkinnedMeshRenderer>()
            .Where(r => r.enabled && r.gameObject.activeInHierarchy)
            .SelectMany(r => r.bones).Where(b => b != null).ToArray();
        if (bones.Length == 0)
            return;
        Bounds b = new(bones[0].position, Vector3.zero);
        foreach (Transform bone in bones)
            b.Encapsulate(bone.position);
        Fit(b.center, Mathf.Max(b.extents.magnitude, 0.5f) * 1.1f);
    }

    /// <summary>F: the selected part, bone or control, with a little of the dragon round it; nothing selected (or
    /// making a part): the whole dragon, as before.</summary>
    private static void FrameSelected()
    {
        Bounds? selected = Maker?.FrameBounds != null ? null
            : Parts?.SelectedBounds ?? (Editor is { Active: true } ? Editor.SelectedBounds : null);
        if (selected is { } b && camera != null)
            Fit(b.center, Mathf.Max(b.extents.magnitude * 1.6f, 0.35f));
        else
            Frame();
    }

    // The view: what the UI leaves free of the screen, in pixels (between the panels, below the top bar).
    private static float ViewLeft => Ui?.ViewLeft ?? 0;
    private static float ViewRight => Ui?.ViewRight ?? Screen.width;
    private static float ViewTop => Ui?.ViewTop ?? Screen.height;

    /// <summary>The view's share of the screen's width and height.</summary>
    private static float FreeShare => Screen.width <= 0 ? 1 : Mathf.Clamp((ViewRight - ViewLeft) / Screen.width, 0.2f, 1);
    private static float FreeHeight => Screen.height <= 0 ? 1 : Mathf.Clamp(ViewTop / Screen.height, 0.5f, 1);

    /// <summary>Aims at a point, close enough that a ball of this radius round it just fits the view: the height and
    /// width the UI leaves free (the camera's centre is there: <see cref="PlaceCamera"/>).</summary>
    private static void Fit(Vector3 centre, float radius)
    {
        pivot = centre;
        float half = camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
        float up = Mathf.Atan(Mathf.Tan(half) * FreeHeight);
        float across = Mathf.Atan(Mathf.Tan(half) * camera.aspect * FreeShare);
        distance = Mathf.Clamp(radius / Mathf.Sin(Mathf.Min(up, across)), 0.3f, 80);
    }

    /// <summary>Aims the camera at these bounds; none: at the dragon.</summary>
    public static void FrameOn(Bounds? bounds)
    {
        if (bounds is not { } b || camera == null)
        {
            Frame();
            return;
        }
        Fit(b.center, Mathf.Max(b.extents.magnitude, 0.5f) * 1.05f);
    }

    /// <summary>Right drag orbits; Shift + right drag, a middle drag or W A S D pan; the wheel zooms. The left button is
    /// the editors' alone (it used to orbit too, off the dragon: the user wanted it only for selecting and handles).</summary>
    private static void UpdateCamera(bool mouse, bool wheelZooms, bool keys)
    {
        Vector3 at = Input.mousePosition, delta = at - lastMouse;
        lastMouse = at;
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool right = mouse && Input.GetMouseButton(1);
        if (right && !shift)
        {
            yaw += delta.x * 0.3f;
            pitch = Mathf.Clamp(pitch - delta.y * 0.3f, -15, 85);
        }
        if (mouse && Input.GetMouseButton(2) || right && shift)
        {
            float speed = distance * 0.0016f;
            pivot -= (camera.transform.right * delta.x + camera.transform.up * delta.y) * speed;
        }
        if (keys) // across and up the view, about the dragon's width a second at the usual distance
        {
            float x = (Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0);
            float y = (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0);
            if (x != 0 || y != 0)
                pivot += (camera.transform.right * x + camera.transform.up * y) * (distance * 0.6f * Time.unscaledDeltaTime);
        }
        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0 && mouse && wheelZooms)
            distance = Mathf.Clamp(distance * Mathf.Pow(0.88f, wheel), 1, 80);
        PlaceCamera(camera);
    }

    /// <summary>The camera on its orbit round the pivot, and the pivot drawn in the middle of the view between the
    /// panels and below the top bar, not the screen's: the picture is shifted (an off-centre projection), so it stays
    /// there as you turn and zoom. Picking and gizmos go through the same camera, so they follow.</summary>
    private static void PlaceCamera(Camera cam)
    {
        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0);
        cam.transform.SetPositionAndRotation(pivot - rotation * Vector3.forward * distance, rotation);
        cam.ResetProjectionMatrix();
        if (Screen.width <= 0 || Screen.height <= 0)
            return;
        // The view's middle, in -1..1 across and up the screen.
        float x = (ViewLeft + ViewRight) / Screen.width - 1, y = ViewTop / Screen.height - 1;
        if (x != 0 || y != 0)
        {
            Matrix4x4 m = cam.projectionMatrix;
            m[0, 2] = -x;
            m[1, 2] = -y;
            cam.projectionMatrix = m;
        }
    }

    // ------------------------------------------------------------------ timing

    /// <summary>Boot milestones, in seconds since Unity started and since the process started.</summary>
    internal static class Timeline
    {
        private static readonly List<string> marks = new();

        public static void Mark(string what)
        {
            string sinceProcess = "";
            try
            {
                sinceProcess = $", {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds:0.0}s since the process started";
            }
            catch
            {
                // not every runtime reports the start time
            }
            marks.Add($"{what} at {Time.realtimeSinceStartup:0.0}s{sinceProcess}");
        }

        public static string Summary() => string.Join("; ", marks.ToArray());
    }
}

/// <summary>
/// SanctuaryPetItemData (what SanctuaryManager.CreatePet uses) without SanctuaryManager: its OnAllDownloaded needs
/// SanctuaryManager.pInstance, which only exists in game levels. Same steps otherwise: instantiate the prefab, hand
/// it the animation bundles, SanctuaryPet.Init.
/// </summary>
internal sealed class StudioPetItemData : SanctuaryPetItemData
{
    public SanctuaryPet Pet;
    public bool Failed;

    public StudioPetItemData(RaisedPetData data, string animSet, Vector3 at)
        : base(UserInfo.pInstance?.UserID ?? "", data, at, Quaternion.identity, null, animSet, applyCustomSkin: false)
    {
    }

    public override void OnAllDownloaded()
    {
        try
        {
            if (m3DData?._Prefab == null)
            {
                Plugin.Log.LogError($"dev scene: no prefab in {m3DData?._ResBundleName}");
                Failed = true;
                return;
            }
            GameObject go = Object.Instantiate(m3DData._Prefab.gameObject, mPos, mRot);
            SanctuaryPet pet = go.GetComponent<SanctuaryPet>();
            if (pet == null)
            {
                Plugin.Log.LogError($"dev scene: {go.name} has no SanctuaryPet");
                Failed = true;
                return;
            }
            pet._MessageObject = null;
            pet._AnimBundles = mAnimBundles;
            mPetData.pTexture = mTexture as Texture2D;
            mPetData.pTextureBMP = null;
            pet.Init(mPetData, noHat: true);
            Pet = pet;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("dev scene: creating the dragon failed: " + e);
            Failed = true;
        }
    }
}
