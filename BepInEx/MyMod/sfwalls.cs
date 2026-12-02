using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MyMod
{
    [BepInPlugin("hazen.mymod.sfwalls", "SF Walls", "0.1.0")]
    public class SfWalls : BaseUnityPlugin
    {
        HashSet<Renderer> hidden = new HashSet<Renderer>();
        readonly Pacer pacer = new Pacer(20f, 0.3f);
        readonly Sliced job = new Sliced(1.5);
        bool sf;

        // Only does anything in the San Francisco stadium. Whether SF is loaded is worked out cheaply
        // (scene name, then the top few levels of the stadium scene) instead of scanning every Transform in the game.
        void Update()
        {
            try
            {
                if (job.Busy) { job.Step(); return; }
                if (!pacer.Due()) return;
                if (pacer.InBurst || sf || hidden.Count > 0) sf = DetectSf();
                if (sf) job.Begin(HideIter());
                else if (hidden.Count > 0) RestoreAll();
            }
            catch (Exception ex)
            {
                job.Cancel();
                Logger.LogError("SFWALLS failed: " + ex);
            }
        }

        static bool IsSfName(Transform t)
        {
            return t != null && t.gameObject.activeInHierarchy && t.name.StartsWith("San Francisco Stadium");
        }

        static bool DetectSf()
        {
            if (SceneGate.AnyLoaded("San Francisco")) return true;
            int n = SceneManager.sceneCount;
            for (int i = 0; i < n; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                if (!sc.isLoaded || sc.name == null || !sc.name.StartsWith("Stadium - ")) continue;
                GameObject[] roots = sc.GetRootGameObjects();
                for (int a = 0; a < roots.Length; a++)
                {
                    Transform t0 = roots[a].transform;
                    if (IsSfName(t0)) return true;
                    for (int b = 0; b < t0.childCount; b++)
                    {
                        Transform t1 = t0.GetChild(b);
                        if (IsSfName(t1)) return true;
                        for (int c = 0; c < t1.childCount; c++)
                            if (IsSfName(t1.GetChild(c))) return true;
                    }
                }
            }
            return false;
        }

        static bool UnderAnzu(Transform t)
        {
            for (Transform p = t; p != null; p = p.parent)
                if (p.name.StartsWith("Anzu Ad")) return true;
            return false;
        }

        IEnumerator HideIter()
        {
            Renderer[] all = Resources.FindObjectsOfTypeAll<Renderer>();
            for (int i = 0; i < all.Length; i++)
            {
                if ((i & 31) == 0) yield return null;
                var r = all[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                string sc = r.gameObject.scene.name;
                if (sc == null || !sc.StartsWith("Stadium - ")) continue;
                if (r.gameObject.name.IndexOf("Lower Wall", StringComparison.Ordinal) < 0) continue;
                if (!UnderAnzu(r.transform)) continue;
                r.enabled = false;
                if (hidden.Add(r) && hidden.Count <= 40)
                    Logger.LogInfo("SFWALLS hid " + r.gameObject.name);
            }
        }

        void RestoreAll()
        {
            foreach (var r in hidden) if (r != null) r.enabled = true;
            hidden.Clear();
            Logger.LogInfo("SFWALLS restored boards");
        }
    }
}
