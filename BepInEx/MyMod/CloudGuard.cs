using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace HazenMods
{
    // Turns off the game's volumetric clouds render pass.
    // On the Intel Iris Plus 655 the clouds pass gets a missing texture, the render graph
    // aborts mid-frame, and Metal kills the game (MTLReportFailure in
    // renderCommandEncoderWithDescriptor). Skipping the pass means it's never recorded,
    // so there's nothing to fail. Cost: no volumetric clouds in the sky.
    [BepInPlugin("hazen.cloudguard", "Cloud Guard", "1.0.0")]
    public class CloudGuardPlugin : BaseUnityPlugin
    {
        private const string CloudTypeName = "VolumetricCloudsURP";

        private ConfigEntry<bool> _disableClouds;
        private Harmony _harmony;
        private bool _patched;

        private void Awake()
        {
            _disableClouds = Config.Bind("Cloud Guard", "DisableVolumetricClouds", true,
                "Skip the volumetric clouds render pass (it crashes the game on this Mac's GPU). " +
                "Set to false to get clouds back.");

            if (!_disableClouds.Value)
            {
                Logger.LogInfo("Cloud Guard: off - volumetric clouds left alone");
                return;
            }

            _harmony = new Harmony("hazen.cloudguard");

            // The clouds code lives in its own assembly, which may load after this plugin.
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (TryPatch(asm)) break;
            }

            if (!_patched)
                Logger.LogInfo("Cloud Guard: clouds code not loaded yet - will patch it when it loads");
        }

        private void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            if (!_patched) TryPatch(args.LoadedAssembly);
        }

        private bool TryPatch(Assembly asm)
        {
            Type cloudType;
            try { cloudType = asm.GetType(CloudTypeName, false); }
            catch { return false; }
            if (cloudType == null) return false;

            MethodInfo addPasses = AccessTools.Method(cloudType, "AddRenderPasses");
            if (addPasses == null || addPasses.DeclaringType != cloudType)
            {
                Logger.LogWarning($"Cloud Guard: found {CloudTypeName} but not its AddRenderPasses method - clouds NOT disabled");
                return false;
            }

            _harmony.Patch(addPasses, prefix: new HarmonyMethod(typeof(CloudGuardPlugin), nameof(SkipCloudPass)));
            _patched = true;
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            Logger.LogInfo($"Cloud Guard: volumetric clouds turned off ({CloudTypeName}.AddRenderPasses in {asm.GetName().Name})");
            return true;
        }

        // Returning false skips the original: the clouds pass is never added to the frame.
        private static bool SkipCloudPass() => false;
    }
}
