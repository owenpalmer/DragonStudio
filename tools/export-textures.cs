// DragonStudio texture export, for the running dev scene (sod restart dragon-studio):
//   sod eval < tools/export-textures.cs && sod eval 'TexExport.Run()'
// Writes PNGs to client-mods/DragonStudio/extracted/ (gitignored: they are the game's assets):
//   nadder-body-detailtex / -colormask / -bumpmap (raw, as the GPU holds them), nadder-eye-maintex,
//   nadder-body-ingame (the shader's colours with this dragon's three colours, flat in UV space, no lighting),
//   nadder-body-uv-layout (the same at 2048 with the triangles drawn), nadder-eye-ingame,
//   nadder-body-normal (the DXT5nm normal map decoded to an ordinary tangent-space normal map).
public static class TexExport {
    public static string Dir = @"Z:\mnt\shared\SoDOff\client-mods\DragonStudio\extracted";
    public static Material Lines;

    static string Write(RenderTexture rt, string name) {
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var t = new Texture2D(rt.width, rt.height, TextureFormat.ARGB32, false);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); t.Apply();
        RenderTexture.active = prev;
        System.IO.Directory.CreateDirectory(Dir);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(Dir, name + ".png"), ImageConversion.EncodeToPNG(t));
        UnityEngine.Object.Destroy(t);
        return name + ".png " + rt.width + "x" + rt.height;
    }

    public static string Raw(Texture tex, string name) {
        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(tex, rt);
        string r = Write(rt, name);
        RenderTexture.ReleaseTemporary(rt);
        return r;
    }

    public static SkinnedMeshRenderer Body() {
        SkinnedMeshRenderer body = null;
        foreach (var s in GameObject.Find("DragonStudio/Dragon").GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (s.sharedMesh != null && (body == null || s.sharedMesh.vertexCount > body.sharedMesh.vertexCount)) body = s;
        return body;
    }

    // The mesh laid out flat by its UVs (both windings, so mirrored islands show), one submesh, rendered with the
    // game's own material under flat white ambient light and no lights: the colours the shader makes, nothing else.
    public static string Flat(int submesh, int size, string name, bool wire) {
        var body = Body(); Mesh src = body.sharedMesh; Material mat = body.sharedMaterials[submesh];
        Vector2[] uv = src.uv; var v = new Vector3[uv.Length]; var n = new Vector3[uv.Length]; var tg = new Vector4[uv.Length];
        for (int i = 0; i < uv.Length; i++) { v[i] = new Vector3(uv[i].x, uv[i].y, 0); n[i] = new Vector3(0, 0, -1); tg[i] = new Vector4(1, 0, 0, 1); }
        int[] tri = src.GetTriangles(submesh); var both = new int[tri.Length * 2];
        for (int i = 0; i < tri.Length; i += 3) { both[i] = tri[i]; both[i + 1] = tri[i + 1]; both[i + 2] = tri[i + 2]; both[tri.Length + i] = tri[i]; both[tri.Length + i + 1] = tri[i + 2]; both[tri.Length + i + 2] = tri[i + 1]; }
        var m = new Mesh(); m.vertices = v; m.uv = uv; if (src.uv2 != null && src.uv2.Length == uv.Length) m.uv2 = src.uv2; m.normals = n; m.tangents = tg; m.triangles = both;
        var at = new Vector3(5000, 5000, 5000);
        var go = new GameObject("UVBake"); go.layer = 31; go.transform.position = at;
        go.AddComponent<MeshFilter>().sharedMesh = m; var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = mat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
        var camGo = new GameObject("UVBakeCam"); var cam = camGo.AddComponent<Camera>(); cam.enabled = false;
        cam.orthographic = true; cam.orthographicSize = 0.5f; cam.aspect = 1; cam.nearClipPlane = 0.01f; cam.farClipPlane = 10;
        cam.transform.position = at + new Vector3(0.5f, 0.5f, -1); cam.transform.rotation = Quaternion.identity;
        cam.cullingMask = 1 << 31; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0, 0, 0, 0);
        var rt = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32); cam.targetTexture = rt;
        var lights = UnityEngine.Object.FindObjectsOfType<Light>(); var masks = new int[lights.Length];
        for (int i = 0; i < lights.Length; i++) { masks[i] = lights[i].cullingMask; lights[i].cullingMask &= ~(1 << 31); }
        var mode = RenderSettings.ambientMode; var probe = RenderSettings.ambientProbe; var amb = RenderSettings.ambientLight;
        var sh = new UnityEngine.Rendering.SphericalHarmonicsL2(); sh.AddAmbientLight(Color.white);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat; RenderSettings.ambientLight = Color.white; RenderSettings.ambientProbe = sh;
        string result;
        try {
            cam.Render();
            if (wire) {
                if (Lines == null) Lines = new Material(Shader.Find("Hidden/Internal-Colored"));
                var prev = RenderTexture.active; RenderTexture.active = rt;
                GL.PushMatrix(); GL.LoadPixelMatrix(0, 1, 0, 1); Lines.SetPass(0); GL.Begin(GL.LINES); GL.Color(new Color(1, 1, 1, 0.9f));
                for (int i = 0; i < tri.Length; i += 3)
                    for (int e = 0; e < 3; e++) { Vector2 a = uv[tri[i + e]], b = uv[tri[i + (e + 1) % 3]]; GL.Vertex3(a.x, a.y, 0); GL.Vertex3(b.x, b.y, 0); }
                GL.End(); GL.PopMatrix(); RenderTexture.active = prev;
            }
            result = Write(rt, name) + " (" + mat.name + ", " + tri.Length / 3 + " triangles)";
        } finally {
            for (int i = 0; i < lights.Length; i++) lights[i].cullingMask = masks[i];
            RenderSettings.ambientMode = mode; RenderSettings.ambientProbe = probe; RenderSettings.ambientLight = amb;
            cam.targetTexture = null; RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.Destroy(camGo); UnityEngine.Object.Destroy(go); UnityEngine.Object.Destroy(m);
        }
        return result;
    }

    public static string All() {
        var body = Body(); var sb = new System.Text.StringBuilder();
        var mats = body.sharedMaterials;
        for (int s = 0; s < mats.Length; s++) {
            var mat = mats[s]; sb.Append("submesh " + s + ": " + mat.name + " / " + mat.shader.name + "\n");
            foreach (string p in new[] { "_MainTex", "_DetailTex", "_ColorMask", "_BumpMap" })
                if (mat.HasProperty(p) && mat.GetTexture(p) is Texture t) sb.Append("  " + Raw(t, "nadder-" + (s == 0 ? "eye" : "body") + "-" + p.TrimStart('_').ToLower()) + "\n");
        }
        return sb.ToString();
    }

    public static string DecodeNormal() {
        var src = new Texture2D(2, 2); ImageConversion.LoadImage(src, System.IO.File.ReadAllBytes(System.IO.Path.Combine(Dir, "nadder-body-bumpmap.png")));
        Color[] p = src.GetPixels(); var o = new Color[p.Length];
        for (int i = 0; i < p.Length; i++) {
            float x = p[i].a * 2 - 1, y = p[i].g * 2 - 1, z = Mathf.Sqrt(Mathf.Max(0, 1 - x * x - y * y));
            o[i] = new Color(x * 0.5f + 0.5f, y * 0.5f + 0.5f, z * 0.5f + 0.5f, 1);
        }
        var t = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false); t.SetPixels(o); t.Apply();
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(Dir, "nadder-body-normal.png"), ImageConversion.EncodeToPNG(t));
        UnityEngine.Object.Destroy(src); UnityEngine.Object.Destroy(t);
        return "nadder-body-normal.png";
    }

    // Everything: the raw maps, the shader's colours flat in UV space, the UV layout, the normal map decoded.
    public static string Run() {
        return All() + Flat(1, 1024, "nadder-body-ingame", false) + "\n" + Flat(1, 2048, "nadder-body-uv-layout", true) + "\n" +
               Flat(0, 512, "nadder-eye-ingame", false) + "\n" + DecodeNormal();
    }
}
