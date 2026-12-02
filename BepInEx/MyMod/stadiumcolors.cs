using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.stadiumcolors", "Stadium Colors", "1.0.0")]
    public class StadiumColors : BaseUnityPlugin
    {
        class Rule
        {
            public string Stadium;
            public string Name;
            public Color Color;
            public bool Flat;
        }

        List<Rule> rules = new List<Rule>();
        string filePath;
        long lastWrite = -1;
        float nextFileCheck;
        readonly Pacer pacer = new Pacer(20f, 0f);
        readonly Sliced job = new Sliced(1.5);
        readonly List<Material> matBuf = new List<Material>();
        Dictionary<string, Texture2D> flatTex = new Dictionary<string, Texture2D>();

        void Awake()
        {
            try
            {
                string dir = Path.Combine(Paths.GameRootPath, "Mods");
                Directory.CreateDirectory(dir);
                filePath = Path.Combine(dir, "StadiumColors.txt");
                Logger.LogInfo("Stadium Colors awake. Rules file: " + filePath);
            }
            catch (Exception ex)
            {
                Logger.LogError("Stadium Colors setup failed: " + ex);
            }
        }

        // the whole-scene material scan runs a little each frame (not in one 150 ms frame), shortly after a stadium loads and then every 20 s
        void Update()
        {
            if (filePath == null) return;
            try
            {
                if (job.Busy) { job.Step(); return; }
                float now = Time.realtimeSinceStartup;
                if (now >= nextFileCheck)
                {
                    nextFileCheck = now + 2f;
                    if (LoadIfChanged()) pacer.Poke();
                }
                if (rules.Count > 0 && pacer.Due()) job.Begin(ApplyIter());
            }
            catch (Exception ex)
            {
                job.Cancel();
                Logger.LogError("Stadium Colors failed: " + ex);
            }
        }

        bool LoadIfChanged()
        {
            if (!File.Exists(filePath))
            {
                if (rules.Count > 0)
                {
                    rules = new List<Rule>();
                    Logger.LogInfo("Stadium Colors: rules file not found, no rules active");
                    lastWrite = -1;
                    return true;
                }
                lastWrite = -1;
                return false;
            }

            long w = File.GetLastWriteTimeUtc(filePath).Ticks;
            if (w == lastWrite) return false;
            lastWrite = w;

            var list = new List<Rule>();
            foreach (string raw in File.ReadAllLines(filePath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                string[] parts = line.Split('|');
                if (parts.Length < 2)
                {
                    Logger.LogWarning("Stadium Colors: can't read rule (use  Stadium: Material | RRGGBB | tint): " + line);
                    continue;
                }

                string name = parts[0].Trim();
                string stad = "";
                int colon = name.IndexOf(':');
                if (colon > 0)
                {
                    stad = name.Substring(0, colon).Trim();
                    name = name.Substring(colon + 1).Trim();
                }

                string hex = parts[1].Trim();
                if (!hex.StartsWith("#")) hex = "#" + hex;

                Color c;
                if (!ColorUtility.TryParseHtmlString(hex, out c))
                {
                    Logger.LogWarning("Stadium Colors: bad color '" + hex + "' in rule: " + line);
                    continue;
                }

                bool flat = parts.Length > 2 && parts[2].Trim().Equals("flat", StringComparison.OrdinalIgnoreCase);

                var rule = new Rule();
                rule.Flat = flat;
                rule.Stadium = stad;
                rule.Name = name;
                rule.Color = c;
                list.Add(rule);
            }

            rules = list;
            Logger.LogInfo("Stadium Colors: " + list.Count + " rule(s) loaded");
            return true;
        }

        static bool Matches(string matName, string rule)
        {
            if (rule.EndsWith("*"))
            {
                return matName.StartsWith(rule.Substring(0, rule.Length - 1), StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(matName, rule, StringComparison.OrdinalIgnoreCase);
        }

        // only changes color, never touches a texture
        static void Tint(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor") && m.GetColor("_BaseColor") != c) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color") && m.GetColor("_Color") != c) m.SetColor("_Color", c);
        }

        static readonly string[] TexProps = { "_BaseMap", "_MainTex", "_Albedo" };

        Texture2D FlatTexture(Color c)
        {
            string key = ColorUtility.ToHtmlStringRGBA(c);
            Texture2D t;
            if (flatTex.TryGetValue(key, out t) && t != null) return t;
            t = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var px = new Color[16];
            for (int i = 0; i < px.Length; i++) px[i] = c;
            t.SetPixels(px);
            t.Apply();
            t.name = "flat_" + key;
            t.hideFlags = HideFlags.HideAndDontSave;
            flatTex[key] = t;
            return t;
        }

        // 'flat' rule: swaps the base picture for a solid color, so the result is exactly that color
        void Flatten(Material m, Color c)
        {
            bool replaced = false;
            Texture2D ft = null;
            for (int i = 0; i < TexProps.Length; i++)
            {
                string pn = TexProps[i];
                if (!m.HasProperty(pn)) continue;
                Texture cur = m.GetTexture(pn);
                if (cur == null) continue;
                if (ft == null) ft = FlatTexture(new Color(c.r, c.g, c.b, 1f));
                if (cur != ft) m.SetTexture(pn, ft);
                replaced = true;
            }
            Tint(m, replaced ? Color.white : c);
        }

        IEnumerator ApplyIter()
        {
            if (rules.Count == 0) yield break;

            Renderer[] all = Resources.FindObjectsOfTypeAll<Renderer>();
            for (int ri = 0; ri < all.Length; ri++)
            {
                if ((ri & 15) == 0) yield return null;
                Renderer r = all[ri];
                if (r == null || !r.gameObject.activeInHierarchy) continue;

                string scene = r.gameObject.scene.name;
                if (scene == null) scene = "";

                r.GetSharedMaterials(matBuf);
                for (int k = 0; k < matBuf.Count; k++)
                {
                    var m = matBuf[k];
                    if (m == null) continue;

                    for (int i = 0; i < rules.Count; i++)
                    {
                        Rule rule = rules[i];
                        if (rule.Stadium.Length > 0 &&
                            scene.IndexOf(rule.Stadium, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (!Matches(m.name, rule.Name)) continue;

                        if (rule.Flat) Flatten(m, rule.Color); else Tint(m, rule.Color);
                        break;
                    }
                }
            }
        }
    }
}
