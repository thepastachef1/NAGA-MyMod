using System;
using System.Collections.Generic;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.jumbolive", "Jumbo Live", "0.1.0")]
    public class JumboLive : BaseUnityPlugin
    {
        float next = 35f;
        HashSet<string> seen = new HashSet<string>();
        HashSet<string> shadersSeen = new HashSet<string>();

        void Awake()
        {
            Logger.LogInfo("Jumbo Live awake");
        }

        void Update()
        {
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 10f;
            try
            {
                Run();
            }
            catch (Exception ex)
            {
                Logger.LogError("Jumbo Live failed: " + ex);
            }
        }

        void Run()
        {
            foreach (var s in Resources.FindObjectsOfTypeAll<Shader>())
            {
                if (s == null) continue;
                string n = s.name;
                if (n.IndexOf("Anzu", StringComparison.OrdinalIgnoreCase) < 0 &&
                    n.IndexOf("Emissive", StringComparison.OrdinalIgnoreCase) < 0 &&
                    n.IndexOf("Plasma", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!shadersSeen.Add(n)) continue;

                var sb = new StringBuilder();
                int pc = s.GetPropertyCount();
                for (int p = 0; p < pc; p++)
                {
                    ShaderPropertyType ty = s.GetPropertyType(p);
                    sb.Append(s.GetPropertyName(p)).Append('(').Append(ty.ToString()).Append(')');
                    if (ty == ShaderPropertyType.Float || ty == ShaderPropertyType.Range)
                        sb.Append('=').Append(s.GetPropertyDefaultFloatValue(p));
                    if (ty == ShaderPropertyType.Color || ty == ShaderPropertyType.Vector)
                        sb.Append('=').Append(s.GetPropertyDefaultVectorValue(p));
                    sb.Append(" ; ");
                }
                Logger.LogInfo("JLSHADER " + n + " | " + sb.ToString());
            }

            var mpb = new MaterialPropertyBlock();
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                string on = r.gameObject.name;
                if (on.IndexOf("Jumbotron", StringComparison.Ordinal) < 0 &&
                    on.IndexOf("PlasmaTron_Video", StringComparison.Ordinal) < 0) continue;

                string scene = r.gameObject.scene.name;
                var mats = r.sharedMaterials;
                for (int k = 0; k < mats.Length; k++)
                {
                    var m = mats[k];
                    if (m == null || m.shader == null) continue;
                    var sh = m.shader;

                    string key = scene + "|" + on + "|" + k + "|" + m.name + "|" + sh.name;
                    if (!seen.Add(key)) continue;

                    var sb = new StringBuilder();
                    sb.Append("JL ").Append(scene).Append(" | obj=").Append(on).Append(" | slot=").Append(k);
                    sb.Append(" | mat=").Append(m.name).Append(" | shader=").Append(sh.name);
                    sb.Append(" | queue=").Append(m.renderQueue);
                    sb.Append(" | kw=").Append(string.Join(",", m.shaderKeywords)).Append(" | ");

                    r.GetPropertyBlock(mpb, k);

                    int pc = sh.GetPropertyCount();
                    for (int p = 0; p < pc; p++)
                    {
                        ShaderPropertyType ty = sh.GetPropertyType(p);
                        string pn = sh.GetPropertyName(p);
                        sb.Append(pn).Append('=');

                        if (ty == ShaderPropertyType.Texture)
                        {
                            Texture t = m.GetTexture(pn);
                            if (t == null) sb.Append("null");
                            else sb.Append(t.name + " " + t.width + "x" + t.height + (t is RenderTexture ? " RT" : ""));

                            Texture bt = mpb.GetTexture(pn);
                            if (bt != null)
                                sb.Append(" BLOCK:" + bt.name + " " + bt.width + "x" + bt.height + (bt is RenderTexture ? " RT" : ""));
                        }
                        else if (ty == ShaderPropertyType.Color) sb.Append(m.GetColor(pn).ToString());
                        else if (ty == ShaderPropertyType.Float || ty == ShaderPropertyType.Range) sb.Append(m.GetFloat(pn));
                        else if (ty == ShaderPropertyType.Vector) sb.Append(m.GetVector(pn).ToString());

                        sb.Append(" ; ");
                    }

                    Logger.LogInfo(sb.ToString());
                }
            }
        }
    }
}
