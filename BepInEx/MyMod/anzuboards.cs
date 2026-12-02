using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.anzuboards", "Anzu Boards", "0.1.0")]
    public class AnzuBoards : BaseUnityPlugin
    {
        class Entry { public Texture2D tex; public DateTime stamp; }

        MaterialPropertyBlock mpb;
        readonly Pacer pacer = new Pacer(8f, 0f);
        readonly Sliced job = new Sliced(1.5);
        string dir;
        Dictionary<string, Entry> cache = new Dictionary<string, Entry>();
        HashSet<string> logged = new HashSet<string>();
        static System.Reflection.MethodInfo loadImg;

        void Awake()
        {
            mpb = new MaterialPropertyBlock();
            dir = Path.Combine(Path.Combine(Paths.GameRootPath, "Mods"), "Banners");
        }

        static bool LoadPng(Texture2D t, byte[] b)
        {
            if (loadImg == null)
                loadImg = typeof(ImageConversion).GetMethod("LoadImage", new Type[] { typeof(Texture2D), typeof(byte[]) });
            if (loadImg == null) return false;
            return (bool)loadImg.Invoke(null, new object[] { t, b });
        }

        // only while a stadium is loaded; the scan runs a little each frame, shortly after the stadium loads and then every 8 s
        void Update()
        {
            try
            {
                if (job.Busy) { job.Step(); return; }
                if (!SceneGate.AnyLoaded("Stadium - ")) return;
                if (pacer.Due()) job.Begin(ApplyIter());
            }
            catch (Exception ex)
            {
                job.Cancel();
                Logger.LogError("ANZUBOARDS failed: " + ex);
            }
        }

        static bool UnderLoader(Transform t)
        {
            for (Transform p = t; p != null; p = p.parent)
                if (p.name.StartsWith("Anzu Ad Loader") || p.name.EndsWith("(Clone)")) return true;
            return false;
        }

        static bool UnderAdsRoot(Transform t)
        {
            for (Transform p = t.parent; p != null; p = p.parent)
                if (p.name.StartsWith("Anzu Ads - ")) return true;
            return false;
        }

        static string HPath(Transform t)
        {
            string s = t.name;
            for (Transform p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        Texture2D Load(string file)
        {
            string p = Path.Combine(dir, file);
            if (!File.Exists(p)) return null;
            DateTime st = File.GetLastWriteTimeUtc(p);
            Entry e;
            if (cache.TryGetValue(p, out e) && e.stamp == st && e.tex != null) return e.tex;
            byte[] b = File.ReadAllBytes(p);
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!LoadPng(t, b)) { UnityEngine.Object.Destroy(t); return null; }
            t.name = "AB_" + file;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            cache[p] = new Entry { tex = t, stamp = st };
            return t;
        }

        string PickFile(string name)
        {
            string stripped = Regex.Replace(name, @"\s*\(\d+\)\s*$", "");
            string[] c = new string[] { name + ".png", stripped + ".png", "default.png" };
            foreach (string f in c)
                if (File.Exists(Path.Combine(dir, f))) return f;
            return null;
        }

        IEnumerator ApplyIter()
        {
            if (!Directory.Exists(dir)) yield break;
            Renderer[] allRend = Resources.FindObjectsOfTypeAll<Renderer>();
            for (int ri = 0; ri < allRend.Length; ri++)
            {
                if ((ri & 15) == 0) yield return null;
                var r = allRend[ri];
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                string sc = r.gameObject.scene.name;
                if (sc == null || !sc.StartsWith("Stadium - ")) continue;
                Transform tr = r.transform;
                if (UnderLoader(tr)) continue;
                bool root = UnderAdsRoot(tr);
                bool anzuShader = r.sharedMaterial != null && r.sharedMaterial.shader != null && r.sharedMaterial.shader.name.StartsWith("Axis/Anzu/");
                if (!root && !anzuShader) continue;

                string file = PickFile(r.gameObject.name);
                if (file == null) continue;
                if (!root && file == "default.png")
                {
                    string k2 = sc + "|outside|" + r.gameObject.name;
                    if (logged.Add(k2)) Logger.LogInfo("ANZUBOARDS outside-loader board, no file: " + HPath(tr));
                    continue;
                }
                Texture2D tex = Load(file);
                if (tex == null) continue;

                r.GetPropertyBlock(mpb);
                Texture cur = mpb.GetTexture("_MainTex");
                if (cur == null && r.sharedMaterial != null && r.sharedMaterial.HasProperty("_MainTex"))
                    cur = r.sharedMaterial.GetTexture("_MainTex");
                if (cur == tex) continue;
                if (cur != null && !cur.name.StartsWith("Anzu_Fallback") && !cur.name.StartsWith("AB_")) continue;

                mpb.SetTexture("_MainTex", tex);
                mpb.SetTexture("_BaseMap", tex);
                r.SetPropertyBlock(mpb);

                string key = sc + "|" + r.gameObject.name;
                if (logged.Add(key))
                    Logger.LogInfo("ANZUBOARDS " + sc + " | " + r.gameObject.name + " <- " + file);
            }
        }
    }
}
