using System;
using BepInEx;
using HarmonyLib;

namespace AnimFix
{
    [BepInPlugin("local.animfix", "AnimFix", "0.2.0")]
    public class AnimFix : BaseUnityPlugin
    {
        static System.Collections.Generic.HashSet<string> logged = new System.Collections.Generic.HashSet<string>();
        static BepInEx.Logging.ManualLogSource Log;

        void Awake()
        {
            Log = Logger;
            var t = AccessTools.TypeByName("ButtonAnimator_Style1");
            if (t == null) { Logger.LogWarning("AnimFix: ButtonAnimator_Style1 not found"); return; }
            var h = new Harmony("local.animfix");
            int n = 0;
            foreach (var m in AccessTools.GetDeclaredMethods(t))
            {
                if (!m.Name.StartsWith("SetTo")) continue;
                h.Patch(m, finalizer: new HarmonyMethod(typeof(AnimFix), nameof(Fin)));
                n++;
            }
            Logger.LogInfo("AnimFix patched " + n + " SetTo* methods");
        }

        static Exception Fin(Exception __exception, System.Reflection.MethodBase __originalMethod)
        {
            if (__exception is NullReferenceException)
            {
                if (logged.Add(__originalMethod.Name)) Log.LogInfo("AnimFix: swallowed NullReferenceException in " + __originalMethod.Name);
                return null;
            }
            return __exception;
        }
    }
}
