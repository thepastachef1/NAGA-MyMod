using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    // Draws the game's own scorebug values (score, clock, down & distance, ball spot, quarter, timeouts, possession)
    // onto a Daktronics-style board image and puts that image on the big video screens, live.
    // Files live in Mods/ScoreboardLive: layout.txt, plate.png, glyphs.png (all reload within ~2 seconds).
    [BepInPlugin("hazen.mymod.scoreboardlive", "Scoreboard Live", "0.1.0")]
    public class ScoreboardLive : BaseUnityPlugin
    {
        class Field
        {
            public int h;
            public int[] xs;
            public int[] ys;
        }

        struct State
        {
            public string clock, home, away, qtr, dd, yard;
            public int toh, toa;
            public bool posh, posa;

            public string Key()
            {
                return clock + "|" + home + "|" + away + "|" + qtr + "|" + dd + "|" + yard + "|" + toh + "|" + toa + "|" + posh + "|" + posa;
            }
        }

        // ---- settings read from layout.txt
        string dir;
        string layoutPath;
        int W = 2048, H = 1024;
        string plateName = "plate.png", glyphName = "glyphs.png";
        string order = "0123456789GL-<>";
        int cellW = 176, cellH = 272, bodyW = 144, bodyH = 240;
        string[] screenPats = new string[] { "PlasmaTron_Video_Screen" };
        bool applyMaterial;
        bool debugPat;
        bool applyQuad;
        bool hideOrig;
        string[] onlyStadiums = new string[0], skipStadiums = new string[0];
        static bool InList(string[] l, string name) { if (name == null) return false; for (int i = 0; i < l.Length; i++) { string t = l[i].Trim(); if (t.Length > 0 && name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return true; } return false; }
        float quadOffset = 0.05f;
        readonly Dictionary<int, GameObject> quads = new Dictionary<int, GameObject>();
        Shader quadShader;
        string quadShaderName = "";
        string quadMat = "shader";
        string lastQuadSig = "";
        float nextState;
        int stateCount;
        bool shadersLogged;
        bool hasUv;
        Vector2 uvScale = new Vector2(1f, 1f), uvOffset = new Vector2(0f, 0f);
        List<string> fNames = new List<string>();
        List<float> fVals = new List<float>();
        List<string> flipX = new List<string>();
        List<string> flipY = new List<string>();
        bool hasLed;
        Color32 led = new Color32(255, 176, 0, 255);
        float pollInt = 0.2f;
        Dictionary<string, Field> fields = new Dictionary<string, Field>(StringComparer.OrdinalIgnoreCase);
        bool hasTest;
        State test;

        // ---- pixels
        Color32[] plate;
        Color32[] sheet;
        int sheetW, sheetH;
        Color32[] buf;
        Color32[] tmp;
        Texture2D tex;
        Dictionary<int, Texture2D> variants = new Dictionary<int, Texture2D>();

        // ---- screens
        List<Renderer> screens = new List<Renderer>();
        // screens found by MATERIAL name (screenmats): only the sub-mesh with that material is painted, so the frame and body of the same mesh stay untouched
        string[] matPats = new string[0];
        Dictionary<int, bool[]> matMask = new Dictionary<int, bool[]>();
        readonly List<Material> tmpMats = new List<Material>();
        bool MatHit(string mn)
        {
            if (string.IsNullOrEmpty(mn)) return false;
            for (int i = 0; i < matPats.Length; i++) { string p = matPats[i].Trim(); if (p.Length > 0 && mn.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return true; }
            return false;
        }
        List<int> screenKey = new List<int>();
        MaterialPropertyBlock mpb;

        // ---- scorebug
        Type scType;
        Component scComp;
        Dictionary<string, FieldInfo> fis = new Dictionary<string, FieldInfo>();
        bool loggedFound;

        // ---- timing / change tracking
        bool loaded;
        string stamps = "";
        string lastKey;
        float nextAssets = 5f, nextPoll = 8f, nextFind;
        readonly Pacer screenPacer = new Pacer(15f, 0f);
        int logCount;
        int lastScreenCount = -1;

        void Awake()
        {
            try
            {
                dir = Path.Combine(Path.Combine(Paths.GameRootPath, "Mods"), "ScoreboardLive");
                Directory.CreateDirectory(dir);
                layoutPath = Path.Combine(dir, "layout.txt");
                mpb = new MaterialPropertyBlock();
                Logger.LogInfo("Scoreboard Live awake. Folder: " + dir);
            }
            catch (Exception ex)
            {
                Logger.LogError("Scoreboard Live setup failed: " + ex);
            }
        }

        void Update()
        {
            if (dir == null) return;
            float now = Time.realtimeSinceStartup;
            try
            {
                if (now >= nextAssets)
                {
                    nextAssets = now + 2f;
                    CheckAssets();
                }
                if (!loaded) return;

                // finding the video screens scans the whole scene, so it only runs shortly after a stadium loads and then every 15 s
                if (SceneGate.AnyLoaded("Stadium") && screenPacer.Due())
                {
                    RefreshScreens();
                }

                if (now >= nextPoll)
                {
                    nextPoll = now + pollInt;
                    State s = hasTest ? test : ReadLive();
                    string key = s.Key();
                    // redrawing the 2048x1024 board costs about 50 ms, so it is skipped while no screen is on camera and done the moment one is
                    if (key != lastKey && AnyScreenVisible())
                    {
                        lastKey = key;
                        Compose(s);
                        if (logCount < 30)
                        {
                            logCount++;
                            Logger.LogInfo("SBLIVE " + key);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogError("Scoreboard Live failed: " + ex);
                nextPoll = now + 5f;
            }
        }

        bool AnyScreenVisible()
        {
            if (hasTest && lastKey == null) return true;
            if (screens.Count == 0) return false;
            for (int i = 0; i < screens.Count; i++)
            {
                Renderer r = screens[i];
                if (r == null) continue;
                if (applyQuad && !matMask.ContainsKey(r.GetHashCode()))
                {
                    GameObject g;
                    if (!quads.TryGetValue(r.GetHashCode(), out g) || g == null) return true;   // quad not built yet, draw once
                    MeshRenderer qm = g.GetComponent<MeshRenderer>();
                    if (qm == null || qm.isVisible) return true;
                }
                else if (r.isVisible) return true;
            }
            return false;
        }

        // runs after other scripts, so it wins over anything that resets the screens
        void LateUpdate()
        {
            if (!loaded || tex == null || screens.Count == 0) return;
            try
            {
                for (int i = 0; i < screens.Count; i++)
                {
                    Renderer r = screens[i];
                    if (r == null) continue;
                    Texture2D t = GetVariant(screenKey[i]);
                    if (t == null) continue;
                    bool[] mmask;
                    if (matMask.TryGetValue(r.GetHashCode(), out mmask) && mmask != null)
                    {
                        // found by material: paint only the sub-mesh(es) with that material, per material slot
                        for (int mi = 0; mi < mmask.Length; mi++)
                        {
                            if (!mmask[mi]) continue;
                            r.GetPropertyBlock(mpb, mi);
                            mpb.SetTexture("_MainTex", t); mpb.SetTexture("_BaseMap", t);
                            mpb.SetColor("_BaseColor", Color.white); mpb.SetColor("_Color", Color.white);
                            r.SetPropertyBlock(mpb, mi);
                        }
                        continue;
                    }

                    if (applyQuad)
                    {
                        GameObject qg = EnsureQuad(r);
                        if (qg != null)
                        {
                            if (r.enabled == hideOrig) r.enabled = !hideOrig;
                            MeshRenderer qr = qg.GetComponent<MeshRenderer>();
                            if (qr != null && qr.sharedMaterial != null) qr.sharedMaterial.mainTexture = t;
                        }
                    }
                    else if (applyMaterial)
                    {
                        Material[] ms = GetMats(r);
                        for (int mi = 0; mi < ms.Length; mi++)
                        {
                            Material m = ms[mi];
                            if (m == null) continue;
                            if (!dumped.Contains(r.GetHashCode() * 8 + mi)) { dumped.Add(r.GetHashCode() * 8 + mi); DumpMat(r, m, mi); }
                            m.SetTexture("_MainTex", t);
                            if (hasUv) { m.SetTextureScale("_MainTex", uvScale); m.SetTextureOffset("_MainTex", uvOffset); }
                            for (int fi = 0; fi < fNames.Count; fi++) if (m.HasProperty(fNames[fi])) m.SetFloat(fNames[fi], fVals[fi]);
                        }
                        // some loaders keep their own per-renderer override, which beats the material, so set that too
                        r.GetPropertyBlock(mpb);
                        if (!mpbLogged.Contains(r.GetHashCode()))
                        {
                            mpbLogged.Add(r.GetHashCode());
                            Texture pt = mpb.GetTexture("_MainTex");
                            Logger.LogInfo("SBLIVE MPB " + r.gameObject.name + " had _MainTex=" + (pt != null ? pt.name : "none") + " empty=" + mpb.isEmpty);
                        }
                        mpb.SetTexture("_MainTex", t);
                        r.SetPropertyBlock(mpb);
                    }
                    else
                    {
                        r.GetPropertyBlock(mpb);
                        mpb.SetTexture("_MainTex", t);
                        mpb.SetTexture("_BaseMap", t);
                        r.SetPropertyBlock(mpb);
                    }
                }
                if (applyQuad) LogQuadState();
            }
            catch (Exception ex)
            {
                Logger.LogError("Scoreboard Live frame failed: " + ex);
            }
        }

        // ------------------------------------------------------------------ files

        static long Stamp(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0; }
            catch (Exception) { return 0; }
        }

        void CheckAssets()
        {
            string st = Stamp(layoutPath) + "," + Stamp(Path.Combine(dir, plateName)) + "," + Stamp(Path.Combine(dir, glyphName));
            if (st == stamps) return;
            stamps = st;
            if (!File.Exists(layoutPath))
            {
                if (loaded) { loaded = false; }
                return;
            }
            loaded = LoadAll();
            lastKey = null;
            screenPacer.Poke();
        }

        static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        static float PF(string v, float def)
        {
            float f;
            return float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : def;
        }

        void ParseLayout(string[] lines)
        {
            fields.Clear();
            flipX.Clear();
            flipY.Clear();
            hasTest = false;
            hasLed = false;
            applyMaterial = false;
            debugPat = false;
            applyQuad = false;
            hideOrig = false;
            onlyStadiums = new string[0];
            skipStadiums = new string[0];
            quadOffset = 0.05f;
            quadShaderName = "";
            quadMat = "shader";
            hasUv = false;
            fNames.Clear();
            fVals.Clear();
            screenPats = new string[] { "PlasmaTron_Video_Screen" };
            matPats = new string[0];
            pollInt = 0.2f;

            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                string key = p[0].ToLowerInvariant();
                string rest = line.Substring(p[0].Length).Trim();

                if (key == "size" && p.Length >= 3) { W = ParseInt(p[1], W); H = ParseInt(p[2], H); }
                else if (key == "plate" && p.Length >= 2) plateName = rest;
                else if (key == "glyphs" && p.Length >= 2) glyphName = rest;
                else if (key == "glyph_order" && p.Length >= 2) order = p[1];
                else if (key == "glyph_cell" && p.Length >= 3) { cellW = ParseInt(p[1], cellW); cellH = ParseInt(p[2], cellH); }
                else if (key == "glyph_body" && p.Length >= 3) { bodyW = ParseInt(p[1], bodyW); bodyH = ParseInt(p[2], bodyH); }
                else if (key == "screens" && rest.Length > 0) screenPats = rest.Split('|');
                else if (key == "screenmats" && rest.Length > 0) matPats = rest.Split('|');
                else if (key == "apply" && p.Length >= 2) { applyMaterial = p[1].ToLowerInvariant() == "material"; applyQuad = p[1].ToLowerInvariant() == "quad"; }
                else if (key == "hideorig") hideOrig = true;
                else if (key == "stadiums" && rest.Length > 0) onlyStadiums = rest.Split('|');
                else if (key == "skipstadiums" && rest.Length > 0) skipStadiums = rest.Split('|');
                else if (key == "quadshader" && rest.Length > 0) quadShaderName = rest;
                else if (key == "quadmat" && p.Length >= 2) quadMat = p[1].ToLowerInvariant();
                else if (key == "quadoffset" && p.Length >= 2) quadOffset = PF(p[1], 0.05f);
                else if (key == "debugpattern") debugPat = true;
                else if (key == "uvscale" && p.Length >= 3) { hasUv = true; uvScale = new Vector2(PF(p[1], 1f), PF(p[2], 1f)); }
                else if (key == "uvoffset" && p.Length >= 3) { hasUv = true; uvOffset = new Vector2(PF(p[1], 0f), PF(p[2], 0f)); }
                else if (key == "float" && p.Length >= 3)
                {
                    float fv;
                    if (float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out fv)) { fNames.Add(p[1]); fVals.Add(fv); }
                }
                else if (key == "flipx" && rest.Length > 0) flipX.Add(rest);
                else if (key == "flipy" && rest.Length > 0) flipY.Add(rest);
                else if (key == "poll" && p.Length >= 2)
                {
                    float f;
                    if (float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out f) && f >= 0.02f) pollInt = f;
                }
                else if (key == "ledcolor" && p.Length >= 2)
                {
                    try
                    {
                        int v = Convert.ToInt32(p[1].TrimStart('#'), 16);
                        led = new Color32((byte)((v >> 16) & 255), (byte)((v >> 8) & 255), (byte)(v & 255), 255);
                        hasLed = true;
                    }
                    catch (Exception) { Logger.LogWarning("SBLIVE bad ledcolor: " + p[1]); }
                }
                else if (key == "cells" && p.Length >= 4)
                {
                    Field f = new Field();
                    f.h = ParseInt(p[2], 230);
                    int n = p.Length - 3;
                    f.xs = new int[n];
                    f.ys = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        string[] xy = p[3 + i].Split(',');
                        f.xs[i] = xy.Length > 0 ? ParseInt(xy[0], 0) : 0;
                        f.ys[i] = xy.Length > 1 ? ParseInt(xy[1], 0) : 0;
                    }
                    fields[p[1]] = f;
                }
                else if (key == "test")
                {
                    State s = new State();
                    string down = "", togo = "";
                    string pos = "";
                    for (int i = 1; i < p.Length; i++)
                    {
                        int eq = p[i].IndexOf('=');
                        if (eq <= 0) continue;
                        string k = p[i].Substring(0, eq).ToLowerInvariant();
                        string v = p[i].Substring(eq + 1);
                        if (k == "home") s.home = v;
                        else if (k == "away") s.away = v;
                        else if (k == "clock") s.clock = v;
                        else if (k == "down") down = v;
                        else if (k == "togo") togo = v;
                        else if (k == "ball") s.yard = v;
                        else if (k == "qtr") s.qtr = v;
                        else if (k == "toh") s.toh = ParseInt(v, 0);
                        else if (k == "toa") s.toa = ParseInt(v, 0);
                        else if (k == "pos") pos = v.ToLowerInvariant();
                    }
                    s.dd = down + " & " + togo;
                    s.posh = pos == "home";
                    s.posa = pos == "away";
                    test = s;
                    hasTest = true;
                }
            }
        }

        static System.Reflection.MethodInfo loadImg;

        static bool LoadPng(Texture2D t, byte[] b)
        {
            if (loadImg == null)
                loadImg = typeof(ImageConversion).GetMethod("LoadImage", new Type[] { typeof(Texture2D), typeof(byte[]) });
            if (loadImg == null) return false;
            return (bool)loadImg.Invoke(null, new object[] { t, b });
        }

        Color32[] ReadPng(string path, out int w, out int h)
        {
            w = 0; h = 0;
            if (!File.Exists(path)) { Logger.LogWarning("SBLIVE missing file " + path); return null; }
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!LoadPng(t, File.ReadAllBytes(path)))
            {
                Logger.LogWarning("SBLIVE could not read image " + path);
                UnityEngine.Object.Destroy(t);
                return null;
            }
            w = t.width; h = t.height;
            Color32[] px = t.GetPixels32();
            UnityEngine.Object.Destroy(t);
            return px;
        }

        bool LoadAll()
        {
            try
            {
                ParseLayout(File.ReadAllLines(layoutPath));

                string qsig = quadMat + "|" + quadShaderName + "|" + quadOffset.ToString(CultureInfo.InvariantCulture);
                if (qsig != lastQuadSig)
                {
                    foreach (KeyValuePair<int, GameObject> kv in quads)
                        if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
                    quads.Clear();
                    quadShader = null;
                    stateCount = 0;
                    lastQuadSig = qsig;
                }

                int pw, ph;
                Color32[] pp = ReadPng(Path.Combine(dir, plateName), out pw, out ph);
                if (pp == null) return false;
                if (pw != W || ph != H)
                {
                    Logger.LogWarning("SBLIVE plate is " + pw + "x" + ph + " but layout says " + W + "x" + H + "; using the plate size");
                    W = pw; H = ph;
                }
                plate = pp;

                int sw, sh;
                Color32[] sp = ReadPng(Path.Combine(dir, glyphName), out sw, out sh);
                if (sp == null) return false;
                sheet = sp; sheetW = sw; sheetH = sh;

                if (buf == null || buf.Length != W * H)
                {
                    buf = new Color32[W * H];
                    tmp = new Color32[W * H];
                }

                if (tex != null && (tex.width != W || tex.height != H))
                {
                    UnityEngine.Object.Destroy(tex);
                    tex = null;
                    foreach (KeyValuePair<int, Texture2D> kv in variants)
                        if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
                    variants.Clear();
                }
                if (tex == null) tex = NewTex("ScoreboardLive");

                Logger.LogInfo("SBLIVE loaded layout: " + fields.Count + " fields, board " + W + "x" + H +
                               (hasTest ? ", TEST MODE" : "") + ", apply=" + (applyQuad ? "quad" : applyMaterial ? "material" : "block"));
                return true;
            }
            catch (Exception ex)
            {
                Logger.LogError("SBLIVE load failed: " + ex);
                return false;
            }
        }

        Texture2D NewTex(string name)
        {
            Texture2D t = new Texture2D(W, H, TextureFormat.RGBA32, false);
            t.name = name;
            t.filterMode = FilterMode.Bilinear;
            t.wrapMode = TextureWrapMode.Clamp;
            return t;
        }


        GameObject EnsureQuad(Renderer r)
        {
            int id = r.GetHashCode();
            GameObject g;
            if (quads.TryGetValue(id, out g) && g != null) return g;

            LogShaders();
            bool clone = quadMat == "clone";
            if (!clone && quadShader == null)
            {
                List<string> names = new List<string>();
                if (quadShaderName.Length > 0) names.Add(quadShaderName);
                names.AddRange(new string[] { "Sprites/Default", "UI/Default", "Unlit/Texture", "Universal Render Pipeline/Unlit", "Unlit/Transparent" });
                for (int i = 0; i < names.Count && quadShader == null; i++)
                {
                    quadShader = Shader.Find(names[i]);
                    if (quadShader != null) Logger.LogInfo("SBLIVE quad shader: " + names[i]);
                }
                if (quadShader == null) { Logger.LogError("SBLIVE no usable unlit shader found for quads"); return null; }
            }

            Bounds b = r.bounds;
            Vector3 c = b.center;
            Vector3 away = new Vector3(c.x, 0f, c.z);
            if (away.magnitude < 0.01f) away = new Vector3(0f, 0f, 1f);
            away = away.normalized;
            bool alongZ = Math.Abs(away.z) >= Math.Abs(away.x);
            float width = alongZ ? b.size.x : b.size.z;
            float thick = alongZ ? b.size.z : b.size.x;
            float height = b.size.y;
            Vector3 pos = c - away * (thick * 0.5f + quadOffset);

            g = GameObject.CreatePrimitive(PrimitiveType.Quad);
            g.name = "SBLIVE_Quad_" + r.gameObject.name;
            Component col = g.GetComponent("Collider");
            if (col != null) UnityEngine.Object.Destroy(col);
            g.transform.position = pos;
            g.transform.rotation = Quaternion.LookRotation(away, Vector3.up);
            g.transform.localScale = new Vector3(width, height, 1f);
            g.layer = r.gameObject.layer;
            if (r.transform.parent != null) g.transform.SetParent(r.transform.parent, true);
            MeshRenderer mr = g.GetComponent<MeshRenderer>();
            Material mat;
            if (clone && r.sharedMaterial != null)
            {
                mat = new Material(r.sharedMaterial);
                mat.DisableKeyword("_UVMODE_ZY");
                if (mat.HasProperty("_UVMODE")) mat.SetFloat("_UVMODE", 0f);
                mat.SetTexture("_MainTex", tex);
                mat.SetTextureScale("_MainTex", new Vector2(1f, 1f));
                mat.SetTextureOffset("_MainTex", new Vector2(0f, 0f));
                Logger.LogInfo("SBLIVE quad material cloned from screen, shader=" + (mat.shader != null ? mat.shader.name : "null") + " keywords=" + string.Join(",", mat.shaderKeywords));
            }
            else
            {
                mat = new Material(quadShader);
                mat.mainTexture = tex;
            }
            mr.material = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            quads[id] = g;
            Logger.LogInfo("SBLIVE QUAD " + g.name + " pos=" + pos + " facing=" + (-away) + " size=" + width.ToString("0.##", CultureInfo.InvariantCulture) + "x" + height.ToString("0.##", CultureInfo.InvariantCulture));
            return g;
        }


        void LogShaders()
        {
            if (shadersLogged) return;
            shadersLogged = true;
            try
            {
                Shader[] all = Resources.FindObjectsOfTypeAll<Shader>();
                string[] want = new string[] { "Unlit", "Sprite", "UI/", "Particle", "Plasma", "Anzu", "Axis", "Simple Lit", "Default" };
                List<string> hit = new List<string>();
                for (int i = 0; i < all.Length; i++)
                {
                    string n = all[i] != null ? all[i].name : null;
                    if (string.IsNullOrEmpty(n)) continue;
                    for (int w = 0; w < want.Length; w++)
                        if (n.IndexOf(want[w], StringComparison.OrdinalIgnoreCase) >= 0) { hit.Add(n); break; }
                }
                hit.Sort();
                if (hit.Count > 70) hit.RemoveRange(70, hit.Count - 70);
                Logger.LogInfo("SBLIVE SHADERS total=" + all.Length + " matching: " + string.Join(" ; ", hit.ToArray()));
            }
            catch (Exception ex) { Logger.LogInfo("SBLIVE shader list failed: " + ex.Message); }
        }

        void LogQuadState()
        {
            if (stateCount >= 6 || Time.realtimeSinceStartup < nextState) return;
            nextState = Time.realtimeSinceStartup + 4f;
            stateCount++;
            try
            {
                if (stateCount == 1)
                {
                    Camera[] cams = Camera.allCameras;
                    for (int i = 0; i < cams.Length; i++)
                    {
                        Camera cm = cams[i];
                        Logger.LogInfo("SBLIVE CAM " + cm.name + " enabled=" + cm.enabled + " mask=" + cm.cullingMask + " depth=" + cm.depth + " near=" + cm.nearClipPlane + " far=" + cm.farClipPlane + " pos=" + cm.transform.position + " rt=" + (cm.targetTexture != null));
                    }
                }
                foreach (KeyValuePair<int, GameObject> kv in quads)
                {
                    GameObject g = kv.Value;
                    if (g == null) continue;
                    MeshRenderer mr = g.GetComponent<MeshRenderer>();
                    Material m = mr != null ? mr.sharedMaterial : null;
                    Texture mt = m != null ? m.mainTexture : null;
                    Logger.LogInfo("SBLIVE QUADSTATE " + g.name + " visible=" + (mr != null && mr.isVisible) + " enabled=" + (mr != null && mr.enabled) + " active=" + g.activeInHierarchy + " scene=" + g.scene.name +
                                   " layer=" + g.layer + " shader=" + (m != null && m.shader != null ? m.shader.name : "null") + " queue=" + (m != null ? m.renderQueue : -1) +
                                   " tex=" + (mt != null ? mt.name + " " + mt.width + "x" + mt.height : "none") + " pos=" + g.transform.position);
                }
            }
            catch (Exception ex) { Logger.LogInfo("SBLIVE quadstate failed: " + ex.Message); }
        }

        readonly HashSet<int> dumped = new HashSet<int>();
        readonly HashSet<int> mpbLogged = new HashSet<int>();
        readonly Dictionary<int, Material[]> matCache = new Dictionary<int, Material[]>();

        Material[] GetMats(Renderer r)
        {
            Material[] ms;
            int id = r.GetHashCode();
            if (matCache.TryGetValue(id, out ms) && ms != null && ms.Length > 0 && ms[0] != null) return ms;
            ms = r.materials;
            matCache[id] = ms;
            return ms;
        }

        void DumpMat(Renderer r, Material m, int idx)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("SBLIVE MAT " + r.gameObject.name + "[" + idx + "] shader=" + (m.shader != null ? m.shader.name : "null"));
                sb.Append(" renderer.enabled=" + r.enabled + " layer=" + r.gameObject.layer + " queue=" + m.renderQueue);
                string[] props = m.GetTexturePropertyNames();
                for (int i = 0; i < props.Length; i++)
                {
                    Texture tt = m.GetTexture(props[i]);
                    sb.Append(" | " + props[i] + "=" + (tt != null ? tt.name + " " + tt.width + "x" + tt.height : "none"));
                }
                Logger.LogInfo(sb.ToString());
                Vector2 tsc = m.GetTextureScale("_MainTex"), tof = m.GetTextureOffset("_MainTex");
                Transform tr = r.transform;
                Bounds bb = r.bounds;
                StringBuilder gb = new StringBuilder("SBLIVE GEO " + r.gameObject.name + " type=" + r.GetType().Name);
                gb.Append(" texScale=" + tsc + " texOffset=" + tof);
                gb.Append(" worldPos=" + tr.position + " euler=" + tr.eulerAngles + " lossyScale=" + tr.lossyScale);
                gb.Append(" worldBoundsCenter=" + bb.center + " worldBoundsSize=" + bb.size);
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    Mesh me = mf.sharedMesh;
                    gb.Append(" mesh=" + me.name + " verts=" + me.vertexCount + " meshBoundsCenter=" + me.bounds.center + " meshBoundsSize=" + me.bounds.size);
                    Vector2[] uvs = me.uv;
                    if (uvs != null && uvs.Length > 0)
                    {
                        float u0 = 1e9f, u1 = -1e9f, v0 = 1e9f, v1 = -1e9f;
                        for (int ui = 0; ui < uvs.Length; ui++)
                        {
                            if (uvs[ui].x < u0) u0 = uvs[ui].x; if (uvs[ui].x > u1) u1 = uvs[ui].x;
                            if (uvs[ui].y < v0) v0 = uvs[ui].y; if (uvs[ui].y > v1) v1 = uvs[ui].y;
                        }
                        gb.Append(" meshUV x[" + u0 + "," + u1 + "] y[" + v0 + "," + v1 + "]");
                    }
                    else gb.Append(" meshUV=none");
                }
                Logger.LogInfo(gb.ToString());
                StringBuilder pv = new StringBuilder("SBLIVE PROPS " + r.gameObject.name + ":");
                Shader sh = m.shader;
                int pc = sh.GetPropertyCount();
                for (int i = 0; i < pc; i++)
                {
                    string pn = sh.GetPropertyName(i);
                    var ty = sh.GetPropertyType(i);
                    if (ty == UnityEngine.Rendering.ShaderPropertyType.Color) pv.Append(" " + pn + "=" + m.GetColor(pn));
                    else if (ty == UnityEngine.Rendering.ShaderPropertyType.Vector) pv.Append(" " + pn + "=" + m.GetVector(pn));
                    else if (ty == UnityEngine.Rendering.ShaderPropertyType.Float || ty == UnityEngine.Rendering.ShaderPropertyType.Range) pv.Append(" " + pn + "=" + m.GetFloat(pn).ToString("0.###", CultureInfo.InvariantCulture));
                }
                Logger.LogInfo(pv.ToString());
                Logger.LogInfo("SBLIVE KEYWORDS " + r.gameObject.name + ": " + string.Join(",", m.shaderKeywords));
            }
            catch (Exception ex) { Logger.LogInfo("SBLIVE MAT dump failed: " + ex.Message); }
        }

        // ------------------------------------------------------------------ screens

        void RefreshScreens()
        {
            List<Renderer> ns = new List<Renderer>();
            List<int> nk = new List<int>();
            Dictionary<int, bool[]> nmask = new Dictionary<int, bool[]>();
            StringBuilder names = new StringBuilder();

            foreach (Renderer r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (r == null || !r.gameObject.activeInHierarchy || !r.gameObject.scene.IsValid()) continue;
                string n = r.gameObject.name;
                if (n.StartsWith("SBLIVE_Quad_", StringComparison.Ordinal)) continue;
                bool hit = false;
                for (int i = 0; i < screenPats.Length; i++)
                {
                    string pat = screenPats[i].Trim();
                    if (pat.Length > 0 && n.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
                }
                bool byMat = false; bool[] mask = null;
                if (!hit && matPats.Length > 0)
                {
                    tmpMats.Clear(); r.GetSharedMaterials(tmpMats);
                    for (int k = 0; k < tmpMats.Count; k++)
                        if (tmpMats[k] != null && MatHit(tmpMats[k].name)) { if (mask == null) mask = new bool[tmpMats.Count]; mask[k] = true; byMat = true; }
                    hit = byMat;
                }
                if (!hit) continue;
                string scn = r.gameObject.scene.name;
                if (onlyStadiums.Length > 0 && !InList(onlyStadiums, scn)) continue;
                if (skipStadiums.Length > 0 && InList(skipStadiums, scn)) continue;

                int key = 0;
                for (int i = 0; i < flipX.Count; i++) if (n.IndexOf(flipX[i], StringComparison.OrdinalIgnoreCase) >= 0) key |= 1;
                for (int i = 0; i < flipY.Count; i++) if (n.IndexOf(flipY[i], StringComparison.OrdinalIgnoreCase) >= 0) key |= 2;

                ns.Add(r);
                nk.Add(key);
                if (byMat) nmask[r.GetHashCode()] = mask;
                if (names.Length > 0) names.Append(", ");
                names.Append(n + "[" + scn + "]" + (byMat ? "(by material)" : ""));
                if (key != 0) names.Append("(flip " + key + ")");
            }

            screens = ns;
            screenKey = nk;
            matMask = nmask;
            // quads whose screen is gone (stadium changed) are destroyed, so nothing is left behind at the old stadium's positions
            HashSet<int> live = new HashSet<int>();
            for (int li = 0; li < ns.Count; li++) live.Add(ns[li].GetHashCode());
            List<int> dead = new List<int>();
            foreach (KeyValuePair<int, GameObject> kv in quads) if (kv.Value == null || !live.Contains(kv.Key)) dead.Add(kv.Key);
            for (int di = 0; di < dead.Count; di++)
            {
                GameObject dg; if (quads.TryGetValue(dead[di], out dg) && dg != null) UnityEngine.Object.Destroy(dg);
                quads.Remove(dead[di]);
                Logger.LogInfo("SBLIVE removed stale quad (stadium changed)");
            }
            if (ns.Count != lastScreenCount)
            {
                lastScreenCount = ns.Count;
                Logger.LogInfo("SBLIVE screens: " + ns.Count + (ns.Count > 0 ? " -> " + names : ""));
            }
        }

        Texture2D GetVariant(int key)
        {
            if (key == 0) return tex;
            Texture2D t;
            if (variants.TryGetValue(key, out t) && t != null) return t;
            t = NewTex("ScoreboardLive_flip" + key);
            variants[key] = t;
            FillVariant(key, t);
            return t;
        }

        void FillVariant(int key, Texture2D t)
        {
            bool fx = (key & 1) != 0, fy = (key & 2) != 0;
            for (int y = 0; y < H; y++)
            {
                int sy = fy ? (H - 1 - y) : y;
                int srow = sy * W, drow = y * W;
                if (!fx) Array.Copy(buf, srow, tmp, drow, W);
                else for (int x = 0; x < W; x++) tmp[drow + x] = buf[srow + (W - 1 - x)];
            }
            t.SetPixels32(tmp);
            t.Apply(false);
        }

        // ------------------------------------------------------------------ scorebug

        static Type FindType(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type t = a.GetType(name, false);
                    if (t != null) return t;
                }
                catch (Exception) { }
            }
            return null;
        }

        bool FindScore()
        {
            if (scComp != null) return true;
            float now = Time.realtimeSinceStartup;
            if (now < nextFind) return false;
            nextFind = now + 2f;

            if (scType == null) scType = FindType("ScoreclockManager");
            if (scType == null) return false;

            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(scType))
            {
                Component c = o as Component;
                if (c == null || !c.gameObject.scene.IsValid()) continue;
                scComp = c;
                fis.Clear();
                if (!loggedFound)
                {
                    loggedFound = true;
                    string[] need = new string[] { "gameClock_Txt", "homeScore_Txt", "awayScore_Txt", "quarter_Txt", "downAndDistance_Txt",
                        "yardline_Txt", "homeTimeouts_Img", "awayTimeouts_Img", "homePossessionIndicator_GO", "awayPossessionIndicator_GO" };
                    StringBuilder missing = new StringBuilder();
                    for (int i = 0; i < need.Length; i++)
                        if (Fi(need[i]) == null) missing.Append(need[i]).Append(' ');
                    Logger.LogInfo("SBLIVE scorebug found" + (missing.Length > 0 ? ", MISSING fields: " + missing : ", all fields present"));
                }
                return true;
            }
            return false;
        }

        FieldInfo Fi(string name)
        {
            FieldInfo fi;
            if (fis.TryGetValue(name, out fi)) return fi;
            fi = scType.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            fis[name] = fi;
            return fi;
        }

        string Txt(string field)
        {
            try
            {
                FieldInfo fi = Fi(field);
                if (fi == null) return "";
                object o = fi.GetValue(scComp);
                if (o == null) return "";
                PropertyInfo p = o.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
                if (p == null) return "";
                string v = p.GetValue(o, null) as string;
                return v == null ? "" : v;
            }
            catch (Exception) { return ""; }
        }

        int Count(string field)
        {
            try
            {
                FieldInfo fi = Fi(field);
                if (fi == null) return 0;
                Array a = fi.GetValue(scComp) as Array;
                if (a == null) return 0;
                int n = 0;
                foreach (object o in a)
                {
                    Behaviour b = o as Behaviour;
                    if (b != null && b.enabled) n++;
                }
                return n;
            }
            catch (Exception) { return 0; }
        }

        bool Active(string field)
        {
            try
            {
                FieldInfo fi = Fi(field);
                if (fi == null) return false;
                GameObject go = fi.GetValue(scComp) as GameObject;
                return go != null && go.activeSelf;
            }
            catch (Exception) { return false; }
        }

        State ReadLive()
        {
            State s = new State();
            if (!FindScore()) return s;
            s.clock = Txt("gameClock_Txt");
            s.home = Txt("homeScore_Txt");
            s.away = Txt("awayScore_Txt");
            s.qtr = Txt("quarter_Txt");
            s.dd = Txt("downAndDistance_Txt");
            s.yard = Txt("yardline_Txt");
            s.toh = Count("homeTimeouts_Img");
            s.toa = Count("awayTimeouts_Img");
            s.posh = Active("homePossessionIndicator_GO");
            s.posa = Active("awayPossessionIndicator_GO");
            return s;
        }

        // ------------------------------------------------------------------ drawing

        static string Digits(string s)
        {
            StringBuilder sb = new StringBuilder();
            if (s != null) foreach (char c in s) if (c >= '0' && c <= '9') sb.Append(c);
            return sb.ToString();
        }

        // first run of digits in s, as an int
        static bool LeadInt(string s, out int v)
        {
            v = 0;
            if (s == null) return false;
            int i = 0;
            while (i < s.Length && !(s[i] >= '0' && s[i] <= '9')) i++;
            int j = i;
            while (j < s.Length && s[j] >= '0' && s[j] <= '9') j++;
            if (j == i) return false;
            return int.TryParse(s.Substring(i, Math.Min(j - i, 6)), NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
        }

        void Num(string field, string text, int cells)
        {
            int v;
            if (!LeadInt(text, out v)) return;
            string d = v.ToString(CultureInfo.InvariantCulture);
            if (d.Length > cells) d = d.Substring(d.Length - cells);
            int start = cells - d.Length;
            for (int i = 0; i < d.Length; i++) Put(field, start + i, d[i]);
        }

        void Put(string field, int idx, char ch)
        {
            Field f;
            if (!fields.TryGetValue(field, out f)) return;
            if (idx < 0 || idx >= f.xs.Length) return;
            int gi = order.IndexOf(char.ToUpperInvariant(ch));
            if (gi < 0) return;
            Blit(gi, f.xs[idx], f.ys[idx], f.h);
        }

        void Compose(State s)
        {
            Array.Copy(plate, buf, buf.Length);

            // clock "M:SS"
            string c = s.clock == null ? "" : s.clock;
            int ci = c.IndexOf(':');
            if (ci > 0)
            {
                string mm = Digits(c.Substring(0, ci));
                string ss = Digits(c.Substring(ci + 1));
                if (mm.Length > 2) mm = mm.Substring(mm.Length - 2);
                if (mm.Length == 1) Put("clock", 1, mm[0]);
                else if (mm.Length == 2) { Put("clock", 0, mm[0]); Put("clock", 1, mm[1]); }
                if (ss.Length == 1) ss = "0" + ss;
                if (ss.Length >= 2) { Put("clock", 2, ss[0]); Put("clock", 3, ss[1]); }
            }

            Num("home", s.home, 2);
            Num("away", s.away, 2);

            // "1st & 10", "3rd & GL", "4th & IN"
            string dd = s.dd == null ? "" : s.dd;
            int amp = dd.IndexOf('&');
            string downPart = amp >= 0 ? dd.Substring(0, amp) : dd;
            int down;
            if (LeadInt(downPart, out down) && down >= 1 && down <= 9) Put("down", 0, (char)('0' + down));
            if (amp >= 0)
            {
                string tg = dd.Substring(amp + 1).Trim().ToUpperInvariant();
                if (tg == "GL") { Put("togo", 0, 'G'); Put("togo", 1, 'L'); }
                else if (tg == "IN") Put("togo", 1, '1');
                else Num("togo", tg, 2);
            }

            // ball spot: plain yard number (blank when "IN")
            string yd = s.yard == null ? "" : s.yard;
            if (yd.ToUpperInvariant().IndexOf("IN") < 0) Num("ball", yd, 2);

            // quarter "1ST".."4TH", "OT" (shown as 5)
            string q = s.qtr == null ? "" : s.qtr.ToUpperInvariant();
            if (q.IndexOf("OT") >= 0) Put("qtr", 0, '5');
            else
            {
                int qn;
                if (LeadInt(q, out qn) && qn >= 1 && qn <= 9) Put("qtr", 0, (char)('0' + qn));
            }

            Put("toh", 0, (char)('0' + Math.Max(0, Math.Min(9, s.toh))));
            Put("toa", 0, (char)('0' + Math.Max(0, Math.Min(9, s.toa))));
            if (s.posh) Put("posh", 0, '<');
            if (s.posa) Put("posa", 0, '>');

            if (debugPat) FillPattern();
            tex.SetPixels32(buf);
            tex.Apply(false);
            foreach (KeyValuePair<int, Texture2D> kv in variants)
                if (kv.Value != null) FillVariant(kv.Key, kv.Value);
        }

        // bright test image: red top-left, green top-right, blue bottom-left, yellow bottom-right, white grid and border
        void FillPattern()
        {
            for (int row = 0; row < H; row++)
            {
                int iy = H - 1 - row;
                for (int x = 0; x < W; x++)
                {
                    bool left = x < W / 2, top = iy < H / 2;
                    Color32 c = top ? (left ? new Color32(255, 0, 0, 255) : new Color32(0, 255, 0, 255))
                                    : (left ? new Color32(0, 0, 255, 255) : new Color32(255, 255, 0, 255));
                    if (x < 14 || x >= W - 14 || iy < 14 || iy >= H - 14 || (x % 256) < 4 || (iy % 256) < 4)
                        c = new Color32(255, 255, 255, 255);
                    buf[row * W + x] = c;
                }
            }
        }

        // draws glyph gi so that its digit body has its top-left at (bx, by) in image coordinates (y from the top)
        // and is bh pixels tall. The glyph sheet and the buffer are bottom-up, like all Unity textures.
        void Blit(int gi, int bx, int by, int bh)
        {
            float s = bh / (float)bodyH;
            int pad = (cellW - bodyW) / 2;
            float ox = bx - pad * s, oy = by - pad * s;
            int x0 = Math.Max(0, (int)Math.Floor(ox));
            int y0 = Math.Max(0, (int)Math.Floor(oy));
            int x1 = Math.Min(W - 1, (int)Math.Ceiling(ox + cellW * s));
            int y1 = Math.Min(H - 1, (int)Math.Ceiling(oy + cellH * s));
            int cx0 = gi * cellW;
            if (cx0 + cellW > sheetW || cellH > sheetH) return;

            for (int py = y0; py <= y1; py++)
            {
                float fy = (py + 0.5f - oy) / s - 0.5f;
                if (fy < 0f || fy > cellH - 1) continue;
                int iy = (int)fy;
                float ty = fy - iy;
                int iy2 = Math.Min(iy + 1, cellH - 1);
                int rowA = (sheetH - 1 - iy) * sheetW + cx0;
                int rowB = (sheetH - 1 - iy2) * sheetW + cx0;
                int drow = (H - 1 - py) * W;

                for (int px = x0; px <= x1; px++)
                {
                    float fx = (px + 0.5f - ox) / s - 0.5f;
                    if (fx < 0f || fx > cellW - 1) continue;
                    int ix = (int)fx;
                    float tx = fx - ix;
                    int ix2 = Math.Min(ix + 1, cellW - 1);

                    Color32 c00 = sheet[rowA + ix];
                    float a00 = c00.a, a10 = sheet[rowA + ix2].a, a01 = sheet[rowB + ix].a, a11 = sheet[rowB + ix2].a;
                    float a = (a00 + (a10 - a00) * tx) * (1f - ty) + (a01 + (a11 - a01) * tx) * ty;
                    if (a < 1f) continue;

                    float aa = a / 255f;
                    byte lr = hasLed ? led.r : c00.r;
                    byte lg = hasLed ? led.g : c00.g;
                    byte lb = hasLed ? led.b : c00.b;
                    int di = drow + px;
                    Color32 d = buf[di];
                    buf[di] = new Color32(
                        (byte)(lr * aa + d.r * (1f - aa) + 0.5f),
                        (byte)(lg * aa + d.g * (1f - aa) + 0.5f),
                        (byte)(lb * aa + d.b * (1f - aa) + 0.5f),
                        255);
                }
            }
        }
    }
}