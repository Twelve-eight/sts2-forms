using System;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode.Interop;

/// <summary>
/// Stable, reflection-friendly compatibility surface consumed by Spire1 (and any other mod that
/// opts in). Spire1 resolves this type and these method signatures by full name only; it never
/// takes an AssemblyRef on Forms.
///
/// Kind values: 0 None, 1 Calm, 2 Wrath, 3 Divinity.
///
/// Fail-closed contract: every entry point here is safe to call when the Watcher bridge is not
/// bound. <see cref="IsAvailable"/> reports the capability; callers must check it before calling
/// the mutating entry points. A missing/mismatched Watcher never throws out of this type's
/// static initialization.
/// </summary>
public static class FormsRuntimeEntryPoint
{
    public const int KindNone = 0;
    public const int KindCalm = 1;
    public const int KindWrath = 2;
    public const int KindDivinity = 3;

    /// <summary>True only while the optional Watcher bridge is bound.</summary>
    public static bool IsAvailable => FormStanceWatcherBridge.IsAvailable;

    /// <summary>True when the player's run carries the Forms custom-run modifier.</summary>
    public static bool IsSelected(Player player) => FormStanceMode.IsSelected(player);

    /// <summary>Maps a stance type to the contract kind. Unknown types return 0.</summary>
    public static int KindOf(Type stanceType)
    {
        if (stanceType == null)
            return KindNone;
        return (int)FormStanceMode.KindOf(stanceType);
    }

    /// <summary>Current logical stance kind of the player's creature. Requires the bridge.</summary>
    public static int CurrentKind(Player player)
    {
        FormStanceMode.RequireAvailable();
        return (int)FormStanceWatcherBridge.CurrentKind(player);
    }

    /// <summary>
    /// Enters the form stance matching <paramref name="nativeStanceType"/>. The type is resolved by
    /// the same full-name map used for the optional Spire1 native stances, so callers may pass
    /// either a Forms carrier type or a Spire1 stance type.
    /// </summary>
    public static Task Enter(PlayerChoiceContext ctx, Player player, Type nativeStanceType, CardModel? source)
    {
        FormStanceMode.RequireAvailable();
        if (nativeStanceType == null)
            throw new ArgumentNullException(nameof(nativeStanceType));
        FormStanceKind kind = FormStanceMode.KindOf(nativeStanceType);
        if (kind == FormStanceKind.None)
            throw new NotSupportedException("No form-stance mapping for type " + nativeStanceType.FullName);
        return FormStanceWatcherBridge.Enter(player, kind, source);
    }

    /// <summary>Exits the current form stance through the native Watcher exit path.</summary>
    public static Task Exit(PlayerChoiceContext ctx, Player player, CardModel? source)
    {
        FormStanceMode.RequireAvailable();
        return FormStanceWatcherBridge.Exit(player);
    }
}