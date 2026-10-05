using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using FormsSaveGuardSmoke.Run;

namespace FormsSaveGuardSmoke.Patches;

/// <summary>
/// TEST-ONLY carrier patch. Installed by FormsSaveGuardSmoke.MainFile (scan of this assembly only),
/// which also verifies the postfix is present before declaring PatchesHealthy.
///
/// The runner checks its own explicit command-line switch and does nothing when the hub did not
/// enable it.
/// </summary>
[HarmonyPatch(typeof(NGame), nameof(NGame._Ready))]
internal static class FormsSaveGuardSmokePatch
{
    [HarmonyPostfix]
    private static void Postfix(NGame __instance)
    {
        SaveGuardSmokeRunner.TryStart(__instance);
    }
}