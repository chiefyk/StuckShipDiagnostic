// ModConfig.cs -- Stuck Ship Diagnostic
//
// IMPORTANT: Do NOT use Assembly.GetExecutingAssembly().Location to find the
// config file. The Roslyn compiler writes the DLL to the game's Temp folder,
// not the mod folder, so that path will always be wrong.
//
// Instead we use Application.persistentDataPath which Unity resolves to:
//   C:\Users\<name>\AppData\LocalLow\Deep Water Studio\UBOAT
// and build the mod folder path from there.
//
// Config file location:
//   ...\AppData\LocalLow\Deep Water Studio\UBOAT\Mods\StuckShipDiagnostic\config.json

using System;
using System.IO;
using UnityEngine;

namespace StuckShipDiagnostic
{
    internal static class ModConfig
    {
        internal static float StuckThresholdSeconds = 30f;
        internal static float RelogCooldownSeconds  = 60f;
        internal static float SpawnedStuckThreshold = 45f;

        // The folder name must match exactly the folder you created under Mods\
        const string MOD_FOLDER_NAME = "StuckShipDiagnostic";

        static string _configPath;

        internal static string ModFolder =>
            Path.Combine(Application.persistentDataPath, "Mods", MOD_FOLDER_NAME);

        internal static void Load()
        {
            try
            {
                _configPath = Path.Combine(ModFolder, "config.json");

                Debug.Log($"[StuckShipDiag] Config path: {_configPath}");

                if (!File.Exists(_configPath))
                {
                    // Ensure the folder exists (it should, since the mod is loaded from it)
                    Directory.CreateDirectory(ModFolder);
                    WriteDefaults();
                    Debug.Log($"[StuckShipDiag] config.json not found -- created with defaults.");
                    return;
                }

                string json = File.ReadAllText(_configPath);
                StuckThresholdSeconds = ReadFloat(json, "stuckThresholdSeconds", StuckThresholdSeconds);
                RelogCooldownSeconds  = ReadFloat(json, "relogCooldownSeconds",  RelogCooldownSeconds);
                SpawnedStuckThreshold = ReadFloat(json, "spawnedStuckThreshold", SpawnedStuckThreshold);

                Debug.Log($"[StuckShipDiag] Config loaded -- " +
                          $"stuck={StuckThresholdSeconds}s " +
                          $"relog={RelogCooldownSeconds}s " +
                          $"spawnedStuck={SpawnedStuckThreshold}s");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[StuckShipDiag] Config load failed, using defaults: {ex.Message}");
            }
        }

        static void WriteDefaults()
        {
            File.WriteAllText(_configPath,
                "{\n" +
                $"    \"stuckThresholdSeconds\": {StuckThresholdSeconds},\n" +
                $"    \"relogCooldownSeconds\": {RelogCooldownSeconds},\n" +
                $"    \"spawnedStuckThreshold\": {SpawnedStuckThreshold}\n" +
                "}\n");
        }

        static float ReadFloat(string json, string key, float fallback)
        {
            try
            {
                string needle = $"\"{key}\"";
                int ki = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                if (ki < 0) return fallback;
                int colon = json.IndexOf(':', ki + needle.Length);
                if (colon < 0) return fallback;
                int comma = json.IndexOf(',', colon);
                int brace = json.IndexOf('}', colon);
                int end   = (comma >= 0 && comma < brace) ? comma : brace;
                if (end < 0) return fallback;
                string val = json.Substring(colon + 1, end - colon - 1).Trim();
                return float.TryParse(val,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out float result) ? result : fallback;
            }
            catch { return fallback; }
        }
    }
}
