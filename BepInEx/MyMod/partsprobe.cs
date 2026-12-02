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
    // Parts Probe: finds the player models in the current scene, writes a full part list to Mods/PartsProbe/PartsDump.txt
    // (renderers, meshes, material slots, textures, blend shapes), and lets you hide / solo / tint / blend any piece
    // from Mods/PartsProbe/PartsProbe.txt (re-read within ~1 second, no restart needed).
    [BepInPlugin("hazen.mymod.partsprobe", "Parts Probe", "0.1.0")]
    public class PartsProbe : BaseUnityPlugin
    {
        class Rule
        {
            public string kind;
            public string pat = "";
            public int slot = -1;
            public float a, b, c;
            public int idx;
        }

        class St
        {
            public bool touched;
            public bool origOff;
            public Material[] origMats;
            public HashSet<int> tintedSlots = new HashSet<int>();
        }

        string dir, ctrlPath, dumpPath;
        DateTime ctrlTime = DateTime.MinValue;
        float nextCtrl;
        readonly Pacer pacer = new Pacer(8f, 0.5f);
        int touchedN;
        bool dumpedOnce, wantDump;

        Type tgtType, pcType;
        FieldInfo fRenderer, fMatId, fType;

        readonly List<Renderer> rends = new List<Renderer>();
        readonly List<Component> roots = new List<Component>();
        readonly Dictionary<Renderer, St> states = new Dictionary<Renderer, St>();
        List<Rule> rules = new List<Rule>();
        Material invisible;
        MaterialPropertyBlock mpb;
        int lastCount = -1;

        const string Help =
@"# Parts Probe. Lines starting with # are ignored. Changes apply within about a second.
# <pattern> is a piece of a renderer's name (not case sensitive). Add #N for one material slot, e.g.  Body#2
#
#   dump                          write Mods/PartsProbe/PartsDump.txt again
#   hide <pattern>                hide matching renderers
#   solo <pattern>                show ONLY matching renderers on every player
#   slotoff <pattern>#<slot>      hide one material slot of the matching renderers
#   tint <pattern>[#slot] R G B   paint a renderer or slot a flat colour, R G B = 0-255 (e.g. 255 0 255 is magenta)
#   blend <pattern> <index> <0-100>   set a blend shape weight
#
# Example:
# tint Body#0 255 0 255
";

        void Awake()
        {
            dir = Path.Combine(Paths.GameRootPath, Path.Combine("Mods", "PartsProbe"));
            try { Directory.CreateDirectory(dir); } catch { }
            ctrlPath = Path.Combine(dir, "PartsProbe.txt");
            dumpPath = Path.Combine(dir, "PartsDump.txt");
            if (!File.Exists(ctrlPath)) { try { File.WriteAllText(ctrlPath, Help); } catch { } }
            mpb = new MaterialPropertyBlock();
            Logger.LogInfo("PARTS awake. Folder: " + dir);
        }

        // the player scan only runs when something needs it: the one-time dump, a requested dump, or active rules
        void Update()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= nextCtrl)
            {
                nextCtrl = now + 1f;
                ReadCtrl();
            }
            bool need = rules.Count > 0 || wantDump || !dumpedOnce;
            if (need && pacer.Due())
            {
                Scan();
                if (wantDump || (!dumpedOnce && rends.Count > 0))
                {
                    wantDump = false;
                    dumpedOnce = true;
                    Dump();
                }
            }
        }

        // ------------------------------------------------------------------ control file

        void ReadCtrl()
        {
            try
            {
                if (!File.Exists(ctrlPath)) return;
                DateTime t = File.GetLastWriteTimeUtc(ctrlPath);
                if (t == ctrlTime) return;
                ctrlTime = t;

                List<Rule> nr = new List<Rule>();
                foreach (string raw in File.ReadAllLines(ctrlPath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    string k = p[0].ToLowerInvariant();
                    Rule r = new Rule();
                    r.kind = k;
                    if (k == "dump") { wantDump = true; continue; }
                    if (p.Length < 2) continue;
                    string pat = p[1];
                    int h = pat.LastIndexOf('#');
                    if (h > 0)
                    {
                        int sl;
                        if (int.TryParse(pat.Substring(h + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out sl)) { r.slot = sl; pat = pat.Substring(0, h); }
                    }
                    r.pat = pat.ToLowerInvariant();
                    if (k == "tint" && p.Length >= 5)
                    {
                        r.a = F(p[2]) / 255f; r.b = F(p[3]) / 255f; r.c = F(p[4]) / 255f;
                    }
                    else if (k == "blend" && p.Length >= 4)
                    {
                        r.idx = (int)F(p[2]); r.a = F(p[3]);
                    }
                    else if (k != "hide" && k != "solo" && k != "slotoff") continue;
                    nr.Add(r);
                }
                rules = nr;
                if (nr.Count > 0 || wantDump) pacer.Poke();
                Logger.LogInfo("PARTS rules loaded: " + rules.Count);
            }
            catch (Exception ex) { Logger.LogError("PARTS control read failed: " + ex.Message); }
        }

        static float F(string s)
        {
            float f;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? f : 0f;
        }

        // ------------------------------------------------------------------ finding the players

        static Type FindType(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] ts;
                try { ts = a.GetTypes(); } catch { continue; }
                for (int i = 0; i < ts.Length; i++)
                    if (ts[i].Name == name && ts[i].FullName.IndexOf("Customization", StringComparison.Ordinal) >= 0) return ts[i];
            }
            return null;
        }

        void Scan()
        {
            try
            {
                if (tgtType == null)
                {
                    tgtType = FindType("PlayerCustomizationTarget");
                    pcType = FindType("PlayerCustomization");
                    if (tgtType == null) return;
                    BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    fRenderer = tgtType.GetField("myRenderer", bf);
                    fMatId = tgtType.GetField("materialId", bf);
                    fType = tgtType.GetField("type", bf);
                    Logger.LogInfo("PARTS found types: target=" + tgtType.FullName + " player=" + (pcType != null ? pcType.FullName : "none"));
                }

                HashSet<Renderer> seen = new HashSet<Renderer>();
                List<Renderer> nl = new List<Renderer>();
                List<Component> nroots = new List<Component>();
                HashSet<Component> rootSet = new HashSet<Component>();

                UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(tgtType);
                for (int i = 0; i < all.Length; i++)
                {
                    Component c = all[i] as Component;
                    if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeInHierarchy) continue;
                    Component pc = pcType != null ? c.GetComponentInParent(pcType) : null;
                    if (pc != null)
                    {
                        if (rootSet.Add(pc))
                        {
                            nroots.Add(pc);
                            Component[] rr = pc.GetComponentsInChildren(typeof(Renderer), true);
                            for (int j = 0; j < rr.Length; j++)
                            {
                                Renderer r = rr[j] as Renderer;
                                if (r != null && seen.Add(r)) nl.Add(r);
                            }
                        }
                    }
                    else
                    {
                        Renderer r = fRenderer != null ? fRenderer.GetValue(c) as Renderer : null;
                        if (r != null && seen.Add(r)) nl.Add(r);
                    }
                }

                rends.Clear();
                rends.AddRange(nl);
                roots.Clear();
                roots.AddRange(nroots);
                if (rends.Count != lastCount)
                {
                    lastCount = rends.Count;
                    Logger.LogInfo("PARTS players: " + roots.Count + ", renderers: " + rends.Count);
                }
            }
            catch (Exception ex) { Logger.LogError("PARTS scan failed: " + ex); }
        }

        // ------------------------------------------------------------------ dump

        static string PathOf(Transform t, Transform root)
        {
            List<string> parts = new List<string>();
            while (t != null && t != root)
            {
                parts.Add(t.name);
                t = t.parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        void Dump()
        {
            try
            {
                if (roots.Count == 0) return;
                // the root with the most renderers is the fullest player model
                Component best = roots[0];
                int bestN = -1;
                for (int i = 0; i < roots.Count; i++)
                {
                    int n = roots[i].GetComponentsInChildren(typeof(Renderer), true).Length;
                    if (n > bestN) { bestN = n; best = roots[i]; }
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("PLAYER ROOT: " + best.gameObject.name + "   (players in scene: " + roots.Count + ")");
                sb.AppendLine();

                // targets on this model: renderer -> type / material id
                Dictionary<Renderer, string> tmap = new Dictionary<Renderer, string>();
                UnityEngine.Object[] tg = Resources.FindObjectsOfTypeAll(tgtType);
                for (int i = 0; i < tg.Length; i++)
                {
                    Component c = tg[i] as Component;
                    if (c == null || !c.gameObject.scene.IsValid()) continue;
                    Component pc = pcType != null ? c.GetComponentInParent(pcType) : null;
                    if (pc != best) continue;
                    Renderer r = fRenderer.GetValue(c) as Renderer;
                    if (r == null) continue;
                    string ty = fType != null ? Convert.ToString(fType.GetValue(c), CultureInfo.InvariantCulture) : "?";
                    string mid = fMatId != null ? Convert.ToString(fMatId.GetValue(c), CultureInfo.InvariantCulture) : "?";
                    string old;
                    tmap[r] = (tmap.TryGetValue(r, out old) ? old + " ; " : "") + "type=" + ty + " materialId=" + mid;
                }

                Component[] all = best.GetComponentsInChildren(typeof(Renderer), true);
                for (int i = 0; i < all.Length; i++)
                {
                    Renderer r = all[i] as Renderer;
                    if (r == null) continue;
                    string tmapStr;
                    if (!tmap.TryGetValue(r, out tmapStr)) tmapStr = "(no customization target)";
                    sb.Append("[" + i + "] " + PathOf(r.transform, best.transform) + "  | " + r.GetType().Name + " enabled=" + r.enabled + " forceOff=" + r.forceRenderingOff + " active=" + r.gameObject.activeInHierarchy);
                    sb.AppendLine("  | " + tmapStr);

                    Mesh me = null;
                    SkinnedMeshRenderer smr = r as SkinnedMeshRenderer;
                    if (smr != null) me = smr.sharedMesh;
                    else
                    {
                        MeshFilter mf = r.GetComponent<MeshFilter>();
                        if (mf != null) me = mf.sharedMesh;
                    }
                    if (me != null)
                    {
                        sb.Append("      mesh=" + me.name + " verts=" + me.vertexCount + " submeshes=" + me.subMeshCount + " blendshapes=" + me.blendShapeCount);
                        if (me.blendShapeCount > 0)
                        {
                            sb.Append(" [");
                            for (int b = 0; b < me.blendShapeCount && b < 40; b++) sb.Append((b > 0 ? ", " : "") + b + ":" + me.GetBlendShapeName(b));
                            sb.Append("]");
                        }
                        sb.AppendLine();
                        if (smr != null) DumpBones(sb, smr, me);
                    }

                    Material[] ms = r.sharedMaterials;
                    for (int m = 0; m < ms.Length; m++)
                    {
                        Material mat = ms[m];
                        if (mat == null) { sb.AppendLine("      slot " + m + ": (null)"); continue; }
                        sb.Append("      slot " + m + ": " + mat.name + "  shader=" + (mat.shader != null ? mat.shader.name : "null"));
                        try
                        {
                            string[] tp = mat.GetTexturePropertyNames();
                            for (int t = 0; t < tp.Length; t++)
                            {
                                Texture tt = mat.GetTexture(tp[t]);
                                if (tt != null) sb.Append("  " + tp[t] + "=" + tt.name + "(" + tt.width + "x" + tt.height + ")");
                            }
                        }
                        catch { }
                        sb.AppendLine();
                    }
                }

                File.WriteAllText(dumpPath, sb.ToString());
                Logger.LogInfo("PARTS dump written: " + dumpPath + " (" + all.Length + " renderers)");
            }
            catch (Exception ex) { Logger.LogError("PARTS dump failed: " + ex); }
        }


        // how the mesh's vertices are shared out between bones (this is what decides whether socks / gloves can be cut out)
        static void DumpBones(StringBuilder sb, SkinnedMeshRenderer smr, Mesh me)
        {
            try
            {
                Transform[] bn = smr.bones;
                sb.AppendLine("      readable=" + me.isReadable + " bones=" + (bn != null ? bn.Length : 0) + " rootBone=" + (smr.rootBone != null ? smr.rootBone.name : "none") + " boundsSize=" + me.bounds.size);
                if (!me.isReadable) return;
                BoneWeight[] bw = me.boneWeights;
                Vector3[] vs = me.vertices;
                if (bw == null || vs == null || bw.Length != vs.Length || bw.Length == 0) { sb.AppendLine("      (no bone weights)"); return; }

                Dictionary<string, int> cnt = new Dictionary<string, int>();
                Dictionary<string, float> ymin = new Dictionary<string, float>();
                Dictionary<string, float> ymax = new Dictionary<string, float>();
                for (int i = 0; i < bw.Length; i++)
                {
                    BoneWeight w = bw[i];
                    int bi = w.boneIndex0; float bg = w.weight0;
                    if (w.weight1 > bg) { bg = w.weight1; bi = w.boneIndex1; }
                    if (w.weight2 > bg) { bg = w.weight2; bi = w.boneIndex2; }
                    if (w.weight3 > bg) { bg = w.weight3; bi = w.boneIndex3; }
                    string nm = (bn != null && bi >= 0 && bi < bn.Length && bn[bi] != null) ? bn[bi].name : ("bone" + bi);
                    int c;
                    cnt.TryGetValue(nm, out c);
                    cnt[nm] = c + 1;
                    float y = vs[i].y;
                    float lo, hi;
                    if (!ymin.TryGetValue(nm, out lo) || y < lo) ymin[nm] = y;
                    if (!ymax.TryGetValue(nm, out hi) || y > hi) ymax[nm] = y;
                }
                List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>(cnt);
                list.Sort(delegate (KeyValuePair<string, int> x, KeyValuePair<string, int> y2) { return y2.Value.CompareTo(x.Value); });
                sb.AppendLine("      vertices by dominant bone (" + list.Count + " bones used):");
                for (int i = 0; i < list.Count && i < 60; i++)
                {
                    string nm = list[i].Key;
                    sb.AppendLine("        " + nm + ": " + list[i].Value + " verts, y " + ymin[nm].ToString("0.000", CultureInfo.InvariantCulture) + " .. " + ymax[nm].ToString("0.000", CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex) { sb.AppendLine("      (bone dump failed: " + ex.Message + ")"); }
        }

        // ------------------------------------------------------------------ rules applied every frame

        static bool Match(Renderer r, string pat)
        {
            string n = r.gameObject.name;
            return n.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void LateUpdate()
        {
            if (rends.Count == 0) return;
            if (rules.Count == 0 && touchedN == 0) return;   // nothing to apply and nothing left to undo
            try
            {
                bool solo = false;
                for (int i = 0; i < rules.Count; i++) if (rules[i].kind == "solo") { solo = true; break; }

                for (int ri = 0; ri < rends.Count; ri++)
                {
                    Renderer r = rends[ri];
                    if (r == null) continue;

                    bool anySolo = false, hide = false;
                    List<Rule> mine = null;
                    for (int i = 0; i < rules.Count; i++)
                    {
                        Rule u = rules[i];
                        if (!Match(r, u.pat)) continue;
                        if (u.kind == "solo") anySolo = true;
                        else if (u.kind == "hide") hide = true;
                        else
                        {
                            if (mine == null) mine = new List<Rule>();
                            mine.Add(u);
                        }
                    }

                    bool affected = solo || hide || mine != null;
                    St s;
                    states.TryGetValue(r, out s);

                    if (!affected)
                    {
                        if (s != null && s.touched) Restore(r, s);
                        continue;
                    }

                    if (s == null) { s = new St(); states[r] = s; }
                    if (!s.touched)
                    {
                        s.touched = true; touchedN++;
                        s.origOff = r.forceRenderingOff;
                        s.origMats = r.sharedMaterials;
                    }

                    if (solo || hide) r.forceRenderingOff = hide || !anySolo;
                    else r.forceRenderingOff = s.origOff;

                    if (mine != null)
                    {
                        Material[] cur = r.sharedMaterials;
                        bool swap = false;
                        Material[] want = (Material[])s.origMats.Clone();
                        for (int i = 0; i < mine.Count; i++)
                        {
                            Rule u = mine[i];
                            if (u.kind == "slotoff" && u.slot >= 0 && u.slot < want.Length) { want[u.slot] = Invisible(); swap = true; }
                        }
                        if (swap || cur.Length != s.origMats.Length) r.sharedMaterials = want;
                        else if (!SameMats(cur, s.origMats)) r.sharedMaterials = s.origMats;

                        for (int i = 0; i < mine.Count; i++)
                        {
                            Rule u = mine[i];
                            if (u.kind == "tint")
                            {
                                int n = r.sharedMaterials.Length;
                                for (int sl = 0; sl < n; sl++)
                                {
                                    if (u.slot >= 0 && sl != u.slot) continue;
                                    r.GetPropertyBlock(mpb, sl);
                                    Color c = new Color(u.a, u.b, u.c, 1f);
                                    mpb.SetColor("_BaseColor", c);
                                    mpb.SetColor("_MainColor", c);
                                    mpb.SetColor("_Color", c);
                                    r.SetPropertyBlock(mpb, sl);
                                    s.tintedSlots.Add(sl);
                                }
                            }
                            else if (u.kind == "blend")
                            {
                                SkinnedMeshRenderer smr = r as SkinnedMeshRenderer;
                                if (smr != null && smr.sharedMesh != null && u.idx >= 0 && u.idx < smr.sharedMesh.blendShapeCount)
                                    smr.SetBlendShapeWeight(u.idx, u.a);
                            }
                        }
                    }
                    else if (s.origMats != null && !SameMats(r.sharedMaterials, s.origMats))
                    {
                        r.sharedMaterials = s.origMats;
                    }
                }
            }
            catch (Exception ex) { Logger.LogError("PARTS frame failed: " + ex); }
        }

        void Restore(Renderer r, St s)
        {
            try
            {
                r.forceRenderingOff = s.origOff;
                if (s.origMats != null) r.sharedMaterials = s.origMats;
                foreach (int sl in s.tintedSlots) r.SetPropertyBlock(null, sl);
                s.tintedSlots.Clear();
                if (s.touched) touchedN = Math.Max(0, touchedN - 1);
                s.touched = false;
            }
            catch { }
        }

        static bool SameMats(Material[] a, Material[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        Material Invisible()
        {
            if (invisible != null) return invisible;
            Shader sh = Shader.Find("Sprites/Default");
            invisible = new Material(sh);
            invisible.color = new Color(0f, 0f, 0f, 0f);
            return invisible;
        }
    }
}