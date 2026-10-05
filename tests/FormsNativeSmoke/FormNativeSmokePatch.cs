using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using FormsNativeSmoke.Run;

namespace FormsNativeSmoke.Patches;

/// <summary>
/// TEST-ONLY carrier patch. Installed by FormsNativeSmoke.MainFile (scan of this assembly only),
/// which also verifies the postfix is present before declaring PatchesHealthy.
///
/// Two opt-in runners share this entry point; each checks its own explicit command-line switch and
/// does nothing when the hub did not enable it.
/// </summary>
[HarmonyPatch(typeof(NGame), nameof(NGame._Ready))]
internal static class FormNativeSmokePatch
{
    [HarmonyPostfix]
    private static void Postfix(NGame __instance)
    {
        FormNativeSmokeRunner.TryStart(__instance);
        LifecycleSmokeRunner.TryStart(__instance);
    }
}