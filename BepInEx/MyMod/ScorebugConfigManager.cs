using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public class ScorebugConfigManager
{
    // Path to your configuration file
    private string configFilePath;

    // Supported networks dictionary for fast validation
    private static readonly HashSet<string> SupportedNetworks = new HashSet<string>
    {
        "CBS",
        "FOX",
        "NBC",
        "ESPN"
    };

    public ScorebugConfigManager(string path)
    {
        configFilePath = path;
    }

    /// <summary>
    /// Reads the config file and returns a dictionary of settings.
    /// </summary>
    public Dictionary<string, string> LoadConfigFile()
    {
        var configData = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(configFilePath))
        {
            Debug.LogWarning($"[ScorebugMod] Config file not found at {configFilePath}. Using default CBS settings.");
            return configData; // Will be empty, triggering full fallbacks
        }

        try
        {
            string[] lines = File.ReadAllLines(configFilePath);
            foreach (string line in lines)
            {
                // Trim whitespace and ignore comments or empty lines
                string trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#") || trimmed.StartsWith("//"))
                    continue;

                int splitIndex = trimmed.IndexOf('=');
                if (splitIndex > 0)
                {
                    string key = trimmed.Substring(0, splitIndex).Trim().ToLower();
                    string value = trimmed.Substring(splitIndex + 1).Trim();
                    configData[key] = value;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[ScorebugMod] Failed to read config file: {ex.Message}");
        }

        return configData;
    }

    /// <summary>
    /// Retrieves the active network style with automatic CBS fallback.
    /// </summary>
    public string GetActiveNetwork(Dictionary<string, string> configData)
    {
        // Check if the network_style key exists in the parsed config
        if (configData.TryGetValue("network_style", out string rawNetwork))
        {
            string normalizedNetwork = rawNetwork.Trim().ToUpper();

            // Validate against supported networks list
            if (SupportedNetworks.Contains(normalizedNetwork))
            {
                Debug.Log($"[ScorebugMod] Broadcast style loaded: {normalizedNetwork}");
                return normalizedNetwork;
            }
            else
            {
                Debug.LogWarning($"[ScorebugMod] Unrecognized network style '{rawNetwork}' specified in config. Defaulting to CBS fallback.");
            }
        }
        else
        {
            Debug.Log("[ScorebugMod] 'network_style' key missing from config. Applying CBS fallback.");
        }

        // Ultimate Fallback Return
        return "CBS";
    }

    /// <summary>
    /// Helper method to fetch a specific configuration value with a default fallback.
    /// </summary>
    public string GetConfigValue(Dictionary<string, string> configData, string key, string defaultValue)
    {
        if (configData.TryGetValue(key.ToLower(), out string value))
        {
            return value;
        }
        return defaultValue;
    }
}