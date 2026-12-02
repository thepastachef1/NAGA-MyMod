using System;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;

[BepInPlugin("com.hazenpolsonetti.mymod", "My Mod", "1.0.0")]
public class Plugin : BaseUnityPlugin
{
    private void Awake()
    {
        Logger.LogInfo("MyMod initialized. Applying camera arc-lock tracker...");

        var harmony = new Harmony("com.hazenpolsonetti.mymod");
        harmony.PatchAll();
        
        Logger.LogInfo("Camera tracker patches applied successfully!");
    }
}

// Runtime tracker attached to the main camera to maintain angle during air plays/kicks
public class CameraLockTracker : MonoBehaviour
{
    private Vector3 lockedRotation;
    private bool isLocked = false;
    private Transform ballTransform;

    void LateUpdate()
    {
        Camera cam = Camera.main;
        if (cam == null) return;

        // Locate the football in the scene if not already cached
        if (ballTransform == null)
        {
            GameObject ballObj = GameObject.FindWithTag("Ball") ?? GameObject.Find("Football");
            if (ballObj != null)
            {
                ballTransform = ballObj.transform;
            }
        }

        if (ballTransform != null)
        {
            // Detect when the ball is kicked into the air or thrown (height threshold)
            if (ballTransform.position.y > 1.5f)
            {
                if (!isLocked)
                {
                    // Capture the exact camera angle right before/as it goes airborne
                    lockedRotation = cam.transform.eulerAngles;
                    isLocked = true;
                }

                // Force the camera to maintain the locked pre-play/pre-kick rotation angle
                cam.transform.eulerAngles = lockedRotation;
            }
            else
            {
                // Reset lock when the ball lands or play resets
                isLocked = false;
            }
        }
    }
}

[HarmonyPatch]
[HarmonyPriority(Priority.Last)]
public class CameraInitializerPatch
{
    static MethodBase TargetMethod()
    {
        Type switcherType = AccessTools.TypeByName("Axis.Cameras.CameraViewSwitcher");
        if (switcherType != null)
        {
            return AccessTools.Method(switcherType, "Start");
        }
        return null;
    }

    private static void Postfix()
    {
        // Automatically attach our tracker script to the main camera when the view switcher initializes
        Camera cam = Camera.main;
        if (cam != null && cam.gameObject.GetComponent<CameraLockTracker>() == null)
        {
            cam.gameObject.AddComponent<CameraLockTracker>();
        }
    }
}