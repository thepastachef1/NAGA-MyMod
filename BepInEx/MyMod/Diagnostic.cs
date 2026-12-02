using System;
using Axis;
using HarmonyLib;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;

[HarmonyPatch]
public static class Diagnostic
{
    [HarmonyPostfix]
    [HarmonyPatch(typeof(AnzuLoader), "AnzuLoader_Completed")]
    public static void OnAnzuLoaded(object __instance, AsyncOperationHandle<GameObject> obj)
    {
        if (obj.Status == AsyncOperationStatus.Failed || obj.Result == null)
        {
            Debug.LogError($"[MyMod-Banners] Anzu Addressable FAILED to load on macOS! Exception: {obj.OperationException}");
            return;
        }

        GameObject root = obj.Result;
        Debug.Log($"[MyMod-Banners] Anzu prefab loaded: '{root.name}' (Active: {root.activeInHierarchy})");

        root.SetActive(true);
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        Debug.Log($"[MyMod-Banners] Found {renderers.Length} renderers inside Anzu prefab.");

        foreach (var r in renderers)
        {
            r.gameObject.SetActive(true);
            r.enabled = true;

            if (r.sharedMaterial != null)
            {
                string shaderName = r.sharedMaterial.shader.name;
                Debug.Log($"[MyMod-Banners] Renderer '{r.gameObject.name}' using shader: '{shaderName}'");

                if (shaderName.Contains("Error") || !r.sharedMaterial.shader.isSupported)
                {
                    Shader fallback = Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
                    if (fallback != null)
                    {
                        r.material.shader = fallback;
                        Debug.Log($"[MyMod-Banners] Replaced unsupported shader on '{r.gameObject.name}' with '{fallback.name}'");
                    }
                }
            }
        }
    }
}