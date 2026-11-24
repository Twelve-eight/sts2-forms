using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

/// <summary>
/// Process-lifetime engine owner for three native paths that need an action-boundary guard:
/// PowerCmd.Remove(PowerModel?) removes a stance marker without dispatching
/// BeforePowerAmountChanged; PlayCardAction.ExecuteAction() and CardCmd.AutoPlay(...) must
/// reject a selected live Forms run whose bridge is unavailable before any UI refresh, payment,
/// history, effect or card movement. AutoPlay otherwise treats a false ShouldPlay query as a
/// successful move to the result pile. The owner references only stable engine signatures and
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
    private static MethodInfo? _autoPlayTarget;
    private static MethodInfo? _autoPlayPrefix;
    private static bool _installed;

    /// <summary>
    /// True only when all three exact engine targets still carry exactly one prefix owned by
    /// this guard. MainFile.PatchesHealthy includes this, so a failed install or a lost proof
    /// can never publish Bound.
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

            Harmony? harmony = _harmony;
            try
            {
                harmony ??= new Harmony(HarmonyId);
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

                MethodInfo autoPlayTarget = typeof(CardCmd).GetMethod(
                    nameof(CardCmd.AutoPlay),
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(PlayerChoiceContext), typeof(CardModel), typeof(Creature),
                        typeof(AutoPlayType), typeof(bool), typeof(bool) },
                    null)
                    ?? throw new MissingMethodException(
                        "CardCmd.AutoPlay(PlayerChoiceContext,CardModel,Creature,AutoPlayType,bool,bool)");
                MethodInfo autoPlayPrefix = AutoPlayPrefixMethod();
                if (autoPlayTarget.ReturnType != typeof(Task))
                    throw new MissingMethodException("CardCmd.AutoPlay must return Task");

                harmony.Patch(removeTarget, prefix: new HarmonyMethod(removePrefix));
                harmony.Patch(playTarget, prefix: new HarmonyMethod(playPrefix));
                harmony.Patch(autoPlayTarget, prefix: new HarmonyMethod(autoPlayPrefix));

                _removeTarget = removeTarget;
                _removePrefix = removePrefix;
                _playTarget = playTarget;
                _playPrefix = playPrefix;
                _autoPlayTarget = autoPlayTarget;
                _autoPlayPrefix = autoPlayPrefix;
                _harmony = harmony;
                _installed = true;
                if (!ProofHoldsLocked())
                {
                    throw new InvalidOperationException(
                        "Forms safety guard proof failed: expected exactly one " + HarmonyId
                        + " prefix on each of PowerCmd.Remove(PowerModel), PlayCardAction.ExecuteAction()"
                        + " and CardCmd.AutoPlay(PlayerChoiceContext,CardModel,Creature,AutoPlayType,bool,bool)");
                }
            }
            catch
            {
                // All-or-nothing: never leave a half-installed safety owner behind. The caller
                // marks the owner unhealthy and the bridge refuses to publish Bound.
                try
                {
                    harmony?.UnpatchAll(HarmonyId);
                }
                catch
                {
                    // Rollback is best effort; the owner stays unhealthy either way.
                }
                _removeTarget = null;
                _removePrefix = null;
                _playTarget = null;
                _playPrefix = null;
                _autoPlayTarget = null;
                _autoPlayPrefix = null;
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
        MethodInfo? autoPlayTarget = _autoPlayTarget;
        MethodInfo? autoPlayPrefix = _autoPlayPrefix;
        if (removeTarget == null || removePrefix == null || playTarget == null || playPrefix == null
            || autoPlayTarget == null || autoPlayPrefix == null
            || !_installed)
        {
            return false;
        }
        return HasExactlyOnePrefixLocked(removeTarget, removePrefix)
            && HasExactlyOnePrefixLocked(playTarget, playPrefix)
            && HasExactlyOnePrefixLocked(autoPlayTarget, autoPlayPrefix);
    }

    private static bool HasExactlyOnePrefixLocked(MethodInfo target, MethodInfo prefix)
    {
        HarmonyLib.Patches? info = Harmony.GetPatchInfo(target);
        if (info == null)
            return false;
        int matches = 0;
        foreach (HarmonyLib.Patch patch in info.Prefixes)
        {
            if (patch.owner != HarmonyId)
                continue;
            if (patch.PatchMethod != prefix)
                return false;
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

    private static MethodInfo AutoPlayPrefixMethod()
        => typeof(FormStanceSafetyGuard).GetMethod(
            nameof(AutoPlayPrefix), BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException("FormStanceSafetyGuard.AutoPlayPrefix");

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

    /// <summary>
    /// Prefix on the exact six-parameter CardCmd.AutoPlay overload. Preserve the native dead
    /// owner/over-or-ending no-op first; otherwise reject before ShouldPlay can silently move
    /// a card to its result pile. Read-only playability queries remain non-throwing. The same
    /// explicit restart exception faults the returned Task; no original body runs on rejection.
    /// </summary>
    private static bool AutoPlayPrefix(CardModel card, ref Task __result)
    {
        if (CombatManager.Instance.IsOverOrEnding || card.Owner.Creature.IsDead)
            return true;
        try
        {
            FormStanceMode.ThrowIfSelectedFormsActionUnavailable(
                card.CombatState ?? card.Owner.Creature.CombatState);
        }
        catch (Exception exception)
        {
            __result = Task.FromException(exception);
            return false;
        }
        return true;
    }
}