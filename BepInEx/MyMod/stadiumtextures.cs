using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.stadiumtextures", "Stadium Textures", "1.0.0")]
    public class StadiumTextures : BaseUnityPlugin
    {
        const string AllFolder = "_all";

        static readonly string[] Stadiums = new string[]
        {
            "Arizona", "Atlanta", "Baltimore", "Boston", "Buffalo", "Carolina", "Chicago", "Cincinnati",
            "Cleveland", "Dallas", "Denver", "Detroit", "Houston", "Indianapolis", "Las Vegas",
            "Los Angeles", "Louisiana", "Mexico City", "Miami", "Minnesota", "Nebraska", "New York",
            "Orlando", "Philadelphia", "Pittsburgh", "San Francisco", "Seattle"
        };

        string rootDir;
        readonly Pacer pacer = new Pacer(20f, 0.7f);
        readonly Sliced job = new Sliced(1.5);
        Dictionary<string, Texture2D> cache = new Dictionary<string, Texture2D>();
        Dictionary<string, long> cacheTime = new Dictionary<string, long>();
        HashSet<string> exported = new HashSet<string>();
        HashSet<string> logged = new HashSet<string>();

        void Awake()
        {
            try
            {
                rootDir = Path.Combine(Path.Combine(Paths.GameRootPath, "Mods"), "StadiumTextures");
                Directory.CreateDirectory(rootDir);
                Directory.CreateDirectory(Path.Combine(rootDir, AllFolder));
                foreach (string s in Stadiums) Directory.CreateDirectory(Path.Combine(rootDir, s));

                string readme = Path.Combine(rootDir, "README.txt");
                if (!File.Exists(readme))
                {
                    File.WriteAllText(readme,
                        "Put a PNG in the folder of a stadium, named exactly like the texture it replaces (plus .png, lowercase).\n" +
                        "Example: Buffalo/InsetPanels_GrizzlyMain_01_Base_Color 1.png\n" +
                        "Files in _all apply to every stadium. Changes apply within a few seconds.\n\n" +
                        "To get the ORIGINAL image to edit: add texture names (one per line) to _export.txt in this folder,\n" +
                        "load that stadium, and the originals are saved to <Stadium>/_originals/.\n");
                }

                Logger.LogInfo("Stadium Textures awake. Folder: " + rootDir);
            }
            catch (Exception ex)
            {
                Logger.LogError("Stadium Textures setup failed: " + ex);
            }
        }

        // the whole-scene texture scan runs a little each frame, shortly after a stadium loads and then every 20 s
        // (a new or changed PNG is picked up on the next scan, so within about 20 s)
        void Update()
        {
            if (rootDir == null) return;
            try
            {
                if (job.Busy) { job.Step(); return; }
                if (pacer.Due()) job.Begin(RunIter());
            }
            catch (Exception ex)
            {
                job.Cancel();
                Logger.LogError("Stadium Textures failed: " + ex);
            }
        }

        IEnumerator RunIter()
        {
            // what files each folder holds right now
            var files = new Dictionary<string, HashSet<string>>();
            foreach (string dir in Directory.GetDirectories(rootDir))
            {
                string folder = Path.GetFileName(dir);
                if (folder.StartsWith("_") && folder != AllFolder) continue;
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in Directory.GetFiles(dir, "*.png"))
                {
                    set.Add(Path.GetFileNameWithoutExtension(f));
                }
                files[folder] = set;
            }

            // textures to export as originals
            var exportNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string exportFile = Path.Combine(rootDir, "_export.txt");
            if (File.Exists(exportFile))
            {
                foreach (string raw in File.ReadAllLines(exportFile))
                {
                    string l = raw.Trim();
                    if (l.Length > 0 && !l.StartsWith("#")) exportNames.Add(l);
                }
            }

            var sceneFolders = new Dictionary<string, List<string>>();

            Renderer[] allRend = Resources.FindObjectsOfTypeAll<Renderer>();
            for (int ri = 0; ri < allRend.Length; ri++)
            {
                if ((ri & 7) == 0) yield return null;
                var r = allRend[ri];
                if (r == null || !r.gameObject.activeInHierarchy) continue;

                string scene = r.gameObject.scene.name;
                if (scene == null) scene = "";

                List<string> folders;
                if (!sceneFolders.TryGetValue(scene, out folders))
                {
                    folders = new List<string>();
                    foreach (var kv in files)
                    {
                        if (kv.Key == AllFolder ||
                            scene.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            folders.Add(kv.Key);
                        }
                    }
                    sceneFolders[scene] = folders;
                }
                if (folders.Count == 0) continue;

                bool anyFiles = false;
                string exportFolder = null;
                for (int f = 0; f < folders.Count; f++)
                {
                    if (files[folders[f]].Count > 0) anyFiles = true;
                    if (exportFolder == null && folders[f] != AllFolder) exportFolder = folders[f];
                }
                if (!anyFiles && exportNames.Count == 0) continue;

                var mats = r.sharedMaterials;
                for (int mi = 0; mi < mats.Length; mi++)
                {
                    var m = mats[mi];
                    if (m == null || m.shader == null) continue;

                    var sh = m.shader;
                    int pc = sh.GetPropertyCount();
                    for (int p = 0; p < pc; p++)
                    {
                        if (sh.GetPropertyType(p) != UnityEngine.Rendering.ShaderPropertyType.Texture) continue;

                        string pn = sh.GetPropertyName(p);
                        Texture tex = m.GetTexture(pn);
                        if (tex == null) continue;

                        string n = tex.name;

                        // already swapped: reload if the file changed
                        if (n.EndsWith("_custom"))
                        {
                            string baseName = n.Substring(0, n.Length - 7);
                            for (int f = 0; f < folders.Count; f++)
                            {
                                if (files[folders[f]].Contains(baseName))
                                {
                                    GetCustom(folders[f], baseName, null);
                                    break;
                                }
                            }
                            continue;
                        }

                        if (exportFolder != null && exportNames.Contains(n)) Export(tex, exportFolder, n);

                        for (int f = 0; f < folders.Count; f++)
                        {
                            if (!files[folders[f]].Contains(n)) continue;

                            Texture2D t = GetCustom(folders[f], n, tex);
                            if (t != null)
                            {
                                m.SetTexture(pn, t);
                                string lk = folders[f] + "/" + n;
                                if (logged.Add(lk))
                                {
                                    Logger.LogInfo("TEXSWAP " + folders[f] + ": '" + n + "' replaced with your image " + t.width + "x" + t.height);
                                }
                            }
                            break;
                        }
                    }
                }
            }
        }

        // loads (or reloads, if the file changed) your PNG; the same Texture2D object is reused
        Texture2D GetCustom(string folder, string name, Texture orig)
        {
            string key = folder + "/" + name;
            string path = Path.Combine(Path.Combine(rootDir, folder), name + ".png");
            if (!File.Exists(path)) return null;

            long stamp = File.GetLastWriteTimeUtc(path).Ticks;
            Texture2D t;
            bool have = cache.TryGetValue(key, out t) && t != null;
            long old;
            if (have && cacheTime.TryGetValue(key, out old) && old == stamp) return t;

            byte[] bytes = File.ReadAllBytes(path);
            if (!have)
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                t.name = name + "_custom";
                t.filterMode = FilterMode.Bilinear;
                if (orig != null) t.wrapMode = orig.wrapMode;
            }

            if (!LoadPng(t, bytes))
            {
                Logger.LogWarning("TEXSWAP could not read image " + path);
                if (!have) UnityEngine.Object.Destroy(t);
                return null;
            }

            cache[key] = t;
            cacheTime[key] = stamp;
            if (have) Logger.LogInfo("TEXSWAP reloaded " + key);
            return t;
        }

        static System.Reflection.MethodInfo loadImg;
        static bool LoadPng(Texture2D t, byte[] b)
        {
            if (loadImg == null)
                loadImg = typeof(ImageConversion).GetMethod("LoadImage", new Type[] { typeof(Texture2D), typeof(byte[]) });
            if (loadImg == null) return false;
            return (bool)loadImg.Invoke(null, new object[] { t, b });
        }

        void Export(Texture tex, string folder, string name)
        {
            string key = folder + "/" + name;
            if (!exported.Add(key)) return;

            try
            {
                string outDir = Path.Combine(Path.Combine(rootDir, folder), "_originals");
                Directory.CreateDirectory(outDir);

                RenderTexture rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, rt);
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rt;

                Texture2D t2 = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                t2.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                t2.Apply();

                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);

                byte[] png = ImageConversion.EncodeToPNG(t2);
                UnityEngine.Object.Destroy(t2);

                string outPath = Path.Combine(outDir, name + ".png");
                File.WriteAllBytes(outPath, png);
                Logger.LogInfo("TEXSWAP exported original '" + name + "' (" + tex.width + "x" + tex.height + ") to " + outPath);
            }
            catch (Exception ex)
            {
                Logger.LogError("TEXSWAP export failed for '" + name + "': " + ex);
            }
        }
    }
}
