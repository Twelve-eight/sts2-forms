using System;
using System.Collections.Generic;
using BaseLib.Patches.Localization;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace Forms.FormsCode;

/// <summary>
/// Standalone Forms entry point. Owns its own initializer, SimpleLoc registration and
/// assembly-local Harmony patch scan; it does not depend on Spire1's MainFile.
///
/// The Watcher bridge is optional and reflection-only. When Watcher is absent the modifier is not
/// offered and the bridge stays Retryable; nothing here throws into the ordinary mod-load path.
///
/// Lifecycle rule (round3): this owner publishes a hard unavailable state when its own patch scan
/// is not fully successful, so a half-installed Forms can never publish a Bound bridge.
/// The process-lifetime FormStanceSafetyGuard is installed first and explicitly, with prefixes
/// on PowerCmd.Remove, PlayCardAction.ExecuteAction and CardCmd.AutoPlay. It is skipped by the
/// ordinary scan and is part of PatchesHealthy. It is not removed by Shutdown.
///
/// r41 (2026-10-06): when the legacy Spire1 assembly still compiles the same ten form models,
/// FormSpire1CoexistenceGuard detects it (loaded assembly or already-discovered DLL metadata),
/// installs the two registration-fuse faces and then this initializer skips ALL ordinary Forms
/// work: no SimpleLoc, no SafetyGuard, no ordinary patches and no Watcher bridge. Forms therefore
/// never registers a duplicate model and never installs any patch in that configuration, while
/// Spire1 keeps the ten historical SPIRE1-* identities.
/// </summary>
[ModInitializer(nameof(Initialize))]
public partial class MainFile : Node
{
    public const string ModId = "Forms";
    public const string ResPath = "res://" + ModId;

    // Fully qualified on purpose: both Godot and MegaCrit.Sts2.Core.Logging declare a `Logger`
    // type, and this file imports both namespaces (CS0104).
    public static MegaCrit.Sts2.Core.Logging.Logger Logger { get; } = new(ModId, LogType.Generic);

    private static object PhaseLock => FormStanceWatcherBridge.LifecycleLock;
    private static Harmony? _harmony;
    private static bool _patchesInstalled;
    private static bool _patchesHealthy;
    private static bool _processExitHooked;
    private static volatile bool _ordinaryPatchesStopped;

    /// <summary>
    /// True only when every Forms-owned Harmony patch class was installed in this process and the
    /// explicit safety owner still proves exactly one prefix on each of PowerCmd.Remove,
    /// PlayCardAction.ExecuteAction and CardCmd.AutoPlay. An unhealthy guard cannot publish Bound.
    /// </summary>
    public static bool PatchesHealthy
        => _patchesInstalled && _patchesHealthy && FormStanceSafetyGuard.IsInstalled;

    public static void Initialize()
    {
        // r41: this MUST stay the first statement. When legacy Spire1 carries the same ten form
        // models, the engine's unconditional ModelDb sweep would duplicate every SPIRE1-* id.
        // The guard detects coexistence (load-order independent) and installs the two registration
        // fuse faces before anything else in Forms runs. On a positive result this initializer
        // returns immediately: no SimpleLoc, no safety patches, no ordinary patch scan and no
        // Watcher bridge are installed, so Forms contributes no duplicate model and no patch.
        try
        {
            if (FormSpire1CoexistenceGuard.EvaluateAndInstall())
            {
                Logger.Warn("[Forms] fail-closed: legacy Spire1 form models are present; "
                    + "Forms will not register its duplicate models, install patches or start the Watcher bridge. "
                    + "Detection: " + FormSpire1CoexistenceGuard.DetectionReason);
                return;
            }
        }
        catch (Exception e)
        {
            // Detection itself must never take down the ordinary mod-load path. If it throws, the
            // guard reported "not detected" and normal Forms behavior continues.
            Logger.Error("[Forms] Spire1 coexistence guard threw " + e.GetType().Name + ": " + e.Message);
        }

        if (_ordinaryPatchesStopped)
            return; // Terminal/Shutdown is a process-lifetime sink, not a hot-reload entry.

        try
        {
            // SimpleLoc converts !D!/!B!/*word* tokens in this mod's localization tables.
            SimpleLoc.EnableSimpleLoc(ModId);
        }
        catch (Exception e)
        {
            Logger.Error("[Forms] SimpleLoc registration failed: " + e.Message);
        }

        try
        {
            // Earliest explicit safety install, before the ordinary scan can mask a failure.
            FormStanceSafetyGuard.EnsureInstalled();
        }
        catch (Exception e)
        {
            MarkOwnerPatchesFailed("safety guard install failed: " + e.GetType().Name + ": " + e.Message);
            HookProcessExit();
            return;
        }

        try
        {
            InstallOwnPatches();
        }
        catch (Exception e)
        {
            // A failed patch scan must not take down the ordinary mod-load path, but Forms itself
            // must fail closed: never leave a half-installed owner that could still publish Bound.
            MarkOwnerPatchesFailed("Harmony patch scan threw " + e.GetType().Name + ": " + e.Message);
        }

        HookProcessExit();
    }
    /// <summary>
    /// Scans only this assembly. Spire1's initializer never sees Forms types, and Forms never
    /// installs patches that belong to another mod. FormStanceSafetyGuard is explicitly installed
    /// by Initialize (all three safety prefixes) and skipped here so it is neither duplicated nor
    /// removed by this owner's UnpatchAll.
    ///
    /// Round3: all-or-nothing. A partial install rolls back this owner's patches, records the
    /// failure and marks the bridge unavailable; it never sets <see cref="PatchesHealthy"/>.
    /// </summary>
    private static void InstallOwnPatches()
    {
        lock (PhaseLock)
        {
            if (_ordinaryPatchesStopped || _patchesInstalled)
                return;

            var harmony = new Harmony(ModId);
            var failures = new List<string>();
            foreach (Type type in typeof(MainFile).Assembly.GetTypes())
            {
                if (type == typeof(FormStanceSafetyGuard))
                    continue;
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0)
                    continue;
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception e)
                {
                    failures.Add(type.Name + ": " + e.Message);
                    Logger.Error("[Forms] Harmony patch " + type.Name + " failed: " + e.Message);
                }
                // Harmony invokes target resolvers/transpilers synchronously. The shared lock
                // is reentrant, so a callback can close Forms while this scan is in flight.
                if (_ordinaryPatchesStopped)
                {
                    StopOrdinaryPatches();
                    return;
                }
            }

            if (_ordinaryPatchesStopped)
            {
                StopOrdinaryPatches();
                return;
            }

            if (failures.Count != 0)
            {
                // Roll back only this owner. A partially installed Forms is not safe to expose.
                try
                {
                    harmony.UnpatchAll(ModId);
                }
                catch (Exception rollbackError)
                {
                    Logger.Error("[Forms] Harmony rollback failed: " + rollbackError.Message);
                }

                _harmony = null;
                _patchesInstalled = false;
                _patchesHealthy = false;
                MarkOwnerPatchesFailed(failures.Count + " patch class(es) failed: " + string.Join("; ", failures));
                return;
            }

            _harmony = harmony;
            _patchesInstalled = true;
            _patchesHealthy = true;
        }
    }

    private static void MarkOwnerPatchesFailed(string reason)
    {
        _patchesInstalled = false;
        _patchesHealthy = false;
        try
        {
            FormStanceWatcherBridge.MarkOwnerPatchesFailed("[Forms] initializer patches incomplete: " + reason);
        }
        catch (Exception e)
        {
            Logger.Error("[Forms] failed to publish the unavailable state: " + e.Message);
        }
    }

    private static void HookProcessExit()
    {
        lock (PhaseLock)
        {
            if (_ordinaryPatchesStopped || _processExitHooked)
                return;
            try
            {
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                _processExitHooked = true;
            }
            catch (Exception e)
            {
                Logger.Error("[Forms] ProcessExit subscription failed: " + e.Message);
            }
        }
    }

    internal static void StopOrdinaryPatches()
    {
        // The bridge uses the same lock, so Terminal cannot invert the initializer lock order.
        lock (PhaseLock)
        {
            _ordinaryPatchesStopped = true;
            _patchesInstalled = false;
            _patchesHealthy = false;
            try
            {
                (_harmony ?? new Harmony(ModId)).UnpatchAll(ModId);
            }
            catch (Exception error)
            {
                Logger.Error("[Forms] own patch removal failed: " + error.Message);
            }
            finally
            {
                _harmony = null;
            }
        }
    }

    /// <summary>
    /// Explicit teardown. Covers this owner's own patches plus the ProcessExit subscription and
    /// delegates the Watcher bridge teardown (which owns the AssemblyLoad subscription and pump).
    /// Idempotent and safe to call from ProcessExit.
    ///
    /// FormStanceSafetyGuard deliberately stays installed until process exit: it is the
    /// process-lifetime fail-closed owner that must survive this teardown, and it is not a hot
    /// unload surface. See DEVELOP.md contract section 5.
    /// </summary>
    public static void Shutdown()
    {
        lock (PhaseLock)
        {
            try
            {
                // Publish the closed state first so in-flight callbacks stop before we unpatch.
                FormStanceWatcherBridge.Shutdown();
            }
            catch (Exception e)
            {
                Logger.Error("[Forms] bridge shutdown failed: " + e.Message);
            }

            StopOrdinaryPatches();

            if (_processExitHooked)
            {
                try
                {
                    AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                }
                catch (Exception e)
                {
                    Logger.Error("[Forms] ProcessExit unsubscribe failed: " + e.Message);
                }
                _processExitHooked = false;
            }
        }
    }

    private static void OnProcessExit(object? sender, EventArgs args)
    {
        try
        {
            Shutdown();
        }
        catch
        {
            // Shutdown is best effort during process exit; never propagate.
        }
    }
}
