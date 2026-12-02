using System;
using System.Text;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.stadiumcatalog", "Stadium Catalog", "0.1.0")]
    public class StadiumCatalog : BaseUnityPlugin
    {
        float nextScan = 25f;
        string seen = "\n"; // "root;material" pairs already logged

        void Awake()
        {
            Logger.LogInfo("Stadium Catalog awake");
        }

        void Update()
        {
            if (Time.realtimeSinceStartup < nextScan) return;
            nextScan = Time.realtimeSinceStartup + 10f;
            try
            {
                Scan();
            }
            catch (Exception ex)
            {
                Logger.LogError("PART scan failed: " + ex);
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
                || path.IndexOf("Referees", StringComparison.Ordinal) >= 0
                || path.IndexOf("Chain Gang", StringComparison.Ordinal) >= 0
                || path.IndexOf("World Space GUI", StringComparison.Ordinal) >= 0
                || path.IndexOf("Managers", StringComparison.Ordinal) >= 0;
        }

        void Scan()
        {
            int fresh = 0;

            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (r == null || !r.gameObject.activeInHierarchy) continue;

                string path = GetPath(r.transform);
                if (Skip(path)) continue;

                int slash = path.IndexOf('/');
                string root = r.gameObject.scene.name;

                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.shader == null) continue;

                    string key = root + ";" + m.name;
                    if (seen.IndexOf("\n" + key + "\n", StringComparison.Ordinal) >= 0) continue;
                    seen += key + "\n";
                    fresh++;

                    var sh = m.shader;

                    var col = new StringBuilder();
                    if (m.HasProperty("_BaseColor"))
                        col.Append("_BaseColor=#").Append(ColorUtility.ToHtmlStringRGB(m.GetColor("_BaseColor"))).Append(' ');
                    if (m.HasProperty("_Color"))
                        col.Append("_Color=#").Append(ColorUtility.ToHtmlStringRGB(m.GetColor("_Color"))).Append(' ');

                    var tex = new StringBuilder();
                    int pc = sh.GetPropertyCount();
                    for (int i = 0; i < pc; i++)
                    {
                        if (sh.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Texture) continue;
                        string pn = sh.GetPropertyName(i);
                        Texture t = m.GetTexture(pn);
                        if (t == null) continue;
                        tex.Append(pn).Append('=').Append(t.name).Append(' ')
                           .Append(t.width).Append('x').Append(t.height).Append("  ");
                    }

                    Logger.LogInfo("PART " + root + " | " + m.name + " | shader=" + sh.name +
                        " | " + col + "| tex: " + tex + "| e.g. " + path);
                }
            }

            if (fresh > 0)
            {
                Logger.LogInfo("PART scan t=" + (int)Time.realtimeSinceStartup + "s new=" + fresh);
            }
        }
    }
}
