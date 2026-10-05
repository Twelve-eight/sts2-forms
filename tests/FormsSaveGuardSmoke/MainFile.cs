using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;

namespace FormsSaveGuardSmoke;

/// <summary>
/// TEST-ONLY entry point for the FormsSaveGuardSmoke carrier mod.
///
/// It owns exactly one Harmony patch: the NGame._Ready postfix that starts the save-guard smoke
/// runner. The initializer scans only THIS assembly (never Forms.dll, never Spire1.dll) and
/// verifies that the NGame._Ready patch really landed.
///
/// Failure is deliberately NOT swallowed: a failed scan or a missing NGame._Ready patch is logged
/// at Error level and published through <see cref="PatchesHealthy"/> / <see cref="LastPatchFailure"/>
/// so the smoke evidence can report it instead of silently doing nothing.
/// </summary>
[ModInitializer(nameof(Initialize))]
public partial class MainFile : Node
{
    public const string ModId = "FormsSaveGuardSmoke";

    // Fully qualified on purpose: both Godot and MegaCrit.Sts2.Core.Logging declare `Logger`.
    public static MegaCrit.Sts2.Core.Logging.Logger Logger { get; } =
        new(ModId, MegaCrit.Sts2.Core.Logging.LogType.Generic);

    private static readonly object PhaseLock = new();
    private static Harmony? _harmony;
    private static bool _patchesInstalled;
    private static bool _patchesHealthy;

    /// <summary>True only when the NGame._Ready carrier patch was verified installed.</summary>
    public static bool PatchesHealthy
    {
        get
        {
            lock (PhaseLock)
            {
                return _patchesInstalled && _patchesHealthy;
            }
        }
    }

    public static string? LastPatchFailure { get; private set; }

    public static void Initialize()
    {
        try
        {
            InstallOwnPatches();
        }
        catch (Exception e)
        {
            // Never swallow: record and log the real failure.
            LastPatchFailure = "Harmony patch scan threw " + e.GetType().Name + ": " + e.Message;
            Logger.Error("[FormsSaveGuardSmoke] " + LastPatchFailure);
            lock (PhaseLock)
            {
                _patchesInstalled = false;
                _patchesHealthy = false;
            }
        }
    }

    /// <summary>
    /// Scans only this test assembly for class-level [HarmonyPatch] types, then verifies the
    /// NGame._Ready carrier patch is present. Any failure rolls the owner back and is reported.
    /// </summary>
    private static void InstallOwnPatches()
    {
        lock (PhaseLock)
        {
            if (_patchesInstalled)
                return;

            var harmony = new Harmony(ModId);
            var failures = new List<string>();
            foreach (Type type in typeof(MainFile).Assembly.GetTypes())
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0)
                    continue;
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception e)
                {
                    failures.Add(type.Name + ": " + e.Message);
                    Logger.Error("[FormsSaveGuardSmoke] Harmony patch " + type.Name + " failed: " + e.Message);
                }
            }

            if (failures.Count != 0)
            {
                try
                {
                    harmony.UnpatchAll(ModId);
                }
                catch (Exception rollbackError)
                {
                    Logger.Error("[FormsSaveGuardSmoke] Harmony rollback failed: " + rollbackError.Message);
                }

                _harmony = null;
                _patchesInstalled = false;
                _patchesHealthy = false;
                LastPatchFailure = failures.Count + " patch class(es) failed: " + string.Join("; ", failures);
                Logger.Error("[FormsSaveGuardSmoke] " + LastPatchFailure);
                return;
            }

            // Verify the one patch this carrier actually depends on. A green scan that did not
            // install the NGame._Ready postfix must fail closed, not silently pass.
            MethodInfo? ready = AccessTools.Method(typeof(NGame), nameof(NGame._Ready));
            var info = ready == null ? null : Harmony.GetPatchInfo(ready);
            bool carrierInstalled = info != null
                && info.Postfixes.Any(patch => patch.owner == ModId);
            if (!carrierInstalled)
            {
                try
                {
                    harmony.UnpatchAll(ModId);
                }
                catch (Exception rollbackError)
                {
                    Logger.Error("[FormsSaveGuardSmoke] Harmony rollback failed: " + rollbackError.Message);
                }

                _harmony = null;
                _patchesInstalled = false;
                _patchesHealthy = false;
                LastPatchFailure = "NGame._Ready carrier postfix was not installed (owner " + ModId + ")";
                Logger.Error("[FormsSaveGuardSmoke] " + LastPatchFailure);
                return;
            }

            _harmony = harmony;
            _patchesInstalled = true;
            _patchesHealthy = true;
            LastPatchFailure = null;
        }
    }

    /// <summary>Explicit teardown of this carrier's own patch. Idempotent.</summary>
    public static void Shutdown()
    {
        lock (PhaseLock)
        {
            try
            {
                _harmony?.UnpatchAll(ModId);
            }
            catch (Exception e)
            {
                Logger.Error("[FormsSaveGuardSmoke] own patch removal failed: " + e.Message);
            }

            _harmony = null;
            _patchesInstalled = false;
            _patchesHealthy = false;
        }
    }
}