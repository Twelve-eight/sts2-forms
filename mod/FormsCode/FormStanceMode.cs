using System;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

public enum FormStanceKind
{
    None,
    Calm,
    Wrath,
    Divinity
}

/// <summary>Run-local selection. Bridge availability is capability, never the run's rules switch.</summary>
public static class FormStanceMode
{
    public static bool IsSelected(Player? player)
        => player?.RunState?.Modifiers.Any(modifier => modifier is FormStanceModifier) == true;

    /// <summary>
    /// Non-throwing gate for native patch callbacks: true only for a selected Forms run while the
    /// bridge is Bound. Only a non-Forms run returns false to preserve native behavior; a selected
    /// Forms run that lost the bridge is not treated as ordinary and is rejected by the
    /// fail-closed entry points instead.
    /// </summary>
    public static bool IsSelectedAndBound(Player? player)
        => IsSelected(player) && FormStanceWatcherBridge.IsAvailable;

    // A selected save must fail explicitly if its optional dependency can no longer be bound.
    public static bool IsEnabled(Player? player)
    {
        if (!IsSelected(player))
            return false;
        RequireAvailable();
        return true;
    }

    public static void RequireAvailable()
    {
        if (!FormStanceWatcherBridge.IsAvailable)
            throw Unavailable();
    }

    /// <summary>
    /// Fail-closed gate for a model hook running in this selected Forms run. Non-Forms runs and
    /// non-current/ended/teardown combat are allowed; only a selected run in the current live
    /// combat whose bridge is unavailable throws.
    /// </summary>
    public static void ThrowIfSelectedFormsCombatUnavailable(ICombatState? combatState)
    {
        if (IsSelectedFormsCombatUnavailable(combatState))
            throw Unavailable();
    }

    /// <summary>
    /// Non-throwing live predicate for read-only playability queries. Returns true only for a
    /// selected Forms run in the current live combat whose bridge is unavailable. Non-Forms,
    /// non-current/ended/teardown and bound states return false, so queries disable the card
    /// without throwing into UI refresh paths.
    /// </summary>
    public static bool IsSelectedFormsCombatUnavailable(ICombatState? combatState)
    {
        if (combatState == null)
            return false;
        Player? owner = combatState.Players.FirstOrDefault();
        if (owner == null)
            return false;
        if (!IsSelected(owner)
            && combatState.RunState.Modifiers.Any(modifier => modifier is FormStanceModifier) != true)
        {
            return false;
        }
        CombatManager manager = CombatManager.Instance;
        if (!manager.IsInProgress || manager.IsEnding || manager.IsOverOrEnding)
            return false;
        if (manager.CurrentCombatId is not CombatId current
            || !manager.IsCurrentLiveCombat(current)
            || !ReferenceEquals(combatState, manager.DebugOnlyGetState()))
        {
            return false;
        }
        return !FormStanceWatcherBridge.IsAvailable;
    }

    /// <summary>
    /// Throwing action gate for PlayCardAction.ExecuteAction and CardCmd.AutoPlay entries.
    /// It reuses the exact live predicate and throws the same explicit restart exception;
    /// it must never be used by a read-only playability query.
    /// </summary>
    public static void ThrowIfSelectedFormsActionUnavailable(ICombatState? combatState)
    {
        if (IsSelectedFormsCombatUnavailable(combatState))
            throw Unavailable();
    }

    private static InvalidOperationException Unavailable()
        => new("Forms unavailable: restart game process. UnavailableReason: "
            + FormStanceWatcherBridge.UnavailableReason);
    /// <summary>
    /// Maps both the standalone Forms carrier types and (by full name, reflection-free) the
    /// optional Spire1 native stance types to a logical kind. Spire1 types are only compared by
    /// full name here; Forms.dll has no compile-time reference to them.
    /// </summary>
    public static FormStanceKind KindOf(Type type)
    {
        if (type == typeof(VoidSerpentStancePower))
            return FormStanceKind.Calm;
        if (type == typeof(DemonReaperStancePower))
            return FormStanceKind.Wrath;
        if (type == typeof(EchoCelestialStancePower))
            return FormStanceKind.Divinity;

        switch (type.FullName)
        {
            // Authoritative native Watcher marker FullNames (no compile-time Watcher reference).
            case "WatcherMod.Calm":
                return FormStanceKind.Calm;
            case "WatcherMod.Wrath":
                return FormStanceKind.Wrath;
            case "WatcherMod.Divinity":
                return FormStanceKind.Divinity;
            case "Spire1.Spire1Code.Powers.CalmPower":
                return FormStanceKind.Calm;
            case "Spire1.Spire1Code.Powers.WrathPower":
                return FormStanceKind.Wrath;
            case "Spire1.Spire1Code.Powers.DivinityPower":
                return FormStanceKind.Divinity;
            default:
                return FormStanceKind.None;
        }
    }

    public static string StanceName(FormStanceKind kind) => kind switch
    {
        FormStanceKind.Calm => "Calm",
        FormStanceKind.Wrath => "Wrath",
        FormStanceKind.Divinity => "Divinity",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // These canonical values are read-only semantic notification arguments, never applied powers.
    internal static FormsStancePower? LogicalStance(FormStanceKind kind) => kind switch
    {
        FormStanceKind.Calm => ModelDb.Power<VoidSerpentStancePower>(),
        FormStanceKind.Wrath => ModelDb.Power<DemonReaperStancePower>(),
        FormStanceKind.Divinity => ModelDb.Power<EchoCelestialStancePower>(),
        _ => null
    };

    internal static WatcherFormStancePower CreateTracking(FormStanceKind kind, PowerModel nativeMarker)
    {
        var canonical = LogicalStance(kind) as WatcherFormStancePower
            ?? throw new ArgumentOutOfRangeException(nameof(kind));
        var tracking = (WatcherFormStancePower)canonical.ToMutable();
        tracking.BindNativeMarker(nativeMarker);
        return tracking;
    }
}
