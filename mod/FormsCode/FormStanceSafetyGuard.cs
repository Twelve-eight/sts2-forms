using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

/// <summary>
/// Process-lifetime engine owner for the one native path that has no model hook:
/// PowerCmd.Remove(PowerModel?) removes a stance marker without dispatching
/// BeforePowerAmountChanged. The owner references only the stable engine signature and this
/// project's types; it never holds a Watcher Assembly, MethodInfo or delegate.
///
/// MainFile installs it explicitly and skips it during the ordinary class scan. It uses its own
/// Harmony owner and is deliberately not removed by MainFile.Shutdown or by the Watcher bridge
/// rollback/Terminal path, so it survives a selected run losing the bridge. It is not a hot
/// unload surface.
/// </summary>
internal static class FormStanceSafetyGuard
{
    public const string HarmonyId = "Forms.FormStanceSafety";

    private static readonly object Gate = new();
    private static Harmony? _harmony;
    private static MethodInfo? _target;
    private static MethodInfo? _prefix;
    private static bool _installed;

    /// <summary>
    /// True only when the exact engine target still carries exactly one prefix owned by this
    /// guard. MainFile.PatchesHealthy includes this, so a failed install or a lost proof can
    /// never publish Bound.
    /// </summary>
    public static bool IsInstalled
    {
        get
        {
            lock (Gate)
            {
                return _installed && ProofHoldsLocked();
            }
        }
    }

    /// <summary>
    /// Idempotent explicit install. Must run before the ordinary Forms patch scan so a failure
    /// is published as an unhealthy owner instead of being masked by a later successful scan.
    /// </summary>
    public static void EnsureInstalled()
    {
        lock (Gate)
        {
            if (_installed && ProofHoldsLocked())
                return;

            MethodInfo target = typeof(PowerCmd).GetMethod(
                nameof(PowerCmd.Remove),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(PowerModel) },
                null)
                ?? throw new MissingMethodException("PowerCmd.Remove(PowerModel)");
            MethodInfo prefix = PrefixMethod();

            Harmony harmony = _harmony ?? new Harmony(HarmonyId);
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));

            _target = target;
            _prefix = prefix;
            _harmony = harmony;
            _installed = true;
            if (!ProofHoldsLocked())
            {
                _installed = false;
                throw new InvalidOperationException(
                    "Forms safety guard proof failed: expected exactly one " + HarmonyId
                    + " prefix on PowerCmd.Remove(PowerModel)");
            }
        }
    }

    private static bool ProofHoldsLocked()
    {
        MethodInfo? target = _target;
        MethodInfo? prefix = _prefix;
        if (target == null || prefix == null || !_installed)
            return false;
        HarmonyLib.Patches? info = Harmony.GetPatchInfo(target);
        if (info == null)
            return false;
        int matches = 0;
        foreach (HarmonyLib.Patch patch in info.Prefixes)
        {
            if (patch.owner == HarmonyId && patch.PatchMethod == prefix)
                matches++;
        }
        return matches == 1;
    }

    private static MethodInfo PrefixMethod()
        => typeof(FormStanceSafetyGuard).GetMethod(
            nameof(RemovePrefix), BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException("FormStanceSafetyGuard.RemovePrefix");

    /// <summary>
    /// Prefix on PowerCmd.Remove(PowerModel?). Returns true (continue to native removal) for a
    /// null power, a non-stance power, a non-Forms run, a stale/other combat, an ended or ending
    /// combat, and whenever the bridge is available. Only a selected Forms run in the current
    /// live combat whose bridge is unavailable throws the standard fail-closed exception.
    /// </summary>
    private static bool RemovePrefix(PowerModel? power)
    {
        if (power == null)
            return true;
        if (FormStanceMode.KindOf(power.GetType()) == FormStanceKind.None)
            return true;
        FormStanceMode.ThrowIfSelectedFormsCombatUnavailable(power.Owner.CombatState);
        return true;
    }
}