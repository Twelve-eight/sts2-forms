using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

// MainFile scans class-level attributes. ModelDb.Init runs after all mod DLLs have loaded.
// The postfix is the first known main-thread bind entry; the menu-ready hook and the bounded pump
// below are the late-Watcher retry entries that actually perform the deferred bind.
[HarmonyPatch(typeof(ModelDb), nameof(ModelDb.Init))]
internal static class FormStanceModePatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void AfterModelDbInit()
    {
        if (FormStanceWatcherBridge.TryBindOnMainThreadEntry())
            return;
        // Watcher may load after this point; keep a bounded main-thread consumer alive.
        FormStanceWatcherBridge.EnsurePumpForRetry();
    }
}
