using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace HazenMods
{
    // Self-contained plugin. It lives in the same DLL as "My Mod" but registers itself,
    // so nothing in your existing scripts has to change.
    [BepInPlugin("hazen.safeachievements", "Safe Achievements", "1.0.0")]
    public class SafeAchievementsPlugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            var harmony = new Harmony("hazen.safeachievements");
            harmony.PatchAll(typeof(SafeAchievementsPatch));
            Log.LogInfo("EarnAchievement guarded - plays will finish even if Steam isn't initialized");
        }
    }

    // Wraps AchievementManager.EarnAchievement(AchievementName). If Steam isn't initialized,
    // SteamUserStats.SetAchievement throws InvalidOperationException, which used to kill the
    // MatchManager.ResolvePlay coroutine and leave the play hanging. The finalizer swallows
    // that one exception type and lets everything else through.
    [HarmonyPatch(typeof(AchievementManager), "EarnAchievement", new Type[] { typeof(AchievementName) })]
    internal static class SafeAchievementsPatch
    {
        private static bool _warned;

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception is InvalidOperationException)
            {
                if (!_warned)
                {
                    _warned = true;
                    SafeAchievementsPlugin.Log?.LogWarning(
                        "Steam not initialized - achievement skipped (later ones are skipped silently)");
                }
                return null; // suppress: the play keeps resolving
            }
            return __exception; // anything else still surfaces normally
        }
    }
}