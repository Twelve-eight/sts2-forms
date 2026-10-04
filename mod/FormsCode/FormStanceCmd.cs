using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

/// <summary>
/// Convenience wrappers over the Watcher form entry/exit path.
///
/// Scope change after the Spire1 split: the old Spire1-hosted version forwarded to
/// <c>Spire1.Spire1Code.Extensions.StanceCmd</c> and therefore also entered ordinary (non-form)
/// Calm/Wrath/Divinity in a run without the Forms modifier. That ordinary path belongs to Spire1's
/// own stance system; standalone Forms only owns the form-mode entry, which requires the Forms
/// custom-run modifier and a bound Watcher bridge (both fail closed with an explicit error).
/// </summary>
public static class FormStanceCmd
{
    public static Task EnterVoidSerpent(PlayerChoiceContext ctx, Player player, CardModel? source)
        => Enter(player, FormStanceKind.Calm, source);

    public static Task EnterDemonReaper(PlayerChoiceContext ctx, Player player, CardModel? source)
        => Enter(player, FormStanceKind.Wrath, source);

    public static Task EnterEchoCelestial(PlayerChoiceContext ctx, Player player, CardModel? source)
        => Enter(player, FormStanceKind.Divinity, source);

    public static Task ExitForm(PlayerChoiceContext ctx, Player player, CardModel? source)
        => FormStanceWatcherBridge.Exit(player);

    private static Task Enter(Player player, FormStanceKind kind, CardModel? source)
    {
        FormStanceMode.RequireAvailable();
        return FormStanceWatcherBridge.Enter(player, kind, source);
    }
}