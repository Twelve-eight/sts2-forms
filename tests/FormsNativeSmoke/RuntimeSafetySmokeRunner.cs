using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.ValueProps;
using Forms.FormsCode;

namespace FormsNativeSmoke.Patches
{
    [HarmonyPatch(typeof(NGame), nameof(NGame._Ready))]
    internal static class RuntimeSafetySmokePatch
    {
        [HarmonyPostfix]
        private static void Postfix(NGame __instance)
        {
            FormsNativeSmoke.Run.FormNativeSmokeRunner.TryStartRuntimeSafety(__instance);
        }
    }
}

namespace FormsNativeSmoke.Run
{
    internal static partial class FormNativeSmokeRunner
    {
        private const string RuntimeSafetySwitch = "--forms-runtime-safety";
        private const string RuntimeUnselectedSwitch = "--forms-runtime-unselected";
        private const string RuntimeSafetyReportEnvironmentVariable = "SPIRE1_FORM_SMOKE_REPORT";
        private const string RuntimeSafetyOwner = "Forms.FormStanceSafety";
        private const string RuntimeFormsOwner = "Forms";
        private const string RuntimeBridgeOwner = "Forms.FormStanceMode.Watcher";
        private const string CubexEncounterFullName = "MegaCrit.Sts2.Core.Models.Encounters.CubexConstructNormal";
        private const string WatcherWrathMarkerFullName = "WatcherMod.Wrath";
        private const string RuntimeSafetyGuardPrefixFullName = "Forms.FormsCode.FormStanceSafetyGuard";
        private const string RuntimeSafetyGuardPrefixMethodName = "RemovePrefix";
        private const string RuntimeSafetyPlayPrefixMethodName = "PlayPrefix";
        private const string RuntimeSafetyPlayTargetDeclaringType = "MegaCrit.Sts2.Core.GameActions.PlayCardAction";
        private const string RuntimeSafetyPlayTargetMethodName = "ExecuteAction";
        private const string RuntimeSafetyPlayTargetReturnType = "System.Threading.Tasks.Task";
        private const string RuntimeSafetyAutoPlayPrefixMethodName = "AutoPlayPrefix";
        private const string RuntimeSafetyAutoPlayTargetDeclaringType = "MegaCrit.Sts2.Core.Commands.CardCmd";
        private static readonly Type[] RuntimeSafetyAutoPlayParameterTypes =
        {
            typeof(PlayerChoiceContext), typeof(CardModel), typeof(Creature),
            typeof(AutoPlayType), typeof(bool), typeof(bool)
        };
        private const string RuntimeSafetyStrikeEntry = "WATCHER_STRIKE_P";
        private const string RuntimeSafetyTranquilityEntry = "WatcherMod.WatcherTranquility";
        private const int RuntimeSafetyProbeTimeoutSeconds = 30;
        private const int RuntimeSafetyRunTimeoutSeconds = 120;
        private const int RuntimeSafetyCombatTimeoutSeconds = 120;
        private const int RuntimeSafetyBindTimeoutSeconds = 120;
        private const int RuntimeSafetyFixtureMinimumEnergy = 3;

        private static int _runtimeSafetyStarted;

        public static void TryStartRuntimeSafety(NGame game)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            bool requestedSafety = args.Any(arg => string.Equals(arg.Trim(), RuntimeSafetySwitch, StringComparison.OrdinalIgnoreCase));
            bool requestedUnselected = args.Any(arg => string.Equals(arg.Trim(), RuntimeUnselectedSwitch, StringComparison.OrdinalIgnoreCase));
            if (!requestedSafety && !requestedUnselected)
                return;
            if (Interlocked.Exchange(ref _runtimeSafetyStarted, 1) != 0)
                return;

            string? conflict = RuntimeSafetyConflict(args, requestedSafety, requestedUnselected);
            TaskHelper.RunSafely(RunRuntimeSafetyAndQuitAsync(game, requestedSafety, requestedUnselected, conflict));
        }

        private static string? RuntimeSafetyConflict(string[] args, bool requestedSafety, bool requestedUnselected)
        {
            if (requestedSafety && requestedUnselected)
                return "runtime-safety and runtime-unselected must run in separate processes";
            foreach (string raw in args)
            {
                string arg = raw.Trim();
                if (string.Equals(arg, RuntimeSafetySwitch, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, RuntimeUnselectedSwitch, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (arg.StartsWith("--form-native-smoke", StringComparison.OrdinalIgnoreCase)
                    || arg.StartsWith("--forms-binding-loss", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--forms-lifecycle-smoke", StringComparison.OrdinalIgnoreCase))
                    return "runtime safety switches cannot overlap existing smoke switches: " + arg;
            }
            return null;
        }

        private static async Task RunRuntimeSafetyAndQuitAsync(
            NGame game,
            bool requestedSafety,
            bool requestedUnselected,
            string? conflict)
        {
            var unobservedFaults = new ConcurrentQueue<UnobservedFaultEvidence>();
            int faultSequence = 0;
            // The shared UnobservedFault handler is captured in the closure; this boolean is the
            // actual subscription state and gates every fault-gate call below.
            void OnUnobservedFault(Exception exception) => unobservedFaults.Enqueue(
                new UnobservedFaultEvidence(exception, exception.ToString(), Interlocked.Increment(ref faultSequence), DateTimeOffset.UtcNow));
            bool faultSubscribed = false;
            TaskHelper.UnobservedFault += OnUnobservedFault;
            faultSubscribed = true;

            string mode = requestedSafety ? "safety" : requestedUnselected ? "unselected" : "invalid";
            Dictionary<string, object?> result = RuntimeSafetyBaseResult(mode);
            result["failure"] = conflict ?? "not-started";
            int exitCode = 1;
            var quitOperations = new List<DetachedOperation>();
            bool preQuitWritten = false;
            var finalExpectedRejectionRoots = new List<Exception>();

            try
            {
                if (conflict != null)
                {
                    result["failure"] = conflict;
                }
                else
                {
                    result = requestedSafety
                        ? await RunRuntimeSafetySelectedAsync(game, unobservedFaults, finalExpectedRejectionRoots)
                        : await RunRuntimeUnselectedAsync(game, unobservedFaults, finalExpectedRejectionRoots);
                    bool passed = result.TryGetValue("passed", out object? passedValue) && passedValue is true;
                    exitCode = passed ? 0 : 1;
                }
            }
            catch (Exception exception)
            {
                result["status"] = "failed";
                result["passed"] = false;
                result["failure"] = AppendFailure(result["failure"]?.ToString(), exception.ToString());
                exitCode = 1;
            }
            finally
            {
                // The report must be provably writable before we attempt to quit: a missing or
                // illegal SPIRE1_FORM_SMOKE_REPORT is a hard failure, not a side note.
                result["exitCode"] = exitCode;
                result["quitStatus"] = "pending";
                result["quitDrainSettled"] = false;
                result["finalEvidencePhase"] = "pre-quit";
                result["status"] = exitCode == 0 ? "pending" : "failed";

                RuntimeSafetyReportWriteResult preQuitWrite = WriteRuntimeSafetyJson(mode, result);
                preQuitWritten = preQuitWrite.Succeeded;
                if (!preQuitWrite.Succeeded)
                {
                    result["reportWriteFailure"] = preQuitWrite.Failure;
                    result["status"] = "failed";
                    result["passed"] = false;
                    result["failure"] = AppendFailure(result["failure"]?.ToString(), "pre-quit report write failed: " + preQuitWrite.Failure);
                    exitCode = 1;
                    result["exitCode"] = exitCode;
                }

                string quitStatus = await QuitOnMainThreadAsync(game, exitCode, quitOperations);
                result["quitStatus"] = quitStatus;
                bool quitDrainSettled = true;
                if (quitOperations.Count > 0)
                {
                    try
                    {
                        quitDrainSettled = await DrainDetachedOperationsAsync(quitOperations, result);
                    }
                    catch (Exception drainException)
                    {
                        quitDrainSettled = false;
                        result["quitDrainFailure"] = drainException.ToString();
                    }
                }
                result["quitDrainSettled"] = quitDrainSettled;
                result["quitDrainOutcome"] = quitDrainSettled ? "settled" : "not-settled";
                result["finalEvidencePhase"] = "post-quit";

                // Preserve the scenario-scoped fault partition before the final gate replaces the
                // existing fault fields with the full subscription-lifetime capture below.
                if (result.TryGetValue("unobservedFaults", out object? scenarioRawFaults))
                    result["scenarioUnobservedFaults"] = scenarioRawFaults;
                if (result.TryGetValue("unobservedFaultEvidence", out object? scenarioRawFaultEvidence))
                    result["scenarioUnobservedFaultEvidence"] = scenarioRawFaultEvidence;
                if (result.TryGetValue("expectedRejections", out object? scenarioExpectedRejections))
                    result["scenarioExpectedRejections"] = scenarioExpectedRejections;
                if (result.TryGetValue("unexpectedUnobservedFaults", out object? scenarioUnexpectedFaults))
                    result["scenarioUnexpectedUnobservedFaults"] = scenarioUnexpectedFaults;

                bool finalFaultGatePassed = false;
                if (faultSubscribed)
                {
                    // faultsAtStart=0 keeps every raw/typed fault from subscription start; the
                    // approved roots are only real settled Forms-restart command roots passed
                    // back by the selected scenario. The shared gate uses reference identity.
                    finalFaultGatePassed = ApplyUnobservedFaultGate(
                        result,
                        unobservedFaults,
                        0,
                        "runtime-safety-final",
                        finalExpectedRejectionRoots);
                    TaskHelper.UnobservedFault -= OnUnobservedFault;
                    faultSubscribed = false;
                }

                bool passed = result.TryGetValue("passed", out object? passedValue) && passedValue is true;
                bool completed = exitCode == 0
                    && passed
                    && finalFaultGatePassed
                    && quitStatus.StartsWith("executed", StringComparison.Ordinal)
                    && quitDrainSettled
                    && preQuitWritten;
                result["status"] = completed ? "completed" : "failed";
                result["passed"] = completed;
                result["exitCode"] = completed ? 0 : 1;
                exitCode = completed ? 0 : 1;
                if (!completed)
                {
                    result["failure"] = AppendFailure(result["failure"]?.ToString(), "final quit, drain, fault gate, or report write did not complete cleanly");
                }

                RuntimeSafetyReportWriteResult postQuitWrite = WriteRuntimeSafetyJson(mode, result);
                if (!postQuitWrite.Succeeded)
                {
                    result["postQuitReportWriteFailure"] = postQuitWrite.Failure;
                    result["status"] = "failed";
                    result["passed"] = false;
                    result["exitCode"] = 1;
                    exitCode = 1;
                    result["failure"] = AppendFailure(result["failure"]?.ToString(), "post-quit report write failed: " + postQuitWrite.Failure);
                    // Last-resort retry is the most we can do once SceneTree.Quit has been issued;
                    // the pre-quit write is the report that a caller can still observe.
                    WriteRuntimeSafetyJson(mode, result);
                }
                else if (!preQuitWritten)
                {
                    result["postQuitReportWriteRecovered"] = true;
                }

                // If SceneTree.Quit already received 0, a later failure still needs a real
                // nonzero process exit. Only the current TEST process is exited here.
                if (exitCode != 0)
                    System.Environment.Exit(1);
            }
        }
        private static async Task<Dictionary<string, object?>> RunRuntimeSafetySelectedAsync(
            NGame game,
            ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
            List<Exception> finalExpectedRejectionRoots)
        {
            var result = RuntimeSafetyBaseResult("safety");
            int faultsAtStart = unobservedFaults.Count;
            var operations = new List<DetachedOperation>();
            RunManager? runManager = null;
            try
            {
                await WaitWithTimeoutAsync(() => game.GameStartupComplete, TimeSpan.FromSeconds(RuntimeSafetyRunTimeoutSeconds), "runtime-safety startup", operations);
                await RuntimeSafetyBindOnMainThreadAsync(result, operations, "runtime-safety bind before");

                result["productionIdentity"] = await CaptureFormsAssemblyIdentityAsync(operations);
                if (!(result["productionIdentity"] is Dictionary<string, object?> identity)
                    || !(identity.TryGetValue("passed", out object? identityPassed) && identityPassed is true))
                    throw new InvalidOperationException("Loaded Forms assembly identity could not be proven");
                result["guardBefore"] = await RuntimeSafetyGuardEvidenceOnMainThreadAsync(operations, "runtime-safety guard before");
                result["playGuardBefore"] = await RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-safety play guard before");
                result["autoPlayGuardBefore"] = await RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-safety autoplay guard before");
                result["ownerCountsBefore"] = await RuntimeSafetyOwnerCountsOnMainThreadAsync(operations, "runtime-safety owner counts before");
                RuntimeSafetyGuardSnapshot guardBefore = RuntimeSafetyGuardSnapshot.From(result["guardBefore"]);
                RuntimeSafetyPlayGuardSnapshot playGuardBefore = RuntimeSafetyPlayGuardSnapshot.From(result["playGuardBefore"]);
                RuntimeSafetyAutoPlayGuardSnapshot autoPlayGuardBefore = RuntimeSafetyAutoPlayGuardSnapshot.From(result["autoPlayGuardBefore"]);
                RuntimeSafetyOwnerCountsSnapshot ownersBefore = RuntimeSafetyOwnerCountsSnapshot.From(result["ownerCountsBefore"]);
                await InvokeOnMainThreadWithTimeoutAsync(() =>
                {
                    MethodInfo initialize = typeof(Forms.FormsCode.MainFile).GetMethod(
                        "Initialize",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        Type.EmptyTypes,
                        null)
                        ?? throw new MissingMethodException("Forms.FormsCode.MainFile.Initialize()");
                    initialize.Invoke(null, null);
                    return true;
                }, "runtime-safety repeated production Initialize", operations);
                result["playGuardAfterReinit"] = await RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-safety play guard after reinit");
                RuntimeSafetyPlayGuardSnapshot playGuardAfterReinit = RuntimeSafetyPlayGuardSnapshot.From(result["playGuardAfterReinit"]);
                result["autoPlayGuardAfterReinit"] = await RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-safety autoplay guard after reinit");
                RuntimeSafetyAutoPlayGuardSnapshot autoPlayGuardAfterReinit = RuntimeSafetyAutoPlayGuardSnapshot.From(result["autoPlayGuardAfterReinit"]);
                result["ownerCountsAfterReinit"] = await RuntimeSafetyOwnerCountsOnMainThreadAsync(operations, "runtime-safety owner counts after reinit");
                RuntimeSafetyOwnerCountsSnapshot ownersAfterReinit = RuntimeSafetyOwnerCountsSnapshot.From(result["ownerCountsAfterReinit"]);

                runManager = await InvokeOnMainThreadWithTimeoutAsync(() => RunManager.Instance, "runtime-safety RunManager", operations);
                await InvokeOnMainThreadWithTimeoutAsync(() =>
                {
                    if (runManager.IsInProgress) runManager.CleanUp(graceful: false);
                    return true;
                }, "runtime-safety initial cleanup", operations);

                CharacterModel character = await InvokeOnMainThreadWithTimeoutAsync(FindWatcherCharacter, "runtime-safety Watcher character", operations);
                IReadOnlyList<ActModel> acts = await InvokeOnMainThreadWithTimeoutAsync(ActModel.GetDefaultList, "runtime-safety default acts", operations);
                EncounterModel encounter = await InvokeOnMainThreadWithTimeoutAsync(FindRuntimeSafetyCubexEncounter, "runtime-safety Cubex encounter", operations);
                result["encounter"] = encounter.Id.Entry;

                Task<RunState> startRun = await InvokeOnMainThreadWithTimeoutAsync(
                    () => game.StartNewSingleplayerRun(Player.CreateForNewRun(character, SaveManager.Instance.GenerateUnlockStateFromProgress(), 1UL), shouldSave: false, acts, new[] { ModelDb.Modifier<FormStanceModifier>().ToMutable() }, FixedSeed, GameMode.Standard, isCustomGame: true, ascensionLevel: 0),
                    "runtime-safety start selected run", operations);
                await AwaitOperationWithTimeoutAsync(startRun, TimeSpan.FromSeconds(RuntimeSafetyRunTimeoutSeconds), "runtime-safety selected run creation", terminalOnFailure: true, detachedOperations: operations);
                await WaitForConditionWithTimeoutAsync(game, () => runManager.IsInProgress && runManager.DebugOnlyGetState()?.Players.Count > 0, TimeSpan.FromSeconds(RuntimeSafetyRunTimeoutSeconds), "runtime-safety run setup", operations);
                RunState runState = await InvokeOnMainThreadWithTimeoutAsync(() => runManager.DebugOnlyGetState() ?? throw new InvalidOperationException("RunState unavailable"), "runtime-safety RunState", operations);
                Player player = await InvokeOnMainThreadWithTimeoutAsync(() => runState.Players.FirstOrDefault() ?? throw new InvalidOperationException("No local player"), "runtime-safety player", operations);
                Task enterRoom = await InvokeOnMainThreadWithTimeoutAsync(() => runManager.EnterRoomDebug(encounter.RoomType, MapPointType.Unassigned, encounter.ToMutable(), showTransition: false), "runtime-safety enter Cubex", operations);
                await AwaitOperationWithTimeoutAsync(enterRoom, TimeSpan.FromSeconds(RuntimeSafetyCombatTimeoutSeconds), "runtime-safety Cubex entry", terminalOnFailure: true, detachedOperations: operations);
                await WaitForConditionWithTimeoutAsync(game, () => CombatManager.Instance.IsInProgress, TimeSpan.FromSeconds(RuntimeSafetyCombatTimeoutSeconds), "runtime-safety combat start", operations);
                await WaitForConditionWithTimeoutAsync(game, () => player.PlayerCombatState?.Phase == PlayerTurnPhase.Play, TimeSpan.FromSeconds(RuntimeSafetyCombatTimeoutSeconds), "runtime-safety play phase", operations);
                await WaitForConditionWithTimeoutAsync(game, () => FormStanceWatcherBridge.IsAvailable, TimeSpan.FromSeconds(RuntimeSafetyBindTimeoutSeconds), "runtime-safety bridge bound", operations);

                Creature? target = await InvokeOnMainThreadWithTimeoutAsync(() => FindFirstHittableEnemy(player, preferNoArtifact: true), "runtime-safety target", operations);
                BindingLossCardRun enterRun = await PlayBindingLossCardAsync(runManager, player, target, "runtime-safety-enter-wrath", () => FindCardByTypeName("WatcherMod.WatcherCrescendo"), "WatcherMod.WatcherCrescendo", unobservedFaults, faultsAtStart, operations, recordPreflightDiagnostics: true);
                result["entry"] = BindingLossRunEvidence(enterRun);
                if (!enterRun.Passed)
                    throw new InvalidOperationException("Real Crescendo did not complete: " + (enterRun.Failure ?? "unknown"));
                BindingLossRawStanceEvidence entered = ReadBindingLossRawStance(enterRun.After);
                result["entryRawStance"] = entered.ToJson();
                result["entryCarrierTypes"] = ReadStringArray(enterRun.After, "formCarrierTypes");
                result["entryEffectTypes"] = ReadStringArray(enterRun.After, "formEffectTypes");
                if (!entered.Determinate || !string.Equals(entered.Classification, "Wrath", StringComparison.Ordinal))
                    throw new InvalidOperationException("Real Crescendo did not prove native Wrath: " + entered.Classification);
                if (!ReadStringArray(enterRun.After, "formCarrierTypes").Any(t => t.Contains("DemonReaperStancePower", StringComparison.Ordinal))
                    || !ReadStringArray(enterRun.After, "formEffectTypes").Any(t => t.Contains("DemonFormPower", StringComparison.Ordinal))
                    || !ReadStringArray(enterRun.After, "formEffectTypes").Any(t => t.Contains("ReaperFormEffectPower", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Real Wrath did not prove Forms carrier/effects");

                await RuntimeSafetyEnsureEnergyAsync(player, operations, "runtime-safety energy fixture");
                PowerModel? strength = await InvokeOnMainThreadWithTimeoutAsync(() => player.Creature.Powers.FirstOrDefault(p => p.GetType() == typeof(StrengthPower)), "runtime-safety existing Strength", operations);
                if (strength == null)
                {
                    Task applyStrength = await InvokeOnMainThreadWithTimeoutAsync(() => PowerCmd.Apply(new ThrowingPlayerChoiceContext(), ModelDb.Power<StrengthPower>(), player.Creature, 3m, player.Creature, null, silent: true), "runtime-safety Strength fixture", operations);
                    await AwaitOperationWithTimeoutAsync(applyStrength, TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds), "runtime-safety Strength fixture", terminalOnFailure: true, detachedOperations: operations);
                    strength = await InvokeOnMainThreadWithTimeoutAsync(() => player.Creature.Powers.FirstOrDefault(p => p.GetType() == typeof(StrengthPower)) ?? throw new InvalidOperationException("Strength fixture missing"), "runtime-safety Strength read", operations);
                }
                result["strengthBeforeShutdown"] = strength.Amount;
                PowerModel? wrathMarker = await InvokeOnMainThreadWithTimeoutAsync(() => player.Creature.Powers.FirstOrDefault(p => string.Equals(p.GetType().FullName, WatcherWrathMarkerFullName, StringComparison.Ordinal)) ?? throw new InvalidOperationException("Wrath marker missing"), "runtime-safety Wrath marker", operations);
                CardModel autoPlayCard = await RuntimeSafetyCreateCardAsync(player, RuntimeSafetyStrikeEntry, operations, "runtime-safety prepare automatic strike");

                await InvokeOnMainThreadWithTimeoutAsync(() => { Forms.FormsCode.MainFile.Shutdown(); return true; }, "runtime-safety production Shutdown", operations);
                await WaitForConditionWithTimeoutAsync(game, () => !FormStanceWatcherBridge.IsAvailable, TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds), "runtime-safety bridge unavailable", operations);
                result["bridgeBoundAfterShutdown"] = FormStanceWatcherBridge.IsAvailable;
                result["unavailableReason"] = FormStanceWatcherBridge.UnavailableReason;
                result["guardAfterShutdown"] = await RuntimeSafetyGuardEvidenceOnMainThreadAsync(operations, "runtime-safety guard after");
                result["playGuardAfterShutdown"] = await RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-safety play guard after shutdown");
                result["autoPlayGuardAfterShutdown"] = await RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-safety autoplay guard after shutdown");
                result["ownerCountsAfterShutdown"] = await RuntimeSafetyOwnerCountsOnMainThreadAsync(operations, "runtime-safety owner counts after");
                RuntimeSafetyGuardSnapshot guardAfter = RuntimeSafetyGuardSnapshot.From(result["guardAfterShutdown"]);
                RuntimeSafetyPlayGuardSnapshot playGuardAfterShutdown = RuntimeSafetyPlayGuardSnapshot.From(result["playGuardAfterShutdown"]);
                RuntimeSafetyAutoPlayGuardSnapshot autoPlayGuardAfterShutdown = RuntimeSafetyAutoPlayGuardSnapshot.From(result["autoPlayGuardAfterShutdown"]);
                RuntimeSafetyOwnerCountsSnapshot ownersAfter = RuntimeSafetyOwnerCountsSnapshot.From(result["ownerCountsAfterShutdown"]);

                bool beforeOwnerCountsHealthy = ownersBefore.Forms >= 0 && ownersBefore.Bridge >= 0
                    && ownersBefore.Safety == 3 && ownersBefore.Forms > 0 && ownersBefore.Bridge > 0;
                bool afterOwnerCountsHealthy = ownersAfter.Forms == 0 && ownersAfter.Bridge == 0
                    && ownersAfter.Safety == 3;
                bool playGuardPassed = playGuardBefore.MatchesProof && playGuardAfterReinit.MatchesProof
                    && playGuardAfterShutdown.MatchesProof
                    && string.Equals(playGuardBefore.PlayMethodIdentity, playGuardAfterReinit.PlayMethodIdentity, StringComparison.Ordinal)
                    && string.Equals(playGuardBefore.PlayMethodIdentity, playGuardAfterShutdown.PlayMethodIdentity, StringComparison.Ordinal);
                bool autoPlayGuardPassed = autoPlayGuardBefore.MatchesProof && autoPlayGuardAfterReinit.MatchesProof
                    && autoPlayGuardAfterShutdown.MatchesProof
                    && string.Equals(autoPlayGuardBefore.MethodIdentity, autoPlayGuardAfterReinit.MethodIdentity, StringComparison.Ordinal)
                    && string.Equals(autoPlayGuardBefore.MethodIdentity, autoPlayGuardAfterShutdown.MethodIdentity, StringComparison.Ordinal);
                bool afterReinitOwnerCountsHealthy = ownersAfterReinit.Forms == ownersBefore.Forms
                    && ownersAfterReinit.Bridge == ownersBefore.Bridge
                    && ownersAfterReinit.Safety == 3;
                result["ownerCountsBeforeHealthy"] = beforeOwnerCountsHealthy;
                result["ownerCountsAfterReinitHealthy"] = afterReinitOwnerCountsHealthy;
                result["ownerCountsBeforeForms"] = ownersBefore.Forms;
                result["ownerCountsBeforeBridge"] = ownersBefore.Bridge;
                result["ownerCountsBeforeSafety"] = ownersBefore.Safety;
                result["ownerCountsAfterShutdownHealthy"] = afterOwnerCountsHealthy;
                result["playGuardPassed"] = playGuardPassed;
                result["autoPlayGuardPassed"] = autoPlayGuardPassed;
                bool guardPassed = guardBefore.MatchesProof && guardAfter.MatchesProof
                    && string.Equals(guardBefore.RemoveMethodIdentity, guardAfter.RemoveMethodIdentity, StringComparison.Ordinal)
                    && guardBefore.PrefixCount == 1 && guardAfter.PrefixCount == 1
                    && playGuardPassed && autoPlayGuardPassed
                    && beforeOwnerCountsHealthy && afterReinitOwnerCountsHealthy && afterOwnerCountsHealthy;
                result["guardPassed"] = guardPassed;
                if (!guardPassed)
                    throw new InvalidOperationException("Harmony guard/owner evidence did not match the frozen contract");

                Dictionary<string, object?> beforeRemove = await InvokeOnMainThreadWithTimeoutAsync(() => RuntimeSafetyFullSnapshot(player, target), "runtime-safety remove before", operations);
                RuntimeSafetyCommandEvidence removeEvidence = await CaptureRuntimeCommandAsync(() => PowerCmd.Remove(wrathMarker), "runtime-safety PowerCmd.Remove", operations, finalExpectedRejectionRoots);
                result["removeProbe"] = RuntimeSafetyProbeJson("PowerCmd.Remove(current WatcherMod.Wrath marker)", beforeRemove, removeEvidence);
                if (!removeEvidence.Settled)
                    throw new InvalidOperationException("PowerCmd.Remove did not settle; refusing to reuse the possibly polluted combat");
                if (!removeEvidence.ExpectedRejection)
                    throw new InvalidOperationException("PowerCmd.Remove did not report an explicit Forms unavailable + restart rejection");
                Dictionary<string, object?> afterRemove = await InvokeOnMainThreadWithTimeoutAsync(() => RuntimeSafetyFullSnapshot(player, target), "runtime-safety remove after", operations);
                RuntimeSafetyProbeEvidence removeProbe = RuntimeSafetyFinalizeProbe((Dictionary<string, object?>)result["removeProbe"]!, beforeRemove, afterRemove, requireMarkerPreserved: true);
                if (!removeProbe.Passed)
                    throw new InvalidOperationException("PowerCmd.Remove mutated state or did not settle: " + removeProbe.Failure);

                Creature dealer = await InvokeOnMainThreadWithTimeoutAsync(() => player.Creature.CombatState?.HittableEnemies.FirstOrDefault() ?? throw new InvalidOperationException("No enemy dealer"), "runtime-safety enemy dealer", operations);
                Dictionary<string, object?> beforeDamage = await InvokeOnMainThreadWithTimeoutAsync(() => RuntimeSafetyFullSnapshot(player, target), "runtime-safety damage before", operations);
                RuntimeSafetyCommandEvidence damageEvidence = await CaptureRuntimeCommandAsync(() => CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), player.Creature, 1m, ValueProp.Unpowered, dealer), "runtime-safety CreatureCmd.Damage", operations, finalExpectedRejectionRoots);
                result["damageProbe"] = RuntimeSafetyProbeJson("CreatureCmd.Damage(player, 1, Unpowered, real enemy)", beforeDamage, damageEvidence);
                if (!damageEvidence.Settled)
                    throw new InvalidOperationException("CreatureCmd.Damage did not settle; refusing to reuse the possibly polluted combat");
                if (!damageEvidence.ExpectedRejection)
                    throw new InvalidOperationException("CreatureCmd.Damage did not report an explicit Forms unavailable + restart rejection");
                Dictionary<string, object?> afterDamage = await InvokeOnMainThreadWithTimeoutAsync(() => RuntimeSafetyFullSnapshot(player, target), "runtime-safety damage after", operations);
                RuntimeSafetyProbeEvidence damageProbe = RuntimeSafetyFinalizeProbe((Dictionary<string, object?>)result["damageProbe"]!, beforeDamage, afterDamage, requireMarkerPreserved: false);
                if (!damageProbe.Passed)
                    throw new InvalidOperationException("CreatureCmd.Damage mutated state or did not settle: " + damageProbe.Failure);

                Dictionary<string, object?> beforeAmount = await InvokeOnMainThreadWithTimeoutAsync(() => RuntimeSafetyFullSnapshot(player, target), "runtime-safety amount before", operations);
                RuntimeSafetyCommandEvidence amountEvidence = await CaptureRuntimeCommandAsync(() => PowerCmd.ModifyAmount(new ThrowingPlayerChoiceContext(), strength, 5m, player.Creature, null, silent: true), "runtime-safety PowerCmd.ModifyAmount", operations, finalExpectedRejectionRoots);
                result["powerAmountProbe"] = RuntimeSafetyProbeJson("PowerCmd.ModifyAmount(existing StrengthPower, +5)", beforeAmount, amountEvidence);
                if (!amountEvidence.Settled)
                    throw new InvalidOperationException("PowerCmd.ModifyAmount did not settle; refusing to reuse the possibly polluted combat");
                if (!amountEvidence.ExpectedRejection)
                    throw new InvalidOperationException("PowerCmd.ModifyAmount did not report an explicit Forms unavailable + restart rejection");
                Dictionary<string, object?> afterAmount = await InvokeOnMainThreadWithTimeoutAsync(() => RuntimeSafetyFullSnapshot(player, target), "runtime-safety amount after", operations);
                RuntimeSafetyProbeEvidence amountProbe = RuntimeSafetyFinalizeProbe((Dictionary<string, object?>)result["powerAmountProbe"]!, beforeAmount, afterAmount, requireMarkerPreserved: false);
                if (!amountProbe.Passed)
                    throw new InvalidOperationException("PowerCmd.ModifyAmount mutated state or did not settle: " + amountProbe.Failure);

                Dictionary<string, object?> autoPlayProbe = await RuntimeSafetyAutoPlayProbeAsync(
                    player, target, autoPlayCard, RuntimeSafetyAutoPlayExpectation.Rejected,
                    operations, finalExpectedRejectionRoots, "runtime-safety automatic strike");
                result["autoPlayProbe"] = autoPlayProbe;
                if (autoPlayProbe["passed"] is not true)
                    throw new InvalidOperationException("CardCmd.AutoPlay did not reject without side effects: " + autoPlayProbe["failure"]);

                Dictionary<string, object?> deadOwnerProbe = await RuntimeSafetyAutoPlayProbeAsync(
                    player, target, autoPlayCard, RuntimeSafetyAutoPlayExpectation.DeadOwnerNoOp,
                    operations, finalExpectedRejectionRoots, "runtime-safety dead-owner automatic strike");
                result["deadOwnerAutoPlayProbe"] = deadOwnerProbe;
                if (deadOwnerProbe["passed"] is not true)
                    throw new InvalidOperationException("Dead-owner CardCmd.AutoPlay did not preserve the native no-op: " + deadOwnerProbe["failure"]);

                bool allProbesPassed = guardPassed && removeProbe.Passed && damageProbe.Passed && amountProbe.Passed
                    && autoPlayProbe["passed"] is true && deadOwnerProbe["passed"] is true;
                result["passed"] = allProbesPassed;
                result["status"] = allProbesPassed ? "passed" : "failed";
                if (!allProbesPassed)
                    result["failure"] = "One or more runtime-safety probes did not produce the expected fail-closed evidence";
            }
            catch (Exception exception)
            {
                result["status"] = "failed";
                result["passed"] = false;
                result["failure"] = exception.ToString();
            }
            finally
            {
                await RuntimeSafetyDrainAndCleanupAsync(result, operations, runManager, unobservedFaults, faultsAtStart, finalExpectedRejectionRoots);
                result["faultsObservedAtScenarioEnd"] = unobservedFaults.Count;
                result["completedUtc"] = DateTimeOffset.UtcNow.ToString("O");
            }
            return result;
        }

        private static async Task<Dictionary<string, object?>> RunRuntimeUnselectedAsync(
            NGame game,
            ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
            List<Exception> finalExpectedRejectionRoots)
        {
            var result = RuntimeSafetyBaseResult("unselected");
            int faultsAtStart = unobservedFaults.Count;
            var operations = new List<DetachedOperation>();
            RunManager? runManager = null;
            try
            {
                await WaitWithTimeoutAsync(() => game.GameStartupComplete, TimeSpan.FromSeconds(RuntimeSafetyRunTimeoutSeconds), "runtime-unselected startup", operations);
                await RuntimeSafetyBindOnMainThreadAsync(result, operations, "runtime-unselected bind before");

                result["productionIdentity"] = await CaptureFormsAssemblyIdentityAsync(operations);
                if (!(result["productionIdentity"] is Dictionary<string, object?> identity)
                    || !(identity.TryGetValue("passed", out object? identityPassed) && identityPassed is true))
                    throw new InvalidOperationException("Loaded Forms assembly identity could not be proven");
                result["guardBefore"] = await RuntimeSafetyGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected guard before");
                result["playGuardBefore"] = await RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected play guard before");
                result["autoPlayGuardBefore"] = await RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected autoplay guard before");
                result["ownerCountsBefore"] = await RuntimeSafetyOwnerCountsOnMainThreadAsync(operations, "runtime-unselected owner counts before");
                RuntimeSafetyGuardSnapshot guardBefore = RuntimeSafetyGuardSnapshot.From(result["guardBefore"]);
                RuntimeSafetyPlayGuardSnapshot playGuardBefore = RuntimeSafetyPlayGuardSnapshot.From(result["playGuardBefore"]);
                RuntimeSafetyAutoPlayGuardSnapshot autoPlayGuardBefore = RuntimeSafetyAutoPlayGuardSnapshot.From(result["autoPlayGuardBefore"]);
                RuntimeSafetyOwnerCountsSnapshot ownersBefore = RuntimeSafetyOwnerCountsSnapshot.From(result["ownerCountsBefore"]);
                await InvokeOnMainThreadWithTimeoutAsync(() =>
                {
                    MethodInfo initialize = typeof(Forms.FormsCode.MainFile).GetMethod(
                        "Initialize",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        Type.EmptyTypes,
                        null)
                        ?? throw new MissingMethodException("Forms.FormsCode.MainFile.Initialize()");
                    initialize.Invoke(null, null);
                    return true;
                }, "runtime-unselected repeated production Initialize", operations);
                result["playGuardAfterReinit"] = await RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected play guard after reinit");
                RuntimeSafetyPlayGuardSnapshot playGuardAfterReinit = RuntimeSafetyPlayGuardSnapshot.From(result["playGuardAfterReinit"]);
                result["autoPlayGuardAfterReinit"] = await RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected autoplay guard after reinit");
                RuntimeSafetyAutoPlayGuardSnapshot autoPlayGuardAfterReinit = RuntimeSafetyAutoPlayGuardSnapshot.From(result["autoPlayGuardAfterReinit"]);
                result["ownerCountsAfterReinit"] = await RuntimeSafetyOwnerCountsOnMainThreadAsync(operations, "runtime-unselected owner counts after reinit");
                RuntimeSafetyOwnerCountsSnapshot ownersAfterReinit = RuntimeSafetyOwnerCountsSnapshot.From(result["ownerCountsAfterReinit"]);

                runManager = await InvokeOnMainThreadWithTimeoutAsync(() => RunManager.Instance, "runtime-unselected RunManager", operations);
                await InvokeOnMainThreadWithTimeoutAsync(() =>
                {
                    if (runManager.IsInProgress) runManager.CleanUp(graceful: false);
                    return true;
                }, "runtime-unselected initial cleanup", operations);

                CharacterModel character = await InvokeOnMainThreadWithTimeoutAsync(FindWatcherCharacter, "runtime-unselected Watcher character", operations);
                IReadOnlyList<ActModel> acts = await InvokeOnMainThreadWithTimeoutAsync(ActModel.GetDefaultList, "runtime-unselected default acts", operations);
                EncounterModel encounter = await InvokeOnMainThreadWithTimeoutAsync(FindRuntimeSafetyCubexEncounter, "runtime-unselected Cubex encounter", operations);
                result["encounter"] = encounter.Id.Entry;

                Task<RunState> startRun = await InvokeOnMainThreadWithTimeoutAsync(
                    () => game.StartNewSingleplayerRun(Player.CreateForNewRun(character, SaveManager.Instance.GenerateUnlockStateFromProgress(), 1UL), shouldSave: false, acts, Array.Empty<ModifierModel>(), FixedSeed, GameMode.Standard, isCustomGame: true, ascensionLevel: 0),
                    "runtime-unselected start ordinary run", operations);
                await AwaitOperationWithTimeoutAsync(startRun, TimeSpan.FromSeconds(RuntimeSafetyRunTimeoutSeconds), "runtime-unselected run creation", terminalOnFailure: true, detachedOperations: operations);
                await WaitForConditionWithTimeoutAsync(game, () => runManager.IsInProgress && runManager.DebugOnlyGetState()?.Players.Count > 0, TimeSpan.FromSeconds(RuntimeSafetyRunTimeoutSeconds), "runtime-unselected run setup", operations);
                RunState runState = await InvokeOnMainThreadWithTimeoutAsync(() => runManager.DebugOnlyGetState() ?? throw new InvalidOperationException("RunState unavailable"), "runtime-unselected RunState", operations);
                Player player = await InvokeOnMainThreadWithTimeoutAsync(() => runState.Players.FirstOrDefault() ?? throw new InvalidOperationException("No local player"), "runtime-unselected player", operations);
                Task enterRoom = await InvokeOnMainThreadWithTimeoutAsync(() => runManager.EnterRoomDebug(encounter.RoomType, MapPointType.Unassigned, encounter.ToMutable(), showTransition: false), "runtime-unselected enter Cubex", operations);
                await AwaitOperationWithTimeoutAsync(enterRoom, TimeSpan.FromSeconds(RuntimeSafetyCombatTimeoutSeconds), "runtime-unselected Cubex entry", terminalOnFailure: true, detachedOperations: operations);
                await WaitForConditionWithTimeoutAsync(game, () => CombatManager.Instance.IsInProgress, TimeSpan.FromSeconds(RuntimeSafetyCombatTimeoutSeconds), "runtime-unselected combat start", operations);
                await WaitForConditionWithTimeoutAsync(game, () => player.PlayerCombatState?.Phase == PlayerTurnPhase.Play, TimeSpan.FromSeconds(RuntimeSafetyCombatTimeoutSeconds), "runtime-unselected play phase", operations);
                await WaitForConditionWithTimeoutAsync(game, () => FormStanceWatcherBridge.IsAvailable, TimeSpan.FromSeconds(RuntimeSafetyBindTimeoutSeconds), "runtime-unselected bridge bound", operations);

                Creature? target = await InvokeOnMainThreadWithTimeoutAsync(() => FindFirstHittableEnemy(player, preferNoArtifact: true), "runtime-unselected target", operations);
                BindingLossCardRun enterRun = await PlayBindingLossCardAsync(runManager, player, target, "runtime-unselected-enter-wrath", () => FindCardByTypeName("WatcherMod.WatcherCrescendo"), "WatcherMod.WatcherCrescendo", unobservedFaults, faultsAtStart, operations, recordPreflightDiagnostics: true);
                result["entry"] = BindingLossRunEvidence(enterRun);
                if (!enterRun.Passed)
                    throw new InvalidOperationException("Real Crescendo did not complete: " + (enterRun.Failure ?? "unknown"));
                BindingLossRawStanceEvidence entered = ReadBindingLossRawStance(enterRun.After);
                string[] carriers = ReadStringArray(enterRun.After, "formCarrierTypes");
                string[] effects = ReadStringArray(enterRun.After, "formEffectTypes");
                result["entryRawStance"] = entered.ToJson();
                result["entryCarrierTypes"] = carriers;
                result["entryEffectTypes"] = effects;
                result["selectedBefore"] = enterRun.After.TryGetValue("formModeSelected", out object? selectedValue) && selectedValue is true;
                if (runState.Modifiers.Any(modifier => modifier is FormStanceModifier))
                    throw new InvalidOperationException("Unselected run unexpectedly carries FormStanceModifier");
                if (result["selectedBefore"] is true)
                    throw new InvalidOperationException("Unselected run unexpectedly reports FormStanceMode selected");
                if (!entered.Determinate || !string.Equals(entered.Classification, "Wrath", StringComparison.Ordinal))
                    throw new InvalidOperationException("Real Crescendo did not prove native Wrath: " + entered.Classification);
                if (carriers.Length != 0 || effects.Length != 0)
                    throw new InvalidOperationException("Unselected run unexpectedly created Forms carrier/effect powers");

                await RuntimeSafetyEnsureEnergyAsync(player, operations, "runtime-unselected energy fixture");
                // Prepare actual cards and hand placement before Shutdown. Manual controls use
                // their real PlayCardAction; the automatic control calls the native CardCmd path.
                RuntimeSafetyPreparedCard strikePrepared = await RuntimeSafetyPrepareCardAsync(player, target, RuntimeSafetyStrikeEntry, operations, "runtime-unselected prepare strike");
                RuntimeSafetyPreparedCard tranquilityPrepared = await RuntimeSafetyPrepareCardAsync(player, target, RuntimeSafetyTranquilityEntry, operations, "runtime-unselected prepare tranquility");
                CardModel autoPlayCard = await RuntimeSafetyCreateCardAsync(player, RuntimeSafetyStrikeEntry, operations, "runtime-unselected prepare automatic strike");
                RuntimeSafetyExpectedDamage expectedStrike = await RuntimeSafetyExpectedStrikeDamageAsync(player, strikePrepared.BaseDamage, operations);
                result["strikeExpectedDamage"] = expectedStrike.Expected;
                result["strikeExpectedEvidence"] = new Dictionary<string, object?>
                {
                    ["baseDamage"] = strikePrepared.BaseDamage,
                    ["additive"] = expectedStrike.Evidence.Additive,
                    ["multiplier"] = expectedStrike.Evidence.Multiplier,
                    ["contributors"] = expectedStrike.Evidence.Contributors,
                    ["unexpectedPowerTypes"] = expectedStrike.Evidence.Unexpected
                };
                if (expectedStrike.Evidence.Unexpected.Length != 0)
                    throw new InvalidOperationException("Unexpected owner powers would invalidate the computed Strike expectation: "
                        + string.Join(", ", expectedStrike.Evidence.Unexpected));

                await InvokeOnMainThreadWithTimeoutAsync(() => { Forms.FormsCode.MainFile.Shutdown(); return true; }, "runtime-unselected production Shutdown", operations);
                await WaitForConditionWithTimeoutAsync(game, () => !FormStanceWatcherBridge.IsAvailable, TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds), "runtime-unselected bridge unavailable", operations);
                result["bridgeBoundAfterShutdown"] = FormStanceWatcherBridge.IsAvailable;
                result["unavailableReason"] = FormStanceWatcherBridge.UnavailableReason;
                result["guardAfterShutdown"] = await RuntimeSafetyGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected guard after");
                result["playGuardAfterShutdown"] = await RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected play guard after shutdown");
                result["autoPlayGuardAfterShutdown"] = await RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(operations, "runtime-unselected autoplay guard after shutdown");
                result["ownerCountsAfterShutdown"] = await RuntimeSafetyOwnerCountsOnMainThreadAsync(operations, "runtime-unselected owner counts after");
                RuntimeSafetyGuardSnapshot guardAfter = RuntimeSafetyGuardSnapshot.From(result["guardAfterShutdown"]);
                RuntimeSafetyPlayGuardSnapshot playGuardAfterShutdown = RuntimeSafetyPlayGuardSnapshot.From(result["playGuardAfterShutdown"]);
                RuntimeSafetyAutoPlayGuardSnapshot autoPlayGuardAfterShutdown = RuntimeSafetyAutoPlayGuardSnapshot.From(result["autoPlayGuardAfterShutdown"]);
                RuntimeSafetyOwnerCountsSnapshot ownersAfter = RuntimeSafetyOwnerCountsSnapshot.From(result["ownerCountsAfterShutdown"]);
                bool beforeOwnerCountsHealthy = ownersBefore.Forms >= 0 && ownersBefore.Bridge >= 0
                    && ownersBefore.Safety == 3 && ownersBefore.Forms > 0 && ownersBefore.Bridge > 0;
                bool afterOwnerCountsHealthy = ownersAfter.Forms == 0 && ownersAfter.Bridge == 0
                    && ownersAfter.Safety == 3;
                bool playGuardPassed = playGuardBefore.MatchesProof && playGuardAfterReinit.MatchesProof
                    && playGuardAfterShutdown.MatchesProof
                    && string.Equals(playGuardBefore.PlayMethodIdentity, playGuardAfterReinit.PlayMethodIdentity, StringComparison.Ordinal)
                    && string.Equals(playGuardBefore.PlayMethodIdentity, playGuardAfterShutdown.PlayMethodIdentity, StringComparison.Ordinal);
                bool autoPlayGuardPassed = autoPlayGuardBefore.MatchesProof && autoPlayGuardAfterReinit.MatchesProof
                    && autoPlayGuardAfterShutdown.MatchesProof
                    && string.Equals(autoPlayGuardBefore.MethodIdentity, autoPlayGuardAfterReinit.MethodIdentity, StringComparison.Ordinal)
                    && string.Equals(autoPlayGuardBefore.MethodIdentity, autoPlayGuardAfterShutdown.MethodIdentity, StringComparison.Ordinal);
                bool afterReinitOwnerCountsHealthy = ownersAfterReinit.Forms == ownersBefore.Forms
                    && ownersAfterReinit.Bridge == ownersBefore.Bridge
                    && ownersAfterReinit.Safety == 3;
                result["ownerCountsBeforeHealthy"] = beforeOwnerCountsHealthy;
                result["ownerCountsAfterReinitHealthy"] = afterReinitOwnerCountsHealthy;
                result["ownerCountsBeforeForms"] = ownersBefore.Forms;
                result["ownerCountsBeforeBridge"] = ownersBefore.Bridge;
                result["ownerCountsBeforeSafety"] = ownersBefore.Safety;
                result["ownerCountsAfterShutdownHealthy"] = afterOwnerCountsHealthy;
                result["playGuardPassed"] = playGuardPassed;
                result["autoPlayGuardPassed"] = autoPlayGuardPassed;
                bool guardPassed = guardBefore.MatchesProof && guardAfter.MatchesProof
                    && string.Equals(guardBefore.RemoveMethodIdentity, guardAfter.RemoveMethodIdentity, StringComparison.Ordinal)
                    && guardBefore.PrefixCount == 1 && guardAfter.PrefixCount == 1
                    && playGuardPassed && autoPlayGuardPassed
                    && beforeOwnerCountsHealthy && afterReinitOwnerCountsHealthy && afterOwnerCountsHealthy;
                result["guardPassed"] = guardPassed;
                if (!guardPassed)
                    throw new InvalidOperationException("Stable guard owner did not survive the ordinary run teardown");

                RuntimeSafetyPreparedCardRun strikeRun = await RuntimeSafetyPlayPreparedCardAsync(runManager, player, target, strikePrepared, unobservedFaults, faultsAtStart, operations, "runtime-unselected-native-strike");
                result["strikeProbe"] = strikeRun.ToJson();
                if (!strikeRun.Passed)
                    throw new InvalidOperationException("Native WATCHER_STRIKE_P did not complete: " + strikeRun.Failure);

                decimal autoPlayBaseDamage = await InvokeOnMainThreadWithTimeoutAsync(
                    () => autoPlayCard.DynamicVars.Damage.BaseValue, "runtime-unselected automatic Strike base damage", operations);
                RuntimeSafetyExpectedDamage expectedAutoPlay = await RuntimeSafetyExpectedStrikeDamageAsync(
                    player, autoPlayBaseDamage, operations);
                if (expectedAutoPlay.Evidence.Unexpected.Length != 0)
                    throw new InvalidOperationException("Unexpected powers invalidate automatic Strike expectation");
                Dictionary<string, object?> autoPlayProbe = await RuntimeSafetyAutoPlayProbeAsync(
                    player, target, autoPlayCard, RuntimeSafetyAutoPlayExpectation.Played,
                    operations, finalExpectedRejectionRoots, "runtime-unselected automatic strike", expectedAutoPlay.Expected);
                result["autoPlayProbe"] = autoPlayProbe;
                if (autoPlayProbe["passed"] is not true)
                    throw new InvalidOperationException("Native automatic Strike did not play: " + autoPlayProbe["failure"]);

                RuntimeSafetyPreparedCardRun tranquilityRun = await RuntimeSafetyPlayPreparedCardAsync(runManager, player, target, tranquilityPrepared, unobservedFaults, faultsAtStart, operations, "runtime-unselected-native-tranquility");
                result["tranquilityProbe"] = tranquilityRun.ToJson();
                if (!tranquilityRun.Passed)
                    throw new InvalidOperationException("Native WatcherTranquility did not complete: " + tranquilityRun.Failure);

                BindingLossRawStanceEvidence beforeTranquility = ReadBindingLossRawStance(tranquilityRun.Before);
                BindingLossRawStanceEvidence afterTranquility = ReadBindingLossRawStance(tranquilityRun.After);
                bool stanceChangedToCalm = string.Equals(beforeTranquility.Classification, "Wrath", StringComparison.Ordinal)
                    && string.Equals(afterTranquility.Classification, "Calm", StringComparison.Ordinal);
                result["tranquilityStanceChangedToCalm"] = stanceChangedToCalm;
                if (!stanceChangedToCalm)
                    throw new InvalidOperationException("Tranquility did not move raw Wrath marker to Calm");

                int strikeDamage = TargetDamageTaken(strikeRun.Before, strikeRun.After);
                bool strikePassed = strikeRun.Passed && strikeDamage == (int)expectedStrike.Expected;
                bool tranquilityPassed = tranquilityRun.Passed && stanceChangedToCalm;
                bool allPassed = strikePassed && tranquilityPassed && guardPassed && autoPlayProbe["passed"] is true;
                result["passed"] = allPassed;
                result["status"] = allPassed ? "passed" : "failed";
                if (!allPassed)
                    result["failure"] = "Native unselected probes did not complete with expected damage/stance evidence";
            }
            catch (Exception exception)
            {
                result["status"] = "failed";
                result["passed"] = false;
                result["failure"] = exception.ToString();
            }
            finally
            {
                await RuntimeSafetyDrainAndCleanupAsync(result, operations, runManager, unobservedFaults, faultsAtStart, null);
                result["faultsObservedAtScenarioEnd"] = unobservedFaults.Count;
                result["completedUtc"] = DateTimeOffset.UtcNow.ToString("O");
            }
            return result;
        }

        private static async Task RuntimeSafetyBindOnMainThreadAsync(
            Dictionary<string, object?> result,
            List<DetachedOperation> operations,
            string description)
        {
            bool bound = await InvokeOnMainThreadWithTimeoutAsync(
                () => FormStanceWatcherBridge.TryBind() && FormStanceWatcherBridge.IsAvailable,
                description,
                operations);
            result["bridgeBoundBefore"] = bound;
            result["bridgeBoundBeforeThreadGate"] = "main-thread-gated";
            result["bridgeUnavailableReasonBefore"] = FormStanceWatcherBridge.UnavailableReason;
            if (!bound)
                throw new InvalidOperationException("Watcher bridge unavailable before runtime-safety: " + FormStanceWatcherBridge.UnavailableReason);
        }

        private static async Task<Dictionary<string, object?>> CaptureFormsAssemblyIdentityAsync(List<DetachedOperation> operations)
        {
            var evidence = new Dictionary<string, object?>
            {
                ["loaded"] = false,
                ["passed"] = false,
                ["location"] = null,
                ["sha256"] = null
            };
            try
            {
                Assembly? forms = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, "Forms", StringComparison.Ordinal));
                if (forms == null)
                    throw new InvalidOperationException("Loaded Forms assembly was not found in the current AppDomain");
                string? location = forms.Location;
                evidence["location"] = location;
                if (string.IsNullOrWhiteSpace(location) || !File.Exists(location))
                    throw new InvalidOperationException("Loaded Forms assembly Location is not a readable file: " + location);
                if (!(location.StartsWith("G:\\", StringComparison.OrdinalIgnoreCase) || location.StartsWith("G:/", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Loaded Forms assembly is not on G:: " + location);
                byte[] bytes = await File.ReadAllBytesAsync(location);
                evidence["size"] = bytes.Length;
                evidence["sha256"] = Convert.ToHexString(SHA256.HashData(bytes));
                evidence["fullName"] = forms.FullName;
                evidence["loaded"] = true;
                evidence["passed"] = true;
            }
            catch (Exception exception)
            {
                evidence["failure"] = exception.ToString();
            }
            return evidence;
        }

        private static Task<Dictionary<string, object?>> RuntimeSafetyGuardEvidenceOnMainThreadAsync(
            List<DetachedOperation> operations,
            string description)
            => InvokeOnMainThreadWithTimeoutAsync(RuntimeSafetyGuardEvidence, description, operations);

        private static Task<Dictionary<string, object?>> RuntimeSafetyPlayGuardEvidenceOnMainThreadAsync(
            List<DetachedOperation> operations,
            string description)
            => InvokeOnMainThreadWithTimeoutAsync(RuntimeSafetyPlayGuardEvidence, description, operations);

        private static Task<Dictionary<string, object?>> RuntimeSafetyAutoPlayGuardEvidenceOnMainThreadAsync(
            List<DetachedOperation> operations,
            string description)
            => InvokeOnMainThreadWithTimeoutAsync(RuntimeSafetyAutoPlayGuardEvidence, description, operations);

        private static Task<Dictionary<string, object?>> RuntimeSafetyOwnerCountsOnMainThreadAsync(
            List<DetachedOperation> operations,
            string description)
            => InvokeOnMainThreadWithTimeoutAsync(RuntimeSafetyOwnerCounts, description, operations);

        private static async Task RuntimeSafetyDrainAndCleanupAsync(
            Dictionary<string, object?> result,
            List<DetachedOperation> operations,
            RunManager? runManager,
            ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
            int faultsAtStart,
            IReadOnlyCollection<Exception>? expectedRejections)
        {
            bool cleanupAllowed = true;
            if (operations.Count > 0)
            {
                try
                {
                    cleanupAllowed = await DrainDetachedOperationsAsync(operations, result);
                }
                catch (Exception drainException)
                {
                    cleanupAllowed = false;
                    result["detachedDrainFailure"] = drainException.ToString();
                }
            }
            result["cleanup"] = cleanupAllowed ? "completed" : "skipped";
            if (!cleanupAllowed)
            {
                result["cleanupSkipReason"] = "detached operation did not settle within bounded drain";
                result["status"] = "failed";
                result["passed"] = false;
            }
            if (cleanupAllowed && runManager != null)
            {
                var cleanupOperations = new List<DetachedOperation>();
                try
                {
                    await InvokeOnMainThreadWithTimeoutAsync(() =>
                    {
                        if (runManager.IsInProgress) runManager.CleanUp(graceful: false);
                        return true;
                    }, "runtime-safety final cleanup", cleanupOperations);
                }
                catch (Exception cleanupException)
                {
                    result["cleanup"] = "failed";
                    result["cleanupFailure"] = cleanupException.ToString();
                    result["status"] = "failed";
                    result["passed"] = false;
                }
                if (cleanupOperations.Count > 0)
                {
                    bool cleanupDrainSettled;
                    try
                    {
                        cleanupDrainSettled = await DrainDetachedOperationsAsync(cleanupOperations, result);
                    }
                    catch (Exception drainException)
                    {
                        cleanupDrainSettled = false;
                        result["cleanupDrainFailure"] = drainException.ToString();
                    }
                    result["cleanupDrainSettled"] = cleanupDrainSettled;
                    if (!cleanupDrainSettled)
                    {
                        result["status"] = "failed";
                        result["passed"] = false;
                    }
                }
            }
            ApplyUnobservedFaultGate(result, unobservedFaults, faultsAtStart, "runtime-safety", expectedRejections);
            if (result.TryGetValue("unobservedFaultGatePassed", out object? gatePassed) && gatePassed is false)
            {
                result["passed"] = false;
                result["status"] = "failed";
            }
        }

        private static async Task RuntimeSafetyEnsureEnergyAsync(Player player, List<DetachedOperation> operations, string description)
        {
            int before = await InvokeOnMainThreadWithTimeoutAsync(() => player.PlayerCombatState?.Energy ?? 0, description + " read", operations);
            decimal gain = Math.Max(0, RuntimeSafetyFixtureMinimumEnergy - before);
            Task gainTask = await InvokeOnMainThreadWithTimeoutAsync(() => gain > 0 ? PlayerCmd.GainEnergy(gain, player) : Task.CompletedTask, description + " submit", operations);
            await AwaitOperationWithTimeoutAsync(gainTask, TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds), description, terminalOnFailure: true, detachedOperations: operations);
            int after = await InvokeOnMainThreadWithTimeoutAsync(() => player.PlayerCombatState?.Energy ?? 0, description + " verify", operations);
            if (after < RuntimeSafetyFixtureMinimumEnergy)
                throw new InvalidOperationException(description + " did not reach minimum: " + before + " -> " + after);
        }

        private static async Task<RuntimeSafetyCommandEvidence> CaptureRuntimeCommandAsync(
            Func<Task> invoke,
            string description,
            List<DetachedOperation> operations,
            List<Exception> expectedRejections)
        {
            var evidence = new RuntimeSafetyCommandEvidence(description);
            try
            {
                Task task = await InvokeOnMainThreadWithTimeoutAsync(invoke, description + " submit", operations);
                evidence.Submitted = true;
                await ObserveRuntimeCommandAsync(task, description, evidence, operations, expectedRejections);
            }
            catch (Exception exception)
            {
                evidence.SubmitException = exception.ToString();
                evidence.FaultRoot = exception;
                evidence.TimedOut = exception is TimeoutException or MainThreadGateException { Phase: "timeout" };
                evidence.Settled = !evidence.TimedOut;
                evidence.SynchronousSubmissionFailure = true;
                RuntimeSafetyRecordExpectedRoot(exception, expectedRejections);
            }
            return evidence;
        }

        private static async Task<RuntimeSafetyCommandEvidence> CaptureRuntimeCommandAsync<T>(
            Func<Task<T>> invoke,
            string description,
            List<DetachedOperation> operations,
            List<Exception> expectedRejections)
        {
            var evidence = new RuntimeSafetyCommandEvidence(description);
            try
            {
                Task<T> task = await InvokeOnMainThreadWithTimeoutAsync(invoke, description + " submit", operations);
                evidence.Submitted = true;
                await ObserveRuntimeCommandAsync(task, description, evidence, operations, expectedRejections);
            }
            catch (Exception exception)
            {
                evidence.SubmitException = exception.ToString();
                evidence.FaultRoot = exception;
                evidence.TimedOut = exception is TimeoutException or MainThreadGateException { Phase: "timeout" };
                evidence.Settled = !evidence.TimedOut;
                evidence.SynchronousSubmissionFailure = true;
                RuntimeSafetyRecordExpectedRoot(exception, expectedRejections);
            }
            return evidence;
        }

        private static async Task ObserveRuntimeCommandAsync(
            Task task,
            string description,
            RuntimeSafetyCommandEvidence evidence,
            List<DetachedOperation> operations,
            List<Exception> expectedRejections)
        {
            if (!task.IsCompleted)
            {
                using CancellationTokenSource timeoutSource = new();
                Task timeout = Task.Delay(TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds), timeoutSource.Token);
                Task completed = await Task.WhenAny(task, timeout);
                timeoutSource.Cancel();
                if (completed != task)
                {
                    evidence.Settled = false;
                    evidence.TimedOut = true;
                    var detached = new DetachedOperation(task, description);
                    operations.Add(detached);
                    ObserveDetachedTask(detached);
                    return;
                }
            }

            evidence.Settled = task.IsCompleted;
            if (task.IsFaulted && task.Exception is AggregateException fault)
            {
                evidence.Faulted = true;
                evidence.Exception = fault.ToString();
                evidence.FaultRoot = fault;
                RuntimeSafetyRecordExpectedRoot(fault, expectedRejections);
            }
            else if (task.IsCanceled)
            {
                evidence.Cancelled = true;
            }
            else if (task.IsCompletedSuccessfully)
            {
                evidence.Completed = true;
            }
            await Task.CompletedTask;
        }

        private static void RuntimeSafetyRecordExpectedRoot(Exception exception, List<Exception> expected)
        {
            if (BindingLossFaultMentionsFormsRestart(exception) && !expected.Contains(exception))
                expected.Add(exception);
        }

        private static Dictionary<string, object?> RuntimeSafetyProbeJson(
            string command,
            Dictionary<string, object?> before,
            RuntimeSafetyCommandEvidence evidence)
            => new()
            {
                ["command"] = command,
                ["before"] = before,
                ["evidence"] = evidence.ToJson(),
                ["after"] = null,
                ["afterPending"] = true
            };

        private static RuntimeSafetyProbeEvidence RuntimeSafetyFinalizeProbe(
            Dictionary<string, object?> probe,
            Dictionary<string, object?> before,
            Dictionary<string, object?> after,
            bool requireMarkerPreserved)
        {
            bool settled = probe.TryGetValue("evidence", out object? evidenceValue)
                && evidenceValue is Dictionary<string, object?> evidence
                && evidence.TryGetValue("settled", out object? settledValue)
                && settledValue is true;
            if (!settled)
            {
                // Do not read a pseudo-after or reuse the possibly polluted combat.
                probe["afterPending"] = true;
                probe["passed"] = false;
                probe["failure"] = "command did not settle; combat may be polluted";
                return new RuntimeSafetyProbeEvidence(false, "command did not settle; combat may be polluted", false, false);
            }
            return RuntimeSafetyEvaluateProbe(probe, before, after, requireMarkerPreserved);
        }

        private static RuntimeSafetyProbeEvidence RuntimeSafetyEvaluateProbe(
            Dictionary<string, object?> probe,
            Dictionary<string, object?> before,
            Dictionary<string, object?> after,
            bool requireMarkerPreserved)
        {
            probe["after"] = after;
            probe["afterPending"] = false;
            bool unchanged = RuntimeSafetySnapshotsUnchanged(before, after);
            bool markerPreserved = !requireMarkerPreserved
                || ReadStringArray(after, "ownerPowerRawMarkerFullNames").Contains(WatcherWrathMarkerFullName);
            bool passed = unchanged && markerPreserved;
            probe["stateUnchanged"] = unchanged;
            probe["markerPreserved"] = markerPreserved;
            probe["passed"] = passed;
            probe["failure"] = passed ? null : "before/after state comparison failed";
            return new RuntimeSafetyProbeEvidence(passed, passed ? null : "before/after state comparison failed", unchanged, markerPreserved);
        }

        private static bool RuntimeSafetySnapshotsUnchanged(
            Dictionary<string, object?> before,
            Dictionary<string, object?> after)
        {
            if (ReadPlayerHp(before) == int.MinValue || ReadPlayerHp(after) == int.MinValue
                || ReadPlayerBlock(before) == int.MinValue || ReadPlayerBlock(after) == int.MinValue
                || ReadEnergy(before) == int.MinValue || ReadEnergy(after) == int.MinValue)
                return false;
            if (ReadPlayerHp(before) != ReadPlayerHp(after)) return false;
            if (ReadPlayerBlock(before) != ReadPlayerBlock(after)) return false;
            if (ReadEnergy(before) != ReadEnergy(after)) return false;

            Dictionary<string, int> beforeAmounts = ReadFullNamePowerAmounts(before);
            Dictionary<string, int> afterAmounts = ReadFullNamePowerAmounts(after);
            if (beforeAmounts.Count == 0 || afterAmounts.Count == 0) return false;
            if (!beforeAmounts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .SequenceEqual(afterAmounts.OrderBy(pair => pair.Key, StringComparer.Ordinal)))
                return false;

            string[] beforeMarkers = ReadStringArray(before, "ownerPowerRawMarkerFullNames");
            string[] afterMarkers = ReadStringArray(after, "ownerPowerRawMarkerFullNames");
            if (!beforeMarkers.OrderBy(name => name, StringComparer.Ordinal)
                    .SequenceEqual(afterMarkers.OrderBy(name => name, StringComparer.Ordinal)))
                return false;

            Dictionary<string, int> beforeMarkerAmounts = ReadFullNameMarkerAmounts(before);
            Dictionary<string, int> afterMarkerAmounts = ReadFullNameMarkerAmounts(after);
            return beforeMarkerAmounts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .SequenceEqual(afterMarkerAmounts.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        }

        private static Dictionary<string, int> ReadFullNamePowerAmounts(Dictionary<string, object?> snapshot)
        {
            var amounts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (!snapshot.TryGetValue("ownerPowerFullNameAmounts", out object? value)
                || value is not Dictionary<string, int> typed)
                return amounts;
            foreach (KeyValuePair<string, int> pair in typed)
                amounts[pair.Key] = pair.Value;
            return amounts;
        }

        private static Dictionary<string, int> ReadFullNameMarkerAmounts(Dictionary<string, object?> snapshot)
        {
            var amounts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (!snapshot.TryGetValue("ownerPowerRawMarkerAmounts", out object? value)
                || value is not Dictionary<string, int> typed)
                return amounts;
            foreach (KeyValuePair<string, int> pair in typed)
                amounts[pair.Key] = pair.Value;
            return amounts;
        }

        private static Dictionary<string, object?> RuntimeSafetyFullSnapshot(Player player, Creature? target)
        {
            Dictionary<string, object?> snapshot = BindingLossSnapshot(player, target);
            var amounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (PowerModel power in player.Creature.Powers)
            {
                string fullName = power.GetType().FullName ?? power.GetType().Name;
                amounts[fullName] = amounts.TryGetValue(fullName, out int existing) ? existing + power.Amount : power.Amount;
            }
            snapshot["ownerPowerFullNameAmounts"] = amounts;
            return snapshot;
        }

        private static async Task<RuntimeSafetyExpectedDamage> RuntimeSafetyExpectedStrikeDamageAsync(
            Player player,
            decimal baseDamage,
            List<DetachedOperation> operations)
        {
            RuntimeSafetyMultiplierEvidence evidence = await InvokeOnMainThreadWithTimeoutAsync(
                () => RuntimeSafetyComputeMultiplier(player),
                "runtime-safety strike multiplier",
                operations);
            // Engine order is authoritative: Hook.ModifyDamageInternal applies all additive
            // contributions first (StrengthPower returns Amount), then all multiplicative ones
            // (WatcherMod.Wrath returns 2x when the owner is the dealer). No value is hardcoded.
            decimal expected = (baseDamage + evidence.Additive) * evidence.Multiplier;
            return new RuntimeSafetyExpectedDamage(expected, evidence);
        }

        private static RuntimeSafetyMultiplierEvidence RuntimeSafetyComputeMultiplier(Player player)
        {
            decimal multiplier = 1m;
            decimal additive = 0m;
            var contributors = new List<string>();
            var unexpected = new List<string>();
            foreach (PowerModel power in player.Creature.Powers)
            {
                string fullName = power.GetType().FullName ?? power.GetType().Name;
                if (string.Equals(fullName, WatcherWrathMarkerFullName, StringComparison.Ordinal))
                {
                    multiplier *= 2m;
                    contributors.Add(fullName + ":2x");
                    continue;
                }
                if (power.GetType() == typeof(StrengthPower))
                {
                    additive += power.Amount;
                    contributors.Add(fullName + ":+" + power.Amount.ToString(CultureInfo.InvariantCulture));
                    continue;
                }
                if (string.Equals(fullName, "WatcherMod.Calm", StringComparison.Ordinal)
                    || string.Equals(fullName, "WatcherMod.Divinity", StringComparison.Ordinal))
                    continue;
                unexpected.Add(fullName);
            }
            return new RuntimeSafetyMultiplierEvidence(multiplier, additive, contributors.ToArray(), unexpected.ToArray());
        }

        private enum RuntimeSafetyAutoPlayExpectation
        {
            Rejected,
            Played,
            DeadOwnerNoOp
        }

        private static async Task<Dictionary<string, object?>> RuntimeSafetyAutoPlayProbeAsync(
            Player player,
            Creature? target,
            CardModel card,
            RuntimeSafetyAutoPlayExpectation expectation,
            List<DetachedOperation> operations,
            List<Exception> expectedRejections,
            string description,
            decimal? expectedDamage = null)
        {
            const string command = "CardCmd.AutoPlay(ThrowingPlayerChoiceContext, actual WATCHER_STRIKE_P, real enemy, Default, false, true)";
            var probe = new Dictionary<string, object?>
            {
                ["command"] = command,
                ["expectation"] = expectation.ToString(),
                ["passed"] = false,
                ["afterPending"] = true
            };
            int? originalHp = null;
            bool restoreAllowed = true;
            try
            {
                if (expectation == RuntimeSafetyAutoPlayExpectation.DeadOwnerNoOp)
                {
                    originalHp = await InvokeOnMainThreadWithTimeoutAsync(() => player.Creature.CurrentHp,
                        description + " fixture HP before", operations);
                    if (originalHp.Value <= 0)
                        throw new InvalidOperationException("Dead-owner fixture requires an initially living owner");
                    await InvokeOnMainThreadWithTimeoutAsync(() =>
                    {
                        // Change only HP, not the combat lifetime/death pipeline. The snapshot below
                        // must prove this remains a selected, unavailable, current LIVE combat.
                        player.Creature.SetCurrentHpInternal(0m);
                        return true;
                    }, description + " fixture set dead owner", operations);
                }

                RuntimeSafetyAutoPlaySnapshot before = await InvokeOnMainThreadWithTimeoutAsync(
                    () => RuntimeSafetyCaptureAutoPlaySnapshot(player, target, card), description + " before", operations);
                probe["before"] = before.State;
                bool deadOwner = expectation == RuntimeSafetyAutoPlayExpectation.DeadOwnerNoOp;
                bool selected = expectation != RuntimeSafetyAutoPlayExpectation.Played;
                if (before.State["combatCurrentLive"] is not true || before.State["combatOverOrEnding"] is not false
                    || before.State["formBridgeAvailable"] is not false
                    || before.State["playerDead"] is not bool wasDead || wasDead != deadOwner
                    || before.State["formModeSelected"] is not bool wasSelected || wasSelected != selected
                    || before.State["selectedFormsCombatUnavailable"] is not bool unavailable || unavailable != selected
                    || before.CardPile != PileType.Hand)
                    throw new InvalidOperationException("Automatic command fixture does not prove the requested live selected/dead/hand preconditions");
                if (!selected && (!expectedDamage.HasValue || expectedDamage.Value <= 0m))
                    throw new InvalidOperationException("Automatic positive control needs a positive native damage expectation");

                // No direct prefix invocation, reflection shortcut, or synthetic completed Task.
                RuntimeSafetyCommandEvidence evidence = await CaptureRuntimeCommandAsync(
                    () => CardCmd.AutoPlay(new ThrowingPlayerChoiceContext(), card, target,
                        AutoPlayType.Default, skipXCapture: false, skipCardPileVisuals: true),
                    description, operations, expectedRejections);
                probe = RuntimeSafetyProbeJson(command, before.State, evidence);
                probe["expectation"] = expectation.ToString();
                probe["passed"] = false;
                restoreAllowed = evidence.Settled;
                if (!evidence.Settled)
                {
                    probe["failure"] = "automatic command did not settle; do not read after or restore/reuse the combat";
                    return probe;
                }

                RuntimeSafetyAutoPlaySnapshot after = await InvokeOnMainThreadWithTimeoutAsync(
                    () => RuntimeSafetyCaptureAutoPlaySnapshot(player, target, card), description + " after", operations);
                probe["after"] = after.State;
                probe["afterPending"] = false;
                var history = new BindingLossCardHistoryEvidence(
                    RuntimeSafetyStrikeEntry, before.State["cardTypeFullName"]?.ToString() ?? "unknown",
                    before.State["cardInstanceIdentity"]?.ToString() ?? "unknown", true,
                    before.CardHistory.StartedCount, after.CardHistory.StartedCount,
                    before.CardHistory.FinishedCount, after.CardHistory.FinishedCount);
                probe["actualCardHistory"] = history.ToJson();
                bool historyUnchanged = before.CardHistory == after.CardHistory
                    && before.TotalStarted == after.TotalStarted && before.TotalFinished == after.TotalFinished
                    && before.AutoStarted == after.AutoStarted && before.AutoFinished == after.AutoFinished
                    && before.HistoryEntries.SequenceEqual(after.HistoryEntries, ReferenceEqualityComparer.Instance);
                bool pilesUnchanged = RuntimeSafetyPileReferencesUnchanged(before.Piles, after.Piles)
                    && before.CardPile == after.CardPile;
                bool creaturesUnchanged = RuntimeSafetyCreatureSnapshotsUnchanged(before.State, after.State);
                bool historyAdvanced = after.CardHistory.StartedCount > before.CardHistory.StartedCount
                    && after.CardHistory.FinishedCount > before.CardHistory.FinishedCount
                    && after.AutoStarted > before.AutoStarted && after.AutoFinished > before.AutoFinished;
                bool currentLiveAfter = after.State["combatCurrentLive"] is true
                    && after.State["combatOverOrEnding"] is false;
                bool completed = evidence.Submitted && evidence.Completed && !evidence.Faulted
                    && !evidence.Cancelled && !evidence.TimedOut && !evidence.SynchronousSubmissionFailure;
                probe["historyUnchanged"] = historyUnchanged;
                probe["pilesUnchanged"] = pilesUnchanged;
                probe["creaturesUnchanged"] = creaturesUnchanged;
                probe["automaticHistoryAdvanced"] = historyAdvanced;
                probe["currentLiveAfter"] = currentLiveAfter;

                bool passed;
                if (expectation == RuntimeSafetyAutoPlayExpectation.Played)
                {
                    bool playerUnchanged = RuntimeSafetySnapshotsUnchanged(before.State, after.State)
                        && !PlayerHpOrBlockChanged(before.State, after.State);
                    int actualDamage = TargetDamageTaken(before.State, after.State);
                    bool cardReachedResultPile = after.CardPile is PileType.Discard or PileType.Exhaust;
                    bool noFormsEffects = ReadStringArray(after.State, "formCarrierTypes").Length == 0
                        && ReadStringArray(after.State, "formEffectTypes").Length == 0;
                    passed = completed && currentLiveAfter && historyAdvanced && cardReachedResultPile
                        && playerUnchanged && noFormsEffects && actualDamage == expectedDamage.Value;
                    probe["expectedDamage"] = expectedDamage;
                    probe["actualDamage"] = actualDamage;
                    probe["playerStateUnchanged"] = playerUnchanged;
                    probe["cardReachedResultPile"] = cardReachedResultPile;
                    probe["noFormsEffects"] = noFormsEffects;
                    probe["stateUnchanged"] = playerUnchanged && creaturesUnchanged && historyUnchanged && pilesUnchanged;
                    probe["markerPreserved"] = ReadStringArray(after.State, "ownerPowerRawMarkerFullNames")
                        .Contains(WatcherWrathMarkerFullName);
                }
                else
                {
                    RuntimeSafetyProbeEvidence unchanged = RuntimeSafetyFinalizeProbe(
                        probe, before.State, after.State, requireMarkerPreserved: true);
                    bool stateUnchanged = unchanged.Passed && creaturesUnchanged && historyUnchanged && pilesUnchanged;
                    bool expectedOutcome = deadOwner ? completed
                        : evidence.Submitted && evidence.Faulted && !evidence.SynchronousSubmissionFailure
                            && evidence.ExpectedRejection;
                    passed = expectedOutcome && stateUnchanged && currentLiveAfter
                        && after.State["playerDead"] is bool isDead && isDead == deadOwner;
                    probe["stateUnchanged"] = stateUnchanged;
                }
                probe["passed"] = passed;
                probe["failure"] = passed ? null : "automatic command outcome/history/piles/creature/resource evidence did not match " + expectation;
            }
            catch (Exception exception)
            {
                if (exception is TimeoutException or MainThreadGateException { Phase: "timeout" })
                    restoreAllowed = false;
                probe["passed"] = false;
                probe["failure"] = exception.ToString();
            }
            finally
            {
                if (originalHp.HasValue)
                {
                    probe["fixtureOriginalHp"] = originalHp.Value;
                    probe["fixtureRestored"] = false;
                    if (restoreAllowed)
                    {
                        try
                        {
                            bool restored = await InvokeOnMainThreadWithTimeoutAsync(() =>
                            {
                                player.Creature.SetCurrentHpInternal(originalHp.Value);
                                return player.Creature.CurrentHp == originalHp.Value && !player.Creature.IsDead;
                            }, description + " restore fixture HP", operations);
                            probe["fixtureRestored"] = restored;
                            if (!restored)
                            {
                                probe["passed"] = false;
                                probe["failure"] = AppendFailure(probe["failure"]?.ToString(), "dead-owner fixture HP restoration failed");
                            }
                        }
                        catch (Exception exception)
                        {
                            probe["passed"] = false;
                            probe["failure"] = AppendFailure(probe["failure"]?.ToString(), "dead-owner fixture restore: " + exception);
                        }
                    }
                    else
                    {
                        probe["passed"] = false;
                        probe["fixtureRestoreSkipped"] = "pending operation; defer to bounded drain/cleanup";
                    }
                }
            }
            return probe;
        }

        private static RuntimeSafetyAutoPlaySnapshot RuntimeSafetyCaptureAutoPlaySnapshot(
            Player player, Creature? target, CardModel card)
        {
            PlayerCombatState combat = player.PlayerCombatState
                ?? throw new InvalidOperationException("Automatic command snapshot has no player combat state");
            if (!ReferenceEquals(card.Owner, player) || target == null)
                throw new InvalidOperationException("Automatic command requires the actual owner and target");
            Dictionary<string, object?> state = RuntimeSafetyFullSnapshot(player, target);
            var piles = combat.AllPiles.ToDictionary(pile => pile.Type, pile => pile.Cards.ToArray());
            state["allCardPiles"] = piles.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value
                .Select(item => item.Id.Entry + "@" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item).ToString("x8", CultureInfo.InvariantCulture)).ToArray());
            state["cardPile"] = card.Pile?.Type.ToString() ?? "none";
            state["cardInstanceIdentity"] = BindingLossCardInstanceIdentity(card);
            state["cardTypeFullName"] = card.GetType().FullName ?? card.GetType().Name;
            CombatManager manager = CombatManager.Instance;
            state["combatCurrentLive"] = manager.IsCurrentLiveCombat(manager.CurrentCombatId)
                && ReferenceEquals(player.Creature.CombatState, manager.DebugOnlyGetState());
            state["combatOverOrEnding"] = manager.IsOverOrEnding;
            state["selectedFormsCombatUnavailable"] = FormStanceMode.IsSelectedFormsCombatUnavailable(
                card.CombatState ?? player.Creature.CombatState);
            BindingLossCardReferenceCounts cardHistory = ReadBindingLossCardReferenceCounts(card);
            int totalStarted = manager.History.CardPlaysStarted.Count();
            int totalFinished = manager.History.CardPlaysFinished.Count();
            int autoStarted = manager.History.CardPlaysStarted.Count(entry => ReferenceEquals(entry.CardPlay.Card, card) && entry.CardPlay.IsAutoPlay);
            int autoFinished = manager.History.CardPlaysFinished.Count(entry => ReferenceEquals(entry.CardPlay.Card, card) && entry.CardPlay.IsAutoPlay);
            object[] historyEntries = manager.History.Entries.Cast<object>().ToArray();
            state["totalHistoryEntries"] = historyEntries.Length;
            state["totalCardPlaysStarted"] = totalStarted;
            state["totalCardPlaysFinished"] = totalFinished;
            state["automaticCardPlaysStarted"] = autoStarted;
            state["automaticCardPlaysFinished"] = autoFinished;
            return new RuntimeSafetyAutoPlaySnapshot(state, piles, card.Pile?.Type, cardHistory,
                totalStarted, totalFinished, autoStarted, autoFinished, historyEntries);
        }

        private static bool RuntimeSafetyPileReferencesUnchanged(
            Dictionary<PileType, CardModel[]> before, Dictionary<PileType, CardModel[]> after)
        {
            if (before.Count != after.Count)
                return false;
            foreach (KeyValuePair<PileType, CardModel[]> pair in before)
            {
                if (!after.TryGetValue(pair.Key, out CardModel[]? cards) || pair.Value.Length != cards.Length)
                    return false;
                for (int index = 0; index < cards.Length; index++)
                    if (!ReferenceEquals(pair.Value[index], cards[index]))
                        return false;
            }
            return true;
        }

        private static bool RuntimeSafetyCreatureSnapshotsUnchanged(
            Dictionary<string, object?> before, Dictionary<string, object?> after)
        {
            if (before["player"] is not CreatureEvidence beforePlayer || after["player"] is not CreatureEvidence afterPlayer
                || before["target"] is not CreatureEvidence beforeTarget || after["target"] is not CreatureEvidence afterTarget
                || before["enemies"] is not CreatureEvidence[] beforeEnemies || after["enemies"] is not CreatureEvidence[] afterEnemies
                || beforeEnemies.Length != afterEnemies.Length)
                return false;
            return SameCreature(beforePlayer, afterPlayer) && SameCreature(beforeTarget, afterTarget)
                && beforeEnemies.Zip(afterEnemies, SameCreature).All(same => same);

            static bool SameCreature(CreatureEvidence left, CreatureEvidence right)
                => left.CombatId == right.CombatId && left.Type == right.Type
                    && left.CurrentHp == right.CurrentHp && left.MaxHp == right.MaxHp
                    && left.Block == right.Block && left.IsDead == right.IsDead
                    && left.PowerTypes.OrderBy(type => type, StringComparer.Ordinal)
                        .SequenceEqual(right.PowerTypes.OrderBy(type => type, StringComparer.Ordinal))
                    && left.PowerAmounts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .SequenceEqual(right.PowerAmounts.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        }

        private sealed record RuntimeSafetyAutoPlaySnapshot(
            Dictionary<string, object?> State,
            Dictionary<PileType, CardModel[]> Piles,
            PileType? CardPile,
            BindingLossCardReferenceCounts CardHistory,
            int TotalStarted,
            int TotalFinished,
            int AutoStarted,
            int AutoFinished,
            object[] HistoryEntries);

        private static async Task<CardModel> RuntimeSafetyCreateCardAsync(
            Player player,
            string cardEntry,
            List<DetachedOperation> operations,
            string description)
        {
            // NetCombatCardDb registers a mutable card through its combat pile subscription
            // (OnPileContentsChanged). PlayCardAction resolves the card id in its constructor,
            // so the real CardModel must be in Hand before the action is built.
            CardModel card = await InvokeOnMainThreadWithTimeoutAsync(
                () =>
                {
                    CardModel canonical = cardEntry == RuntimeSafetyStrikeEntry
                        ? FindCardByEntry(cardEntry)
                        : FindCardByTypeName(cardEntry);
                    return player.Creature.CombatState?.CreateCard(canonical, player)
                        ?? throw new InvalidOperationException("CombatState was unavailable while preparing " + cardEntry);
                },
                description + " create combat card",
                operations);
            Task addCard = await InvokeOnMainThreadWithTimeoutAsync(
                () => CardPileCmd.Add(card, PileType.Hand, skipVisuals: true),
                description + " add card to hand",
                operations);
            await AwaitOperationWithTimeoutAsync(
                addCard,
                TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds),
                description + " card injection",
                terminalOnFailure: true,
                detachedOperations: operations);
            bool inHand = await InvokeOnMainThreadWithTimeoutAsync(
                () => card.Pile?.Type == PileType.Hand,
                description + " verify card hand pile",
                operations);
            if (!inHand)
                throw new InvalidOperationException(cardEntry + " was not added to the hand before the command");
            return card;
        }

        private static async Task<RuntimeSafetyPreparedCard> RuntimeSafetyPrepareCardAsync(
            Player player,
            Creature? target,
            string cardEntry,
            List<DetachedOperation> operations,
            string description)
        {
            CardModel card = await RuntimeSafetyCreateCardAsync(player, cardEntry, operations, description);
            return await InvokeOnMainThreadWithTimeoutAsync(
                () =>
                {
                    Creature? effectiveTarget = card.TargetType switch
                    {
                        TargetType.AnyEnemy => target ?? player.Creature.CombatState?.HittableEnemies.FirstOrDefault(),
                        _ => null
                    };
                    var action = new PlayCardAction(card, effectiveTarget);
                    // Tranquility has no Damage var; only a real attack card exposes one. A missing
                    // var must stay an explicit sentinel, never a fabricated 0.
                    decimal baseDamage = cardEntry == RuntimeSafetyStrikeEntry
                        ? card.DynamicVars.Damage.BaseValue
                        : -1m;
                    return new RuntimeSafetyPreparedCard(cardEntry, card, action, effectiveTarget, baseDamage);
                },
                description + " create PlayCardAction",
                operations);
        }

        private static async Task<RuntimeSafetyPreparedCardRun> RuntimeSafetyPlayPreparedCardAsync(
            RunManager runManager,
            Player player,
            Creature? target,
            RuntimeSafetyPreparedCard prepared,
            ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
            int faultsAtStart,
            List<DetachedOperation> operations,
            string label)
        {
            Dictionary<string, object?> before = new();
            Dictionary<string, object?> after = new();
            Dictionary<string, object?> actionResult = new() { ["status"] = "not-started", ["failure"] = null };
            string? failure = null;
            bool actionFailure = false;
            int executionObserved = 0;
            BindingLossCardHistoryEvidence? history = null;
            try
            {
                before = await InvokeOnMainThreadWithTimeoutAsync(() => BindingLossSnapshot(player, target), "runtime-safety snapshot before " + label, operations);
                CardModel card = prepared.Card;
                BindingLossCardReferenceCounts beforeHistory = await InvokeOnMainThreadWithTimeoutAsync(
                    () => ReadBindingLossCardReferenceCounts(card),
                    "runtime-safety read before history " + prepared.CardEntry,
                    operations);
                actionResult = await InvokeOnMainThreadWithTimeoutAsync(
                    () => CreateActionResult(prepared.Action),
                    "runtime-safety record prepared action " + prepared.CardEntry,
                    operations);
                await InvokeOnMainThreadWithTimeoutAsync(
                    () =>
                    {
                        prepared.Action.BeforeExecuted += executing =>
                        {
                            if (ReferenceEquals(executing, prepared.Action))
                                System.Threading.Interlocked.Exchange(ref executionObserved, 1);
                        };
                        runManager.ActionQueueSynchronizer.RequestEnqueue(prepared.Action);
                        return true;
                    },
                    "runtime-safety enqueue prepared card " + prepared.CardEntry,
                    operations);
                try
                {
                    await AwaitOperationWithTimeoutAsync(
                        prepared.Action.CompletionTask,
                        TimeSpan.FromSeconds(RuntimeSafetyProbeTimeoutSeconds),
                        prepared.CardEntry + " prepared completion",
                        terminalOnFailure: true,
                        detachedOperations: operations);
                }
                catch (Exception exception)
                {
                    actionFailure = true;
                    failure = exception.ToString();
                    await TryCancelActionAsync(prepared.Action, actionResult, prepared.CardEntry + " prepared action failed", exception, operations);
                }

                await RecordActionEvidenceAsync(prepared.Action, actionResult, actionResult["failure"]?.ToString(), operations);
                string cardPileAfter = await InvokeOnMainThreadWithTimeoutAsync(
                    () => card.Pile?.Type.ToString() ?? "none",
                    "runtime-safety read prepared card pile " + prepared.CardEntry,
                    operations);
                bool cardLeftHand = !string.Equals(cardPileAfter, PileType.None.ToString(), StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(cardPileAfter, PileType.Hand.ToString(), StringComparison.Ordinal);
                actionResult["cardPileAfter"] = cardPileAfter;
                actionResult["cardLeftHand"] = cardLeftHand;

                UnobservedFaultEvidence[] faultsDuringAction = unobservedFaults.Skip(faultsAtStart).ToArray();
                ActionRuntimeSnapshot runtime = await ReadActionRuntimeAsync(prepared.Action, "runtime-safety evaluate prepared " + prepared.CardEntry, operations);
                bool executed = System.Threading.Volatile.Read(ref executionObserved) == 1
                    && runtime.State == GameActionState.Finished;
                bool settled = runtime.CompletionIsCompleted;
                BindingLossCardReferenceCounts afterHistory = await InvokeOnMainThreadWithTimeoutAsync(
                    () => ReadBindingLossCardReferenceCounts(card),
                    "runtime-safety read after history " + prepared.CardEntry,
                    operations);
                history = new BindingLossCardHistoryEvidence(
                    prepared.CardEntry,
                    card.GetType().FullName ?? card.GetType().Name,
                    BindingLossCardInstanceIdentity(card),
                    true,
                    beforeHistory.StartedCount,
                    afterHistory.StartedCount,
                    beforeHistory.FinishedCount,
                    afterHistory.FinishedCount);
                after = await InvokeOnMainThreadWithTimeoutAsync(() => BindingLossSnapshot(player, target), "runtime-safety snapshot after " + label, operations);
                bool historyDelta = history.AfterStartedCount > history.BeforeStartedCount
                    && history.AfterFinishedCount > history.BeforeFinishedCount;
                bool passed = !actionFailure
                    && runtime.IsSuccessful
                    && executed
                    && settled
                    && cardLeftHand
                    && historyDelta
                    && faultsDuringAction.Length == 0;
                if (!passed)
                    failure = AppendFailure(failure, BuildActionFailure(actionResult, faultsDuringAction.Length > 0));
                return new RuntimeSafetyPreparedCardRun(label, prepared.CardEntry, before, after, actionResult, passed, failure, history);
            }
            catch (Exception exception)
            {
                failure = AppendFailure(failure, exception.ToString());
                return new RuntimeSafetyPreparedCardRun(label, prepared.CardEntry, before, after, actionResult, false, failure, history);
            }
        }

        private static EncounterModel FindRuntimeSafetyCubexEncounter()
        {
            EncounterModel? encounter = ModelDb.AllEncounters.FirstOrDefault(model => string.Equals(model.GetType().FullName, CubexEncounterFullName, StringComparison.Ordinal));
            return encounter ?? throw new InvalidOperationException("Current Cubex encounter was not found in ModelDb.AllEncounters: " + CubexEncounterFullName);
        }

        private static Dictionary<string, object?> RuntimeSafetyGuardEvidence()
        {
            var evidence = new Dictionary<string, object?>
            {
                ["owner"] = RuntimeSafetyOwner,
                ["removeMethodFound"] = false,
                ["removeMethodIdentity"] = null,
                ["prefixCount"] = 0,
                ["prefixOwner"] = null,
                ["prefixPatchType"] = null,
                ["prefixMethodName"] = null,
                ["prefixIsExactGuard"] = false
            };
            try
            {
                MethodInfo? remove = typeof(PowerCmd).GetMethod(nameof(PowerCmd.Remove), BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PowerModel) }, null);
                evidence["removeMethodFound"] = remove != null;
                evidence["removeMethodIdentity"] = remove?.ToString();
                if (remove == null) return evidence;
                HarmonyLib.Patches? info = Harmony.GetPatchInfo(remove);
                int count = 0;
                string? owner = null;
                string? patchType = null;
                string? patchMethodName = null;
                if (info != null)
                {
                    foreach (HarmonyLib.Patch patch in info.Prefixes)
                    {
                        if (!string.Equals(patch.owner, RuntimeSafetyOwner, StringComparison.Ordinal)) continue;
                        count++;
                        owner = patch.owner;
                        MethodBase? method = patch.PatchMethod;
                        patchType = method?.DeclaringType?.FullName;
                        patchMethodName = method?.Name;
                    }
                }
                evidence["prefixCount"] = count;
                evidence["prefixOwner"] = owner;
                evidence["prefixPatchType"] = patchType;
                evidence["prefixMethodName"] = patchMethodName;
                evidence["prefixIsExactGuard"] = count == 1
                    && string.Equals(owner, RuntimeSafetyOwner, StringComparison.Ordinal)
                    && string.Equals(patchType, RuntimeSafetyGuardPrefixFullName, StringComparison.Ordinal)
                    && string.Equals(patchMethodName, RuntimeSafetyGuardPrefixMethodName, StringComparison.Ordinal);
            }
            catch (Exception exception)
            {
                evidence["failure"] = exception.ToString();
            }
            return evidence;
        }

        private static Dictionary<string, object?> RuntimeSafetyPlayGuardEvidence()
        {
            var evidence = new Dictionary<string, object?>
            {
                ["owner"] = RuntimeSafetyOwner,
                ["playMethodFound"] = false,
                ["playPatchedBySafetyOwner"] = false,
                ["prefixCount"] = 0,
                ["prefixOwner"] = null,
                ["prefixPatchType"] = null,
                ["prefixMethodName"] = null,
                ["playMethodIdentity"] = null,
                ["targetDeclaringType"] = null,
                ["targetMethodName"] = null,
                ["targetReturnType"] = null,
                ["parameterCount"] = -1
            };
            try
            {
                MethodInfo? play = typeof(PlayCardAction).GetMethod(
                    RuntimeSafetyPlayTargetMethodName,
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    Type.EmptyTypes,
                    null);
                evidence["playMethodFound"] = play != null;
                if (play == null) return evidence;

                evidence["playMethodIdentity"] = play.ToString();
                evidence["targetDeclaringType"] = play.DeclaringType?.FullName;
                evidence["targetMethodName"] = play.Name;
                evidence["targetReturnType"] = play.ReturnType.FullName;
                evidence["parameterCount"] = play.GetParameters().Length;

                int count = 0;
                string? owner = null;
                string? patchType = null;
                string? patchMethodName = null;
                HarmonyLib.Patches? info = Harmony.GetPatchInfo(play);
                if (info != null)
                {
                    foreach (HarmonyLib.Patch patch in info.Prefixes)
                    {
                        if (!string.Equals(patch.owner, RuntimeSafetyOwner, StringComparison.Ordinal)) continue;
                        count++;
                        owner = patch.owner;
                        MethodBase? method = patch.PatchMethod;
                        patchType = method?.DeclaringType?.FullName;
                        patchMethodName = method?.Name;
                    }
                }
                evidence["prefixCount"] = count;
                evidence["prefixOwner"] = owner;
                evidence["prefixPatchType"] = patchType;
                evidence["prefixMethodName"] = patchMethodName;
                evidence["playPatchedBySafetyOwner"] = count == 1
                    && string.Equals(owner, RuntimeSafetyOwner, StringComparison.Ordinal)
                    && string.Equals(patchType, RuntimeSafetyGuardPrefixFullName, StringComparison.Ordinal)
                    && string.Equals(patchMethodName, RuntimeSafetyPlayPrefixMethodName, StringComparison.Ordinal);
            }
            catch (Exception exception)
            {
                evidence["failure"] = exception.ToString();
            }
            return evidence;
        }

        private static Dictionary<string, object?> RuntimeSafetyAutoPlayGuardEvidence()
        {
            var evidence = new Dictionary<string, object?>
            {
                ["owner"] = RuntimeSafetyOwner,
                ["autoPlayMethodFound"] = false,
                ["autoPlayMethodIdentity"] = null,
                ["autoPlayPatchedBySafetyOwner"] = false,
                ["prefixCount"] = 0,
                ["prefixOwner"] = null,
                ["prefixPatchType"] = null,
                ["prefixMethodName"] = null,
                ["targetDeclaringType"] = null,
                ["targetMethodName"] = null,
                ["targetReturnType"] = null,
                ["targetIsStatic"] = false,
                ["parameterTypes"] = Array.Empty<string>()
            };
            try
            {
                MethodInfo? autoPlay = typeof(CardCmd).GetMethod(nameof(CardCmd.AutoPlay),
                    BindingFlags.Public | BindingFlags.Static, null, RuntimeSafetyAutoPlayParameterTypes, null);
                evidence["autoPlayMethodFound"] = autoPlay != null;
                if (autoPlay == null) return evidence;
                evidence["autoPlayMethodIdentity"] = autoPlay.ToString();
                evidence["targetDeclaringType"] = autoPlay.DeclaringType?.FullName;
                evidence["targetMethodName"] = autoPlay.Name;
                evidence["targetReturnType"] = autoPlay.ReturnType.FullName;
                evidence["targetIsStatic"] = autoPlay.IsStatic;
                evidence["parameterTypes"] = autoPlay.GetParameters()
                    .Select(parameter => parameter.ParameterType.FullName ?? parameter.ParameterType.Name).ToArray();
                HarmonyLib.Patches? info = Harmony.GetPatchInfo(autoPlay);
                HarmonyLib.Patch[] prefixes = info?.Prefixes
                    .Where(patch => string.Equals(patch.owner, RuntimeSafetyOwner, StringComparison.Ordinal)).ToArray()
                    ?? Array.Empty<HarmonyLib.Patch>();
                evidence["prefixCount"] = prefixes.Length;
                if (prefixes.Length == 1)
                {
                    HarmonyLib.Patch prefix = prefixes[0];
                    evidence["prefixOwner"] = prefix.owner;
                    evidence["prefixPatchType"] = prefix.PatchMethod.DeclaringType?.FullName;
                    evidence["prefixMethodName"] = prefix.PatchMethod.Name;
                    evidence["autoPlayPatchedBySafetyOwner"] =
                        string.Equals(prefix.PatchMethod.DeclaringType?.FullName, RuntimeSafetyGuardPrefixFullName, StringComparison.Ordinal)
                        && string.Equals(prefix.PatchMethod.Name, RuntimeSafetyAutoPlayPrefixMethodName, StringComparison.Ordinal);
                }
            }
            catch (Exception exception)
            {
                evidence["failure"] = exception.ToString();
            }
            return evidence;
        }

        private static Dictionary<string, object?> RuntimeSafetyOwnerCounts()
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [RuntimeFormsOwner] = 0,
                [RuntimeBridgeOwner] = 0,
                [RuntimeSafetyOwner] = 0
            };
            try
            {
                foreach (MethodBase method in Harmony.GetAllPatchedMethods())
                {
                    HarmonyLib.Patches? info = Harmony.GetPatchInfo(method);
                    if (info == null) continue;
                    foreach (HarmonyLib.Patch patch in info.Prefixes)
                        if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                    foreach (HarmonyLib.Patch patch in info.Postfixes)
                        if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                    foreach (HarmonyLib.Patch patch in info.Transpilers)
                        if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                    foreach (HarmonyLib.Patch patch in info.Finalizers)
                        if (counts.ContainsKey(patch.owner)) counts[patch.owner]++;
                }
            }
            catch (Exception exception)
            {
                counts["failure"] = -1;
                FormsNativeSmoke.MainFile.Logger.Error("runtime-safety owner counting failed: " + exception);
            }
            return counts.ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
        }

        private static Dictionary<string, object?> RuntimeSafetyBaseResult(string scenario) => new()
        {
            ["testOnly"] = true,
            ["scenario"] = scenario,
            ["status"] = "failed",
            ["passed"] = false,
            ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["failure"] = "not-started"
        };

        private static RuntimeSafetyReportWriteResult WriteRuntimeSafetyJson(string mode, Dictionary<string, object?> payload)
        {
            string? configured = System.Environment.GetEnvironmentVariable(RuntimeSafetyReportEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(configured))
            {
                const string failure = "SPIRE1_FORM_SMOKE_REPORT is not configured";
                FormsNativeSmoke.MainFile.Logger.Error("runtime-safety report environment variable is not configured");
                payload["reportWriteFailure"] = failure;
                return new RuntimeSafetyReportWriteResult(false, null, failure);
            }
            try
            {
                string directory = Path.GetFullPath(configured);
                if (!directory.StartsWith("G:\\", StringComparison.OrdinalIgnoreCase) && !directory.StartsWith("G:/", StringComparison.OrdinalIgnoreCase))
                {
                    string failure = "refusing runtime-safety JSON outside G: " + directory;
                    payload["reportWriteFailure"] = failure;
                    return new RuntimeSafetyReportWriteResult(false, null, failure);
                }
                Directory.CreateDirectory(directory);
                string fileName = mode switch
                {
                    "safety" => "forms-runtime-safety.json",
                    "unselected" => "forms-runtime-unselected.json",
                    _ => "forms-runtime-invalid.json"
                };
                string path = Path.Combine(directory, fileName);
                File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
                return new RuntimeSafetyReportWriteResult(true, path, null);
            }
            catch (Exception exception)
            {
                payload["reportWriteFailure"] = exception.ToString();
                FormsNativeSmoke.MainFile.Logger.Error("runtime-safety JSON write failed: " + exception);
                return new RuntimeSafetyReportWriteResult(false, null, exception.ToString());
            }
        }

        private sealed record RuntimeSafetyReportWriteResult(bool Succeeded, string? FilePath, string? Failure);

        private sealed class RuntimeSafetyCommandEvidence
        {
            public RuntimeSafetyCommandEvidence(string description) => Description = description;
            public string Description { get; }
            public bool Submitted { get; set; }
            public bool Settled { get; set; }
            public bool TimedOut { get; set; }
            public bool Faulted { get; set; }
            public bool Cancelled { get; set; }
            public bool Completed { get; set; }
            public bool SynchronousSubmissionFailure { get; set; }
            public System.Exception? FaultRoot { get; set; }
            public bool ExpectedRejection => Settled && !TimedOut && !Cancelled && !Completed
                && BindingLossFaultMentionsFormsRestart(FaultRoot);
            public string? Exception { get; set; }
            public string? SubmitException { get; set; }

            public Dictionary<string, object?> ToJson() => new()
            {
                ["description"] = Description,
                ["submitted"] = Submitted,
                ["settled"] = Settled,
                ["timedOut"] = TimedOut,
                ["faulted"] = Faulted,
                ["cancelled"] = Cancelled,
                ["completed"] = Completed,
                ["synchronousSubmissionFailure"] = SynchronousSubmissionFailure,
                ["expectedFormsUnavailableRestart"] = ExpectedRejection,
                ["exceptionType"] = Faulted ? "faulted-task" : SynchronousSubmissionFailure ? "synchronous-submission" : null,
                ["exception"] = Exception,
                ["submitException"] = SubmitException
            };
        }

        private sealed record RuntimeSafetyProbeEvidence(
            bool Passed,
            string? Failure,
            bool StateUnchanged,
            bool MarkerPreserved)
        {
            internal Dictionary<string, object?> ToJson() => new()
            {
                ["passed"] = Passed,
                ["failure"] = Failure,
                ["stateUnchanged"] = StateUnchanged,
                ["markerPreserved"] = MarkerPreserved
            };
        }

        private sealed record RuntimeSafetyGuardSnapshot(
            bool RemoveMethodFound,
            string? RemoveMethodIdentity,
            int PrefixCount,
            string? PrefixOwner,
            string? PrefixPatchType,
            string? PrefixMethodName,
            bool PrefixIsExactGuard)
        {
            public static RuntimeSafetyGuardSnapshot From(object? value)
            {
                if (value is not Dictionary<string, object?> evidence)
                    return new RuntimeSafetyGuardSnapshot(false, null, 0, null, null, null, false);
                return new RuntimeSafetyGuardSnapshot(
                    evidence.TryGetValue("removeMethodFound", out object? found) && found is true,
                    evidence.TryGetValue("removeMethodIdentity", out object? identity) ? identity?.ToString() : null,
                    evidence.TryGetValue("prefixCount", out object? count) && count is int i ? i : 0,
                    evidence.TryGetValue("prefixOwner", out object? owner) ? owner?.ToString() : null,
                    evidence.TryGetValue("prefixPatchType", out object? type) ? type?.ToString() : null,
                    evidence.TryGetValue("prefixMethodName", out object? method) ? method?.ToString() : null,
                    evidence.TryGetValue("prefixIsExactGuard", out object? exact) && exact is true);
            }

            public bool MatchesProof => RemoveMethodFound && PrefixIsExactGuard
                && PrefixCount == 1
                && string.Equals(PrefixOwner, RuntimeSafetyOwner, StringComparison.Ordinal);
        }

        private sealed record RuntimeSafetyPlayGuardSnapshot(
            bool PlayMethodFound,
            bool PlayPatchedBySafetyOwner,
            int PrefixCount,
            string? PrefixOwner,
            string? PrefixPatchType,
            string? PrefixMethodName,
            string? PlayMethodIdentity,
            string? TargetDeclaringType,
            string? TargetMethodName,
            string? TargetReturnType,
            int ParameterCount)
        {
            public static RuntimeSafetyPlayGuardSnapshot From(object? value)
            {
                if (value is not Dictionary<string, object?> evidence)
                    return new RuntimeSafetyPlayGuardSnapshot(false, false, 0, null, null, null, null, null, null, null, -1);
                return new RuntimeSafetyPlayGuardSnapshot(
                    evidence.TryGetValue("playMethodFound", out object? found) && found is true,
                    evidence.TryGetValue("playPatchedBySafetyOwner", out object? patched) && patched is true,
                    evidence.TryGetValue("prefixCount", out object? count) && count is int i ? i : 0,
                    evidence.TryGetValue("prefixOwner", out object? owner) ? owner?.ToString() : null,
                    evidence.TryGetValue("prefixPatchType", out object? type) ? type?.ToString() : null,
                    evidence.TryGetValue("prefixMethodName", out object? method) ? method?.ToString() : null,
                    evidence.TryGetValue("playMethodIdentity", out object? identity) ? identity?.ToString() : null,
                    evidence.TryGetValue("targetDeclaringType", out object? declaringType) ? declaringType?.ToString() : null,
                    evidence.TryGetValue("targetMethodName", out object? methodName) ? methodName?.ToString() : null,
                    evidence.TryGetValue("targetReturnType", out object? returnType) ? returnType?.ToString() : null,
                    evidence.TryGetValue("parameterCount", out object? parameters) && parameters is int parameterCount ? parameterCount : -1);
            }

            public bool MatchesProof => PlayMethodFound && PlayPatchedBySafetyOwner
                && PrefixCount == 1
                && string.Equals(PrefixOwner, RuntimeSafetyOwner, StringComparison.Ordinal)
                && string.Equals(PrefixPatchType, RuntimeSafetyGuardPrefixFullName, StringComparison.Ordinal)
                && string.Equals(PrefixMethodName, RuntimeSafetyPlayPrefixMethodName, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(PlayMethodIdentity)
                && string.Equals(TargetDeclaringType, RuntimeSafetyPlayTargetDeclaringType, StringComparison.Ordinal)
                && string.Equals(TargetMethodName, RuntimeSafetyPlayTargetMethodName, StringComparison.Ordinal)
                && string.Equals(TargetReturnType, RuntimeSafetyPlayTargetReturnType, StringComparison.Ordinal)
                && ParameterCount == 0;
        }

        private sealed record RuntimeSafetyAutoPlayGuardSnapshot(string? MethodIdentity, bool MatchesProof)
        {
            public static RuntimeSafetyAutoPlayGuardSnapshot From(object? value)
            {
                if (value is not Dictionary<string, object?> evidence)
                    return new RuntimeSafetyAutoPlayGuardSnapshot(null, false);
                string? identity = evidence.TryGetValue("autoPlayMethodIdentity", out object? method) ? method?.ToString() : null;
                bool proof = !evidence.ContainsKey("failure")
                    && evidence.TryGetValue("autoPlayMethodFound", out object? found) && found is true
                    && evidence.TryGetValue("autoPlayPatchedBySafetyOwner", out object? patched) && patched is true
                    && evidence.TryGetValue("prefixCount", out object? count) && count is 1
                    && evidence.TryGetValue("prefixOwner", out object? owner) && Equals(owner, RuntimeSafetyOwner)
                    && evidence.TryGetValue("prefixPatchType", out object? prefixType) && Equals(prefixType, RuntimeSafetyGuardPrefixFullName)
                    && evidence.TryGetValue("prefixMethodName", out object? prefixName) && Equals(prefixName, RuntimeSafetyAutoPlayPrefixMethodName)
                    && evidence.TryGetValue("targetDeclaringType", out object? declaring) && Equals(declaring, RuntimeSafetyAutoPlayTargetDeclaringType)
                    && evidence.TryGetValue("targetMethodName", out object? name) && Equals(name, nameof(CardCmd.AutoPlay))
                    && evidence.TryGetValue("targetReturnType", out object? returns) && Equals(returns, typeof(Task).FullName)
                    && evidence.TryGetValue("targetIsStatic", out object? isStatic) && isStatic is true
                    && evidence.TryGetValue("parameterTypes", out object? parameters) && parameters is string[] types
                    && types.SequenceEqual(RuntimeSafetyAutoPlayParameterTypes.Select(type => type.FullName), StringComparer.Ordinal)
                    && !string.IsNullOrWhiteSpace(identity);
                return new RuntimeSafetyAutoPlayGuardSnapshot(identity, proof);
            }
        }

        private sealed record RuntimeSafetyOwnerCountsSnapshot(int Forms, int Bridge, int Safety)
        {
            public static RuntimeSafetyOwnerCountsSnapshot From(object? value)
            {
                if (value is not Dictionary<string, object?> counts || counts.ContainsKey("failure"))
                    return new RuntimeSafetyOwnerCountsSnapshot(-1, -1, -1);
                return new RuntimeSafetyOwnerCountsSnapshot(Read(counts, RuntimeFormsOwner), Read(counts, RuntimeBridgeOwner), Read(counts, RuntimeSafetyOwner));
            }

            private static int Read(Dictionary<string, object?> counts, string key)
                => counts.TryGetValue(key, out object? value) && value is int i ? i : -1;
        }

        private sealed record RuntimeSafetyMultiplierEvidence(decimal Multiplier, decimal Additive, string[] Contributors, string[] Unexpected);

        private sealed record RuntimeSafetyExpectedDamage(decimal Expected, RuntimeSafetyMultiplierEvidence Evidence);

        private sealed record RuntimeSafetyPreparedCard(
            string CardEntry,
            CardModel Card,
            PlayCardAction Action,
            Creature? Target,
            decimal BaseDamage);

        private sealed record RuntimeSafetyPreparedCardRun(
            string Label,
            string CardEntry,
            Dictionary<string, object?> Before,
            Dictionary<string, object?> After,
            Dictionary<string, object?> Action,
            bool Passed,
            string? Failure,
            BindingLossCardHistoryEvidence? History)
        {
            internal Dictionary<string, object?> ToJson() => new()
            {
                ["label"] = Label,
                ["card"] = CardEntry,
                ["passed"] = Passed,
                ["failure"] = Failure,
                ["before"] = Before,
                ["after"] = After,
                ["action"] = Action,
                ["actualCardHistory"] = History?.ToJson()
            };
        }
    }
}
