using System;
using BepInEx;
using UnityEngine;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.jumbotrondump", "Jumbotron Dump", "0.2.0")]
    public class JumbotronDump : BaseUnityPlugin
    {
        // change these if the text direction is wrong, then rebuild
        const bool FlipX = true;   // mirror left-right
        const bool FlipY = false;  // flip top-bottom

        float nextPass = 20f;
        int passCount = 0;
        string lastDonor = "";

        void Update()
        {
            if (Time.realtimeSinceStartup < nextPass) return;
            nextPass = Time.realtimeSinceStartup + 10f;
            passCount++;

            try
            {
                Fix();
            }
            catch (Exception ex)
            {
                Logger.LogError("JUMBO pass failed: " + ex);
            }
        }

        static string TexInfo(Texture t)
        {
            return t == null ? "null" : (t.name + " " + t.width + "x" + t.height);
        }

        static bool IsNeOrNw(string n)
        {
            return n.StartsWith("NE Jumbotron") || n.StartsWith("NW Jumbotron");
        }

        // returns the shader the working screens use, or a fallback
        Shader FindDonor(out string how)
        {
            // 1) a working NE/NW jumbotron in this stadium (Denver)
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                if (!IsNeOrNw(r.gameObject.name)) continue;
                if (r.sharedMaterial == null || r.sharedMaterial.shader == null) continue;
                how = "from " + r.gameObject.name;
                return r.sharedMaterial.shader;
            }

            // 2) any loaded shader with "Emissive" in its name
            foreach (var s in Resources.FindObjectsOfTypeAll<Shader>())
            {
                if (s != null && s.name.IndexOf("Emissive", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    how = "loaded Emissive shader";
                    return s;
                }
            }

            // 3) plain unlit
            Shader u = Shader.Find("Universal Render Pipeline/Unlit");
            how = "fallback URP Unlit";
            return u;
        }

        void Fix()
        {
            string how;
            Shader donor = FindDonor(out how);
            if (donor == null)
            {
                Logger.LogInfo("JUMBO pass " + passCount + ": no donor shader found");
                return;
            }

            string donorDesc = donor.name + " (" + how + ")";
            if (donorDesc != lastDonor)
            {
                lastDonor = donorDesc;
                Logger.LogInfo("JUMBO donor shader = " + donorDesc);
            }

            int targets = 0, changed = 0;

            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                string n = r.gameObject.name;
                if (n.IndexOf("Jumbotron", StringComparison.Ordinal) < 0) continue;
                if (IsNeOrNw(n)) continue;
                if (r.sharedMaterial == null) continue;

                targets++;

                var m = r.material; // per-renderer copy
                if (m.shader != donor)
                {
                    m.shader = donor;
                    changed++;
                    Logger.LogInfo("JUMBO " + n + ": shader swapped");
                }
                m.mainTextureScale = Vector2.one;
                m.mainTextureOffset = Vector2.zero;

                var mpb = new MaterialPropertyBlock();
                r.GetPropertyBlock(mpb);
                Texture pbTex = mpb.GetTexture("_MainTex");
                Texture matTex = m.mainTexture;

                // prefer the property block texture, since it overrides the material
                Texture target = pbTex != null ? pbTex : matTex;
                if (target == null) continue;
                if (target.name.EndsWith("_flipped")) continue; // already done

                var rt = new RenderTexture(target.width, target.height, 0, RenderTextureFormat.ARGB32);
                rt.name = target.name + "_flipped";
                rt.filterMode = target.filterMode;
                rt.wrapMode = TextureWrapMode.Clamp;
                rt.Create();

                Vector2 scale = new Vector2(FlipX ? -1f : 1f, FlipY ? -1f : 1f);
                Vector2 offset = new Vector2(FlipX ? 1f : 0f, FlipY ? 1f : 0f);
                Graphics.Blit(target, rt, scale, offset);

                // set both property names so Emissive and URP Unlit both work
                mpb.SetTexture("_MainTex", rt);
                mpb.SetTexture("_BaseMap", rt);
                r.SetPropertyBlock(mpb);
                changed++;

                Logger.LogInfo("JUMBO " + n + ": flipped texture -> " + TexInfo(rt) +
                    " (source " + TexInfo(target) + ", from " + (pbTex != null ? "property block" : "material") + ")");
            }

            if (passCount % 6 == 1 || changed > 0)
            {
                Logger.LogInfo("JUMBO pass " + passCount + " t=" + (int)Time.realtimeSinceStartup +
                    "s targets=" + targets + " changed=" + changed);
            }
        }
    }
}