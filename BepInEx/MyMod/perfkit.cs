using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MyMod
{
    // Shared helpers so the stadium mods stop scanning the whole scene every 2-3 seconds.
    // SceneGate  = knows when the set of loaded scenes changes (a stadium loads / unloads).
    // Pacer      = "scan soon after a scene change (2 s, 5 s, 12 s), then only every N seconds".
    // Sliced     = runs a scan a little each frame (about 1.5 ms) instead of all in one frame.
    internal static class SceneGate
    {
        static int ver, lastFrame = -1;
        static string sig = "";
        static float nextChk;
        static readonly Dictionary<string, bool> anyCache = new Dictionary<string, bool>();

        public static int Version()
        {
            int f = Time.frameCount;
            if (f != lastFrame)
            {
                lastFrame = f;
                float now = Time.realtimeSinceStartup;
                if (now >= nextChk)
                {
                    nextChk = now + 0.5f;
                    string s = Sig();
                    if (s != sig) { sig = s; ver++; anyCache.Clear(); }
                }
            }
            return ver;
        }

        static string Sig()
        {
            StringBuilder sb = new StringBuilder();
            int n = SceneManager.sceneCount;
            for (int i = 0; i < n; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                sb.Append(sc.name).Append(sc.isLoaded ? '+' : '-').Append('|');
            }
            return sb.ToString();
        }

        // true when a loaded scene's name contains the text
        public static bool AnyLoaded(string text)
        {
            Version();
            bool r;
            if (anyCache.TryGetValue(text, out r)) return r;
            r = false;
            int n = SceneManager.sceneCount;
            for (int i = 0; i < n; i++)
            {
                Scene sc = SceneManager.GetSceneAt(i);
                if (sc.isLoaded && sc.name != null && sc.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) { r = true; break; }
            }
            anyCache[text] = r;
            return r;
        }
    }

    internal sealed class Pacer
    {
        static readonly float[] burst = new float[] { 2f, 5f, 12f };
        readonly float slow, offset;
        int seen = -1, step;
        float next;
        public bool InBurst;

        public Pacer(float slowSeconds, float startOffset) { slow = slowSeconds; offset = startOffset; }

        // run a scan on the very next Due() call
        public void Poke() { next = 0f; }

        public bool Due()
        {
            float now = Time.realtimeSinceStartup;
            int v = SceneGate.Version();
            if (v != seen) { seen = v; step = 0; next = now + burst[0] + offset; InBurst = true; return false; }
            if (now < next) return false;
            step++;
            InBurst = step < burst.Length;
            next = now + (InBurst ? burst[step] - burst[step - 1] : slow);
            return true;
        }
    }

    internal sealed class Sliced
    {
        IEnumerator it;
        readonly double budgetMs;
        public Sliced(double ms) { budgetMs = ms; }
        public bool Busy { get { return it != null; } }
        public void Begin(IEnumerator e) { it = e; }
        public void Cancel() { it = null; }

        public void Step()
        {
            if (it == null) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                while (it.MoveNext())
                    if ((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency >= budgetMs) return;
                it = null;
            }
            catch (Exception) { it = null; throw; }
        }
    }
}
