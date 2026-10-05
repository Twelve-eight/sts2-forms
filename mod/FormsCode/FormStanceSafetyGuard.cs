using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

/// <summary>
/// Process-lifetime engine owner for the two native paths that have no model hook:
/// PowerCmd.Remove(PowerModel?) removes a stance marker without dispatching
/// BeforePowerAmountChanged, and PlayCardAction.ExecuteAction() is the real action entry that
/// must reject a selected live Forms run whose bridge is unavailable before any UI refresh,
/// resource payment, history or effect. The owner references only stable engine signatures and
/// this project's types; it never holds a Watcher Assembly, MethodInfo or delegate.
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
    private static MethodInfo? _removeTarget;
    private static MethodInfo? _removePrefix;
    private static MethodInfo? _playTarget;
    private static MethodInfo? _playPrefix;
    private static bool _installed;

    /// <summary>
    /// True only when both exact engine targets still carry exactly one prefix owned by this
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

            MethodInfo removeTarget = typeof(PowerCmd).GetMethod(
                nameof(PowerCmd.Remove),
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(PowerModel) },
                null)
                ?? throw new MissingMethodException("PowerCmd.Remove(PowerModel)");
            MethodInfo removePrefix = RemovePrefixMethod();

            MethodInfo playTarget = typeof(PlayCardAction).GetMethod(
                "ExecuteAction",
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                Type.EmptyTypes,
                null)
                ?? throw new MissingMethodException("PlayCardAction.ExecuteAction()");
            MethodInfo playPrefix = PlayPrefixMethod();

            Harmony harmony = _harmony ?? new Harmony(HarmonyId);
            try
            {
                harmony.Patch(removeTarget, prefix: new HarmonyMethod(removePrefix));
                harmony.Patch(playTarget, prefix: new HarmonyMethod(playPrefix));

                _removeTarget = removeTarget;
                _removePrefix = removePrefix;
                _playTarget = playTarget;
                _playPrefix = playPrefix;
                _harmony = harmony;
                _installed = true;
                if (!ProofHoldsLocked())
                {
                    throw new InvalidOperationException(
                        "Forms safety guard proof failed: expected exactly one " + HarmonyId
                        + " prefix on each of PowerCmd.Remove(PowerModel) and PlayCardAction.ExecuteAction()");
                }
            }
            catch
            {
                // All-or-nothing: never leave a half-installed safety owner behind. The caller
                // marks the owner unhealthy and the bridge refuses to publish Bound.
                try
                {
                    harmony.UnpatchAll(HarmonyId);
                }
                catch
                {
                    // Rollback is best effort; the owner stays unhealthy either way.
                }
                _removeTarget = null;
                _removePrefix = null;
                _playTarget = null;
                _playPrefix = null;
                _harmony = harmony;
                _installed = false;
                throw;
            }
        }
    }

    private static bool ProofHoldsLocked()
    {
        MethodInfo? removeTarget = _removeTarget;
        MethodInfo? removePrefix = _removePrefix;
        MethodInfo? playTarget = _playTarget;
        MethodInfo? playPrefix = _playPrefix;
        if (removeTarget == null || removePrefix == null || playTarget == null || playPrefix == null
            || !_installed)
        {
            return false;
        }
        return HasExactlyOnePrefixLocked(removeTarget, removePrefix)
            && HasExactlyOnePrefixLocked(playTarget, playPrefix);
    }

    private static bool HasExactlyOnePrefixLocked(MethodInfo target, MethodInfo prefix)
    {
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

    private static MethodInfo RemovePrefixMethod()
        => typeof(FormStanceSafetyGuard).GetMethod(
            nameof(RemovePrefix), BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException("FormStanceSafetyGuard.RemovePrefix");

    private static MethodInfo PlayPrefixMethod()
        => typeof(FormStanceSafetyGuard).GetMethod(
            nameof(PlayPrefix), BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException("FormStanceSafetyGuard.PlayPrefix");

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

    /// <summary>
    /// Prefix on PlayCardAction.ExecuteAction(). This runs before the original method body can
    /// touch UpdateCardBeforeExecution, CanPlay, SpendResources, OnPlayWrapper or any UI/history
    /// side effect. Non-Forms runs, stale/ended/teardown combats and the Bound state continue to
    /// native behavior. Only a selected Forms run in the current live combat whose bridge is
    /// unavailable faults the returned action Task with the same explicit restart exception;
    /// it is never canceled or treated as pending.
    /// </summary>
    private static bool PlayPrefix(PlayCardAction __instance, ref Task __result)
    {
        try
        {
            FormStanceMode.ThrowIfSelectedFormsActionUnavailable(__instance.Player.Creature.CombatState);
        }
        catch (Exception exception)
        {
            // Convert the same explicit rejection into a faulted action Task instead of a
            // synchronous prefix throw; GameAction.Execute can then settle Finished and
            // AfterFinished. This is not approval or suppression: the same exception object
            // remains the action fault and is neither wrapped nor swallowed.
            __result = Task.FromException(exception);
            return false;
        }
        return true;
    }
}