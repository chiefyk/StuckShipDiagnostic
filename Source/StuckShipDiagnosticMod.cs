// =============================================================================
// Stuck Ship Diagnostic  (Version 1 -- Log-only)
// Drop the Source\ folder + Manifest.json + config.json into your mod folder.
// The game's built-in Roslyn compiler will compile this at startup.
// Check output_log.txt for [StuckShipDiag] lines.
// =============================================================================
//
// TWO STUCK-SHIP SCENARIOS MONITORED:
//
// SCENARIO A -- UNSPAWNED (map travel, SpawnState.NotSpawned)
//   Groups move via a date-listener scheduler. If isListenerAdded drops to
//   false while route.Count > 0 and velocity > 0, the group is frozen forever.
//
// SCENARIO B -- SPAWNED (3D encounter, SpawnState.Spawned)
//   A vanilla/UBE bug (GroupSpawner.RandomizeNextTarget NullRef) leaves groups
//   in the 3D world with no movement orders. These appear as warships/convoys
//   sitting motionless in open water.
// =============================================================================

using System;
using System.Collections.Generic;
using HarmonyLib;
using UBOAT.Game;
using UBOAT.Game.Core.Serialization;
using UBOAT.Game.Sandbox;
using UnityEngine;

namespace StuckShipDiagnostic
{
    // -------------------------------------------------------------------------
    // Entry point
    // -------------------------------------------------------------------------
    [NonSerializedInGameState]
    public class ModLoader : IUserMod
    {
        public void OnLoaded()
        {
            Debug.Log("[StuckShipDiag] OnLoaded() called.");

            try
            {
                ModConfig.Load();

                var harmony = new Harmony("com.yourname.stuckshipdiagnostic");
                harmony.PatchAll(typeof(ModLoader).Assembly);

                Debug.Log("[StuckShipDiag] *** FULLY LOADED *** Watching for stuck groups. " +
                          $"Thresholds: unspawned={ModConfig.StuckThresholdSeconds}s " +
                          $"spawned={ModConfig.SpawnedStuckThreshold}s");
            }
            catch (Exception e)
            {
                Debug.LogError("[StuckShipDiag] Load FAILED:");
                Debug.LogException(e);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Private field accessors -- lazy so a bad field name gives a clear error
    // -------------------------------------------------------------------------
    internal static class FieldRefs
    {
        static AccessTools.FieldRef<SandboxMobileGroup, float>   _velocity;
        static AccessTools.FieldRef<SandboxMobileGroup, float>   _maxVelocity;
        static AccessTools.FieldRef<SandboxMobileGroup, float>   _ctd;
        static AccessTools.FieldRef<SandboxMobileGroup, Vector2> _ct;
        static AccessTools.FieldRef<SandboxMobileGroup, bool>    _listener;

        static T SafeGet<T>(ref AccessTools.FieldRef<SandboxMobileGroup, T> f,
                            string name, SandboxMobileGroup g, T fallback)
        {
            try
            {
                if (f == null)
                    f = AccessTools.FieldRefAccess<SandboxMobileGroup, T>(name);
                return f(g);
            }
            catch { return fallback; }
        }

        internal static float   GetVelocity        (SandboxMobileGroup g) => SafeGet(ref _velocity,    "velocity",              g, -1f);
        internal static float   GetMaxVelocity      (SandboxMobileGroup g) => SafeGet(ref _maxVelocity, "maxVelocity",           g, -1f);
        internal static float   GetCurrentTargetDist(SandboxMobileGroup g) => SafeGet(ref _ctd,         "currentTargetDistance", g, -1f);
        internal static bool    GetListenerAdded    (SandboxMobileGroup g) => SafeGet(ref _listener,    "isListenerAdded",       g, false);
        internal static Vector2 GetCurrentTarget    (SandboxMobileGroup g) => SafeGet(ref _ct,          "currentTarget",         g, Vector2.zero);
    }

    // -------------------------------------------------------------------------
    // Per-group stationary tracker (wall-clock time)
    // -------------------------------------------------------------------------
    internal static class GroupTracker
    {
        struct Entry { public float since, lastLog; }
        static readonly Dictionary<int, Entry>  _d    = new Dictionary<int, Entry>();
        static readonly Dictionary<int, string> _desc = new Dictionary<int, string>();

        internal static void Tick(int id, string name, string desc, bool stuck,
                                  float threshold, string scenario, string info)
        {
            float now = Time.time;
            _d.TryGetValue(id, out Entry e);

            if (!stuck)
            {
                if (e.since > 0f)
                {
                    Debug.Log($"[StuckShipDiag] \"{name}\" resumed movement -- resetting.");
                    _d.Remove(id);
                    _desc.Remove(id);
                }
                return;
            }

            // Cache description on first encounter so it's available even if
            // the group state changes by the time we log.
            if (!_desc.ContainsKey(id)) _desc[id] = desc;

            if (e.since <= 0f) { e.since = now; _d[id] = e; return; }

            float stuckFor = now - e.since;
            if (stuckFor < threshold) return;
            if (e.lastLog > 0f && now - e.lastLog < ModConfig.RelogCooldownSeconds) return;

            string cachedDesc;
            _desc.TryGetValue(id, out cachedDesc);
            Debug.Log($"[StuckShipDiag] *** STUCK [{scenario}] *** \"{name}\" (ID={id}) [{cachedDesc ?? "?"}] " +
                      $"for {stuckFor:F0}s | {info}");
            e.lastLog = now;
            _d[id] = e;
        }

        internal static void Remove(int id)
        {
            _d.Remove(id);
            _desc.Remove(id);
        }

        // Build a compact group description from the instance.
        // Called at first detection; result is cached so it survives state changes.
        internal static string BuildDesc(SandboxMobileGroup g)
        {
            try
            {
                string country = g.Country?.ToString() ?? "?";
                string type = "?";
                int count = g.Entities.Count;
                if (count > 0 && g.Entities[0].Blueprint != null)
                    type = g.Entities[0].Blueprint.Type?.Name ?? "?";
                return $"{country} / {type} x{count}";
            }
            catch { return "?"; }
        }
    }

    // -------------------------------------------------------------------------
    // PATCH A -- Unspawned groups (map travel layer)
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(SandboxMobileGroup), "UpdateGroup")]
    static class Patch_UnspawnedGroups
    {
        [HarmonyPostfix]
        static void Postfix(SandboxMobileGroup __instance)
        {
            try
            {
                if (__instance.SpawnState != SpawnState.NotSpawned) return;
                if (__instance.Escapers) return;

                int id = __instance.GetInstanceID();

                if (__instance.Route == null || __instance.Route.Count == 0) return;

                float vel          = FieldRefs.GetVelocity(__instance);
                bool  listenerGone = vel > 0f && !FieldRefs.GetListenerAdded(__instance);
                bool  velBad       = vel <= 0f;
                bool  stuck        = listenerGone || velBad;

                if (!stuck) { GroupTracker.Tick(id, __instance.Name, "", false, 0, "", ""); return; }

                string scenario = listenerGone ? "A:SchedulerDropped" : "A:VelocityZero";
                string nextWp   = "?";
                try { if (__instance.Route.Count > 0) nextWp = __instance.Route[0].ToString("F2"); } catch { }

                string info =
                    $"vel={vel:F6} maxVel={FieldRefs.GetMaxVelocity(__instance):F6} " +
                    $"listenerAdded={FieldRefs.GetListenerAdded(__instance)} " +
                    $"ctd={FieldRefs.GetCurrentTargetDist(__instance):F2} " +
                    $"route.Count={__instance.Route.Count} nextWP={nextWp} " +
                    $"pos={__instance.Position}";

                GroupTracker.Tick(id, __instance.Name,
                                  GroupTracker.BuildDesc(__instance), true,
                                  ModConfig.StuckThresholdSeconds, scenario, info);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StuckShipDiag] Patch_UnspawnedGroups: {ex.Message}");
            }
        }
    }

    // -------------------------------------------------------------------------
    // PATCH B -- Spawned groups (3D encounter layer)
    // Catches warship groups that entered 3D space but received no movement
    // orders (e.g. due to GroupSpawner.RandomizeNextTarget NullRef bug).
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(SandboxMobileGroup), "UpdateGroup")]
    static class Patch_SpawnedGroups
    {
        static readonly Dictionary<int, float> _lastMoving = new Dictionary<int, float>();

        [HarmonyPostfix]
        static void Postfix(SandboxMobileGroup __instance)
        {
            try
            {
                var state = __instance.SpawnState;
                if (state != SpawnState.Spawned && state != SpawnState.Spawning) return;
                if (__instance is SandboxPlayerWolfpack) return;
                if (__instance.Escapers) return;

                float vel = __instance.Velocity;
                int   id  = __instance.GetInstanceID();
                float now = Time.time;

                if (vel > 0.001f)
                {
                    _lastMoving[id] = now;
                    GroupTracker.Remove(id);
                    return;
                }

                if (!_lastMoving.TryGetValue(id, out float lastMoved))
                {
                    _lastMoving[id] = now;
                    return;
                }

                bool stuck = (now - lastMoved) >= ModConfig.SpawnedStuckThreshold;
                string info = $"vel={vel:F4} stationary_for={(now - lastMoved):F0}s pos={__instance.Position}";

                GroupTracker.Tick(id, __instance.Name,
                                  GroupTracker.BuildDesc(__instance), stuck,
                                  ModConfig.SpawnedStuckThreshold, "B:SpawnedNoMovement", info);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StuckShipDiag] Patch_SpawnedGroups: {ex.Message}");
            }
        }
    }

    // -------------------------------------------------------------------------
    // Cleanup on destroy
    // -------------------------------------------------------------------------
    [HarmonyPatch(typeof(SandboxMobileGroup), "OnDestroy")]
    static class Patch_OnDestroy
    {
        [HarmonyPostfix]
        static void Postfix(SandboxMobileGroup __instance) =>
            GroupTracker.Remove(__instance.GetInstanceID());
    }
}
