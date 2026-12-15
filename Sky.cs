using System;
using System.Collections;
using System.Threading;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// The studio's sky (the user, 2026-12-14: "make the scene behind have sky"): blue, paler to the horizon, soft clouds,
/// a glow where the key light's sun is. Drawn here (nothing of the game's) into the six faces of the game's
/// "Skybox/6 Sided" (the only sky shader the build has), once a session, on a background thread: the plain background
/// stays until it's ready. The distance fog is the horizon's colour, so the grass meets the sky without an edge.
/// </summary>
internal static class Sky
{
    public static readonly Color Horizon = new(0.80f, 0.86f, 0.92f);
    private static readonly Color Zenith = new(0.32f, 0.52f, 0.84f), Below = new(0.62f, 0.68f, 0.66f);
    private const int Size = 512;
    private static readonly string[] Faces = { "_FrontTex", "_BackTex", "_LeftTex", "_RightTex", "_UpTex", "_DownTex" };

    private static Material material;
    private static Thread drawing; // not a Task: the game has a class of its own by that name
    private static volatile Color32[][] drawn;
    private static volatile Exception failed;

    /// <summary>Puts the sky behind <paramref name="cam"/> once it's drawn (<paramref name="sun"/>: towards the sun).</summary>
    public static IEnumerator Put(Camera cam, Vector3 sun)
    {
        if (material == null)
        {
            if (drawing == null)
            {
                Vector3 towards = sun.normalized;
                drawing = new Thread(() =>
                {
                    try
                    {
                        drawn = Draw(towards);
                    }
                    catch (Exception e)
                    {
                        failed = e;
                    }
                }) { IsBackground = true, Name = "Dragon Studio sky" };
                drawing.Start();
            }
            while (drawn == null && failed == null)
                yield return null;
            if (failed != null)
            {
                Plugin.Log.LogError("sky: " + failed.Message);
                yield break;
            }
            Shader shader = Shader.Find("Skybox/6 Sided");
            if (shader == null)
                yield break;
            material = new Material(shader) { name = "Studio sky", hideFlags = HideFlags.DontSave };
            Color32[][] faces = drawn;
            for (int f = 0; f < 6; f++)
            {
                Texture2D t = new(Size, Size, TextureFormat.RGBA32, false)
                {
                    name = "Sky " + Faces[f], wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave,
                };
                t.SetPixels32(faces[f]);
                t.Apply(false, true);
                material.SetTexture(Faces[f], t);
            }
        }
        if (cam == null)
            yield break;
        cam.clearFlags = CameraClearFlags.Skybox;
        (cam.GetComponent<Skybox>() ?? cam.gameObject.AddComponent<Skybox>()).material = material;
    }

    /// <summary>The six faces, each as seen from inside (Unity's: Front +Z, Back -Z, Left +X, Right -X, Up +Y, Down -Y).</summary>
    private static Color32[][] Draw(Vector3 sun)
    {
        var faces = new Color32[6][];
        for (int f = 0; f < 6; f++)
        {
            var px = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float u = (x + 0.5f) / Size * 2 - 1, v = (y + 0.5f) / Size * 2 - 1;
                    Vector3 dir = f switch
                    {
                        0 => new Vector3(u, v, 1),
                        1 => new Vector3(-u, v, -1),
                        2 => new Vector3(1, v, -u),
                        3 => new Vector3(-1, v, u),
                        4 => new Vector3(u, 1, -v),
                        _ => new Vector3(u, -1, v),
                    };
                    px[y * Size + x] = Colour(dir.normalized, sun);
                }
            faces[f] = px;
        }
        return faces;
    }

    private static Color Colour(Vector3 dir, Vector3 sun)
    {
        float e = dir.y;
        Color c = e >= 0 ? Color.Lerp(Horizon, Zenith, Mathf.Pow(e, 0.5f)) : Color.Lerp(Horizon, Below, Mathf.Pow(-e, 0.35f));
        if (e > 0.005f) // clouds: on a plane above, thinning towards the horizon
        {
            float k = 1.4f / (e + 0.08f), x = dir.x * k, z = dir.z * k;
            float cover = SmoothStep(0.48f, 0.78f, Fbm(x, z)) * SmoothStep(0.005f, 0.22f, e);
            Color cloud = Color.Lerp(new Color(0.84f, 0.86f, 0.9f), Color.white, Fbm(x * 2.3f + 17, z * 2.3f + 5));
            c = Color.Lerp(c, cloud, cover * 0.92f);
        }
        float s = Mathf.Max(0, Vector3.Dot(dir, sun));
        c += new Color(1f, 0.95f, 0.82f) * (Mathf.Pow(s, 600) * 0.7f + Mathf.Pow(s, 10) * 0.1f);
        return c;
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3 - 2 * t);
    }

    private static float Fbm(float x, float y)
    {
        float sum = 0, amp = 0.5f, norm = 0;
        for (int o = 0; o < 5; o++)
        {
            sum += Noise(x, y) * amp;
            norm += amp;
            x = x * 2.03f + 11.7f;
            y = y * 2.03f + 3.1f;
            amp *= 0.5f;
        }
        return sum / norm;
    }

    private static float Noise(float x, float y)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(ix, iy), b = Hash(ix + 1, iy), c = Hash(ix, iy + 1), d = Hash(ix + 1, iy + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0xffffff) / 16777215f;
        }
    }
}
