using System;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.colormap", "Color Map", "0.2.0")]
    public class ColorMap : BaseUnityPlugin
    {
        const int MaxTracked = 4096;
        const int MaxNames = 256;
        const int MaxSolo = 6;

        ConfigEntry<bool> enabledEntry;
        ConfigEntry<string> soloEntry;
        MaterialPropertyBlock mpb;
        float nextRun = 30f;
        bool reloadBroken = false;
        bool wasOn = false;
        string lastMode = "";

        string[] names = new string[MaxNames];
        int nameCount = 0;
        Renderer[] touched = new Renderer[MaxTracked];
        int touchedCount = 0;

        // order of colors for Solo names: 1st magenta, 2nd cyan, 3rd yellow, 4th lime, 5th orange, 6th white
        static Color SoloColor(int i)
        {
            if (i == 0) return new Color(1f, 0f, 1f, 1f);
            if (i == 1) return new Color(0f, 1f, 1f, 1f);
            if (i == 2) return new Color(1f, 1f, 0f, 1f);
            if (i == 3) return new Color(0f, 1f, 0f, 1f);
            if (i == 4) return new Color(1f, 0.5f, 0f, 1f);
            return new Color(1f, 1f, 1f, 1f);
        }

        void Awake()
        {
            try
            {
                mpb = new MaterialPropertyBlock();
                enabledEntry = Config.Bind("General", "Enabled", true,
                    "true = color-code materials. false = turn it off and restore the normal look.");
                soloEntry = Config.Bind("General", "Solo", "",
                    "Leave empty to color EVERY material differently (see COLORMAP lines in LogOutput.log for the key). " +
                    "Or list material names separated by | to paint ONLY those (up to 6): 1st = magenta, 2nd = cyan, 3rd = yellow, 4th = lime, 5th = orange, 6th = white. " +
                    "Everything else keeps its normal look. A trailing * matches anything starting with that text. Example: SatinSteel|AdSpace_Blue (team)|Concrete_Orange");
                Logger.LogInfo("Color Map awake");
            }
            catch (Exception ex)
            {
                Logger.LogError("Color Map setup failed: " + ex);
            }
        }

        void Update()
        {
            if (Time.realtimeSinceStartup < nextRun) return;
            nextRun = Time.realtimeSinceStartup + 3f;

            try
            {
                if (!reloadBroken)
                {
                    try { Config.Reload(); }
                    catch (Exception) { reloadBroken = true; }
                }

                bool on = enabledEntry != null && enabledEntry.Value;
                string solo = soloEntry != null ? soloEntry.Value.Trim() : "";

                if (on)
                {
                    string mode = "solo:" + solo;
                    if (mode != lastMode)
                    {
                        Clear(); // mode or names changed, restore everything first
                        lastMode = mode;
                        Logger.LogInfo(solo.Length == 0 ? "Color Map: rainbow mode (all materials)" : "Color Map: solo mode: " + solo);
                    }
                    Run(solo);
                    wasOn = true;
                }
                else if (wasOn)
                {
                    Clear();
                    wasOn = false;
                    lastMode = "";
                    Logger.LogInfo("Color Map: turned off");
                }
            }
            catch (Exception ex)
            {
                Logger.LogError("Color Map failed: " + ex);
            }
        }

        static string GetPath(Transform t)
        {
            return t.parent == null ? t.name : GetPath(t.parent) + "/" + t.name;
        }

        static bool Skip(string path)
        {
            return path.IndexOf("Football Player", StringComparison.Ordinal) >= 0
                || path.IndexOf("Player Models", StringComparison.Ordinal) >= 0
                || path.IndexOf("Sideline Players", StringComparison.Ordinal) >= 0
                || path.IndexOf("Anzu", StringComparison.Ordinal) >= 0
                || path.IndexOf("Jumbotron", StringComparison.Ordinal) >= 0;
        }

        static bool Matches(string matName, string rule)
        {
            if (rule.EndsWith("*"))
            {
                return matName.StartsWith(rule.Substring(0, rule.Length - 1), StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(matName, rule, StringComparison.OrdinalIgnoreCase);
        }

        int IndexOfName(string n)
        {
            for (int i = 0; i < nameCount; i++)
            {
                if (names[i] == n) return i;
            }
            return -1;
        }

        static Color ColorFor(int i)
        {
            float h = (i * 0.618034f) % 1f;
            float s = (i % 2 == 0) ? 1f : 0.55f;
            float v = (i % 3 == 0) ? 1f : 0.8f;
            return Color.HSVToRGB(h, s, v);
        }

        void Paint(Renderer r, int slot, Color c)
        {
            mpb.Clear();
            mpb.SetColor("_BaseColor", c);
            mpb.SetColor("_Color", c);
            mpb.SetTexture("_BaseMap", Texture2D.whiteTexture);
            mpb.SetTexture("_MainTex", Texture2D.whiteTexture);
            r.SetPropertyBlock(mpb, slot);
        }

        void Run(string solo)
        {
            string[] soloNames = new string[MaxSolo];
            int soloCount = 0;
            if (solo.Length > 0)
            {
                string[] parts = solo.Split('|');
                for (int i = 0; i < parts.Length && soloCount < MaxSolo; i++)
                {
                    string p = parts[i].Trim();
                    if (p.Length > 0) soloNames[soloCount++] = p;
                }
            }
            int[] soloHits = new int[MaxSolo];

            touchedCount = 0;

            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (r == null || !r.gameObject.activeInHierarchy) continue;

                string path = GetPath(r.transform);
                if (Skip(path)) continue;

                var mats = r.sharedMaterials;
                bool any = false;

                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || m.shader == null) continue;
                    if (m.shader.name.StartsWith("Axis/Uniforms")) continue;

                    int idx = IndexOfName(m.name);
                    if (idx < 0 && nameCount < MaxNames)
                    {
                        idx = nameCount;
                        names[nameCount++] = m.name;
                        Color lc = ColorFor(idx);
                        Logger.LogInfo("COLORMAP #" + idx + " " + ColorUtility.ToHtmlStringRGB(lc) + "  " + m.name +
                            " | shader=" + m.shader.name + " | e.g. " + path);
                    }

                    if (soloCount == 0)
                    {
                        if (idx < 0) continue;
                        Paint(r, i, ColorFor(idx));
                        any = true;
                    }
                    else
                    {
                        for (int s = 0; s < soloCount; s++)
                        {
                            if (Matches(m.name, soloNames[s]))
                            {
                                Paint(r, i, SoloColor(s));
                                soloHits[s]++;
                                any = true;
                                break;
                            }
                        }
                    }
                }

                if (any && touchedCount < MaxTracked)
                {
                    touched[touchedCount++] = r;
                }
            }

            if (soloCount > 0)
            {
                string msg = "COLORMAP solo hits:";
                for (int s = 0; s < soloCount; s++)
                {
                    msg += " [" + soloNames[s] + " -> " + soloHits[s] + " slot(s)]";
                }
                if (msg != lastHitMsg)
                {
                    lastHitMsg = msg;
                    Logger.LogInfo(msg);
                }
            }
        }

        string lastHitMsg = "";

        void Clear()
        {
            for (int i = 0; i < touchedCount; i++)
            {
                if (touched[i] != null) { var tr = touched[i]; int n = tr.sharedMaterials.Length; for (int k = 0; k < n; k++) { mpb.Clear(); tr.SetPropertyBlock(mpb, k); } }
            }
            touchedCount = 0;
        }
    }
}
