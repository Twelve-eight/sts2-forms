using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace Forms.FormsCode;

/// <summary>
/// Known main-thread entry for a late Watcher load. The AssemblyLoad callback only sets a pending
/// flag; this postfix (running on Godot's main thread) performs the actual Harmony bind and, while
/// the bridge stays Retryable or Bound, starts the bounded main-thread pump so a Watcher that loads after
/// this menu is already ready is still consumed. When Watcher was already present at ModelDb.Init
/// this is an idempotent no-op.
/// </summary>
[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class FormStanceMainMenuRetryPatch
{
    [HarmonyPostfix]
    private static void AfterMainMenuReady()
    {
        if (FormStanceWatcherBridge.TryBindOnMainThreadEntry())
            return;
        FormStanceWatcherBridge.EnsurePumpForRetry();
    }
}
