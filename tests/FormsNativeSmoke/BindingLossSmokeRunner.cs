using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves;
using Forms.FormsCode;

namespace FormsNativeSmoke.Run;

/// <summary>
/// TEST-ONLY binding-loss reproduction for a selected Forms run.
///
/// Two explicitly opt-in, one-scenario-per-process cases:
///   --forms-binding-loss-terminal
///   --forms-binding-loss-shutdown
///
/// Each case first enters the REAL Watcher Wrath stance through the production Eruption card path
/// and proves the Forms carrier/effect powers plus IsAvailable. Only then it removes the bridge:
///   terminal: Assembly.Load(byte[]) of the already-loaded Watcher, then wait for the real
///             main-thread pump to consume the AssemblyLoad notification and fail closed.
///   shutdown: call the production Forms MainFile.Shutdown().
///
/// After the bridge is gone it plays the REAL next Watcher Strike and records whether the run
/// explicitly rejected it with a restart reason and produced no native Wrath multiplier / stance
/// mutation. A timeout or an unexecuted card is neither a pass nor a reproduction.
///
/// HONEST BOUNDARY: this is not a hot-swap proof. Assembly.Load(byte[]) cannot unload from the
/// default load context; the duplicate intentionally stays resident and the bridge must require a
/// process restart. This runner never fabricates a bridge state and never modifies production code.
/// </summary>
internal static partial class FormNativeSmokeRunner
{
    internal const string BindingLossTerminalScenario = "binding-loss-terminal";
    internal const string BindingLossShutdownScenario = "binding-loss-shutdown";

    private const string BindingLossEnterCardTypeName = "WatcherMod.WatcherCrescendo";
    private const string BindingLossNextCardEntry = "WATCHER_STRIKE_P";
    private const string BindingLossReportEnvironmentVariable = "SPIRE1_FORM_SMOKE_REPORT";
    private const int BindingLossTerminalTimeoutSeconds = 30;
    private const int BindingLossBindTimeoutSeconds = 120;
    private const int BindingLossActionTimeoutSeconds = 60;
    private const int BindingLossRunTimeoutSeconds = 120;
    private const int BindingLossCombatTimeoutSeconds = 120;
    private const int BindingLossCardInjectionTimeoutSeconds = 60;
    private const int BindingLossProbeEnergyMinimum = 2;

    private static readonly JsonSerializerOptions BindingLossJsonOptions = new() { WriteIndented = true };

    private sealed record BindingLossCardRun(
        string Label,
        string Card,
        Dictionary<string, object?> Before,
        Dictionary<string, object?> After,
        Dictionary<string, object?> Action,
        PlayCardAction? ActionInstance,
        bool Passed,
        string? Failure,
        int FaultsAtStart,
        Exception? ActionFaultRoot,
        UnobservedFaultEvidence[] FaultsObservedDuringAction,
        bool ActionExecutedAndSettled,
        BindingLossCardHistoryEvidence? ActualCardHistory);

    private sealed record BindingLossCardReferenceCounts(int StartedCount, int FinishedCount);

    private sealed record BindingLossCardHistoryEvidence(
        string Card,
        string CardTypeFullName,
        string CardInstanceIdentity,
        bool ObservedByCardReference,
        int BeforeStartedCount,
        int AfterStartedCount,
        int BeforeFinishedCount,
        int AfterFinishedCount)
    {
        internal Dictionary<string, object?> ToJson() => new()
        {
            ["card"] = Card,
            ["cardTypeFullName"] = CardTypeFullName,
            ["cardInstanceIdentity"] = CardInstanceIdentity,
            ["observedByCardReference"] = ObservedByCardReference,
            ["beforeStartedCount"] = BeforeStartedCount,
            ["afterStartedCount"] = AfterStartedCount,
            ["beforeFinishedCount"] = BeforeFinishedCount,
            ["afterFinishedCount"] = AfterFinishedCount
        };
    }

    // Raw native stance evidence derived only from owner Power instance FullName marker keys.
    // It never touches FormStanceWatcherBridge, its MethodInfo, Assembly, or delegates.
    private sealed record BindingLossRawStanceEvidence(
        string Classification,
        bool Determinate,
        bool Conflict,
        string[] MarkerFullNames,
        Dictionary<string, int> MarkerAmounts)
    {
        internal Dictionary<string, object?> ToJson() => new()
        {
            ["classification"] = Classification,
            ["determinate"] = Determinate,
            ["conflict"] = Conflict,
            ["markerFullNames"] = MarkerFullNames,
            ["markerAmounts"] = MarkerAmounts
        };
    }

    private static readonly string[] BindingLossNativeMarkerFullNames =
    {
        "WatcherMod.Wrath",
        "WatcherMod.Calm",
        "WatcherMod.Divinity"
    };

    private static async Task<Dictionary<string, object?>> RunBindingLossScenarioAsync(
        NGame game,
        string scenario,
        CharacterModel character,
        IReadOnlyList<ActModel> acts,
        EncounterModel encounter,
        ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
        List<Exception> finalExpectedRejectionRoots)
    {
        var result = new Dictionary<string, object?>
        {
            ["testOnly"] = true,
            ["status"] = "failed",
            ["scenario"] = scenario,
            ["formsBoundBefore"] = false,
            ["selectedBefore"] = false,
            ["bindingStateAfter"] = "unknown",
            ["unavailableReason"] = "",
            ["explicitRejection"] = false,
            ["noNativeMutation"] = false,
            ["regressionObserved"] = false,
            ["safetyPassed"] = false,
            ["failure"] = "not-started",
            ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["unobservedFaults"] = Array.Empty<string>()
        };

        int faultsAtStart = unobservedFaults.Count;
        RunManager? runManager = null;
        PlayCardAction? action = null;
        Dictionary<string, object?>? actionResult = null;
        var operations = new List<DetachedOperation>();
        var expectedRejections = new List<Exception>();
        var actionRejectionEvidence = new[]
        {
            BindingLossRejectionEvidence("binding-loss-next-watcher-strike", BindingLossNextCardEntry, null),
            BindingLossRejectionEvidence("binding-loss-stance-change-probe", "WatcherTranquility", null)
        };
        result["actionRejectionEvidence"] = actionRejectionEvidence;

        try
        {
            runManager = await InvokeOnMainThreadWithTimeoutAsync(
                () => RunManager.Instance,
                "binding-loss get RunManager instance",
                operations);
            await InvokeOnMainThreadWithTimeoutAsync(
                () =>
                {
                    if (runManager.IsInProgress)
                        runManager.CleanUp(graceful: false);
                    return true;
                },
                "binding-loss initial run cleanup",
                operations);

            Task startRun = await InvokeOnMainThreadWithTimeoutAsync(
                () => NGame.Instance.StartNewSingleplayerRun(
                    Player.CreateForNewRun(character, SaveManager.Instance.GenerateUnlockStateFromProgress(), 1UL),
                    shouldSave: false,
                    acts,
                    new[] { ModelDb.Modifier<FormStanceModifier>().ToMutable() },
                    FixedSeed,
                    GameMode.Standard,
                    isCustomGame: true,
                    ascensionLevel: 0),
                "binding-loss start singleplayer run",
                operations);
            await AwaitOperationWithTimeoutAsync(
                startRun,
                TimeSpan.FromSeconds(BindingLossRunTimeoutSeconds),
                "binding-loss run creation",
                terminalOnFailure: true,
                detachedOperations: operations);

            await WaitForConditionWithTimeoutAsync(
                game,
                () => runManager.IsInProgress && runManager.DebugOnlyGetState()?.Players.Count > 0,
                TimeSpan.FromSeconds(BindingLossRunTimeoutSeconds),
                "binding-loss run setup",
                operations);

            RunState runState = await InvokeOnMainThreadWithTimeoutAsync(
                () => runManager.DebugOnlyGetState()
                    ?? throw new InvalidOperationException("RunState was not available after starting the binding-loss run"),
                "binding-loss read run state",
                operations);
            Player player = await InvokeOnMainThreadWithTimeoutAsync(
                () => runState.Players.FirstOrDefault()
                    ?? throw new InvalidOperationException("Singleplayer run did not create a local player"),
                "binding-loss read local player",
                operations);

            Task enterRoom = await InvokeOnMainThreadWithTimeoutAsync(
                () => runManager.EnterRoomDebug(
                    encounter.RoomType,
                    MapPointType.Unassigned,
                    encounter.ToMutable(),
                    showTransition: false),
                "binding-loss enter encounter room",
                operations);
            await AwaitOperationWithTimeoutAsync(
                enterRoom,
                TimeSpan.FromSeconds(BindingLossCombatTimeoutSeconds),
                "binding-loss encounter entry",
                terminalOnFailure: true,
                detachedOperations: operations);

            await WaitForConditionWithTimeoutAsync(
                game,
                () => CombatManager.Instance.IsInProgress,
                TimeSpan.FromSeconds(BindingLossCombatTimeoutSeconds),
                "binding-loss combat start",
                operations);
            await WaitForConditionWithTimeoutAsync(
                game,
                () => player.PlayerCombatState?.Phase == PlayerTurnPhase.Play,
                TimeSpan.FromSeconds(BindingLossCombatTimeoutSeconds),
                "binding-loss player play phase",
                operations);

            bool boundBefore = await WaitForConditionResultWithTimeoutAsync(
                game,
                () => FormStanceWatcherBridge.IsAvailable,
                TimeSpan.FromSeconds(BindingLossBindTimeoutSeconds),
                "binding-loss bridge bound before",
                operations);
            result["formsBoundBefore"] = boundBefore;
            result["boundTargetsBefore"] = FormStanceWatcherBridge.BoundTargets.ToArray();
            if (!boundBefore)
            {
                result["failure"] = "Forms bridge was not Bound before the binding-loss scenario: "
                    + FormStanceWatcherBridge.UnavailableReason;
                return result;
            }

            Creature? target = await InvokeOnMainThreadWithTimeoutAsync(
                () => FindFirstHittableEnemy(player, preferNoArtifact: true),
                "binding-loss find target",
                operations);

            BindingLossCardRun enterRun = await PlayBindingLossCardAsync(
                runManager,
                player,
                target,
                "binding-loss-enter-wrath",
                () => FindCardByTypeName(BindingLossEnterCardTypeName),
                BindingLossEnterCardTypeName,
                unobservedFaults,
                faultsAtStart,
                operations,
                recordPreflightDiagnostics: true);
            result["entry"] = BindingLossRunEvidence(enterRun);
            result["entryBefore"] = enterRun.Before;
            result["entryAfter"] = enterRun.After;
            if (!enterRun.Passed)
            {
                result["failure"] = "Real Wrath entry card did not complete: " + (enterRun.Failure ?? "unknown");
                return result;
            }

            Dictionary<string, object?> entered = enterRun.After;
            bool selected = entered.TryGetValue("formModeSelected", out object? selectedValue) && selectedValue is true;
            string[] carriers = ReadStringArray(entered, "formCarrierTypes");
            string[] effects = ReadStringArray(entered, "formEffectTypes");
            string nativeStance = ReadString(entered, "nativeWatcherStance");
            BindingLossRawStanceEvidence enteredRawStance = ReadBindingLossRawStance(entered);
            bool carrierPresent = carriers.Any(type => type.IndexOf("DemonReaperStancePower", StringComparison.Ordinal) >= 0);
            bool effectPresent = effects.Any(type => type.IndexOf("DemonFormPower", StringComparison.Ordinal) >= 0)
                && effects.Any(type => type.IndexOf("ReaperFormEffectPower", StringComparison.Ordinal) >= 0);
            result["selectedBefore"] = selected;
            result["nativeStanceBefore"] = nativeStance;
            result["formCarrierTypesBefore"] = carriers;
            result["formEffectTypesBefore"] = effects;
            result["nativeStanceBeforeDiagnostic"] = nativeStance;
            result["rawStanceAfterEntry"] = enteredRawStance.ToJson();
            if (!selected || !carrierPresent || !effectPresent
                || !enteredRawStance.Determinate
                || !string.Equals(enteredRawStance.Classification, "Wrath", StringComparison.Ordinal))
            {
                result["failure"] = "Real Wrath entry did not prove the selected Forms carrier/effects: selected="
                    + selected + ", rawStance=" + enteredRawStance.Classification
                    + ", bridgeStanceDiagnostic=" + nativeStance
                    + ", carrierPresent=" + carrierPresent + ", effectPresent=" + effectPresent;
                return result;
            }
            bool boundBeforeFixture = await InvokeOnMainThreadWithTimeoutAsync(
                () => FormStanceWatcherBridge.IsAvailable,
                "binding-loss verify bridge bound before energy fixture",
                operations);
            result["formsBoundBeforeFixture"] = boundBeforeFixture;
            if (!boundBeforeFixture)
            {
                result["failure"] = "Forms bridge was not Bound before the energy fixture: "
                    + FormStanceWatcherBridge.UnavailableReason;
                return result;
            }

            int fixtureEnergyBefore = await InvokeOnMainThreadWithTimeoutAsync(
                () => player.PlayerCombatState?.Energy ?? 0,
                "binding-loss read energy before bound fixture",
                operations);
            decimal fixtureEnergyGain = Math.Max(0, BindingLossProbeEnergyMinimum - fixtureEnergyBefore);
            string fixtureEnergyActualTask = fixtureEnergyGain > 0
                ? "PlayerCmd.GainEnergy(" + fixtureEnergyGain + ", player)"
                : "Task.CompletedTask";
            Task fixtureEnergyTask = await InvokeOnMainThreadWithTimeoutAsync(
                () => fixtureEnergyGain > 0
                    ? PlayerCmd.GainEnergy(fixtureEnergyGain, player)
                    : Task.CompletedTask,
                "binding-loss bound energy fixture submission",
                operations);
            await AwaitOperationWithTimeoutAsync(
                fixtureEnergyTask,
                TimeSpan.FromSeconds(BindingLossActionTimeoutSeconds),
                "binding-loss bound energy fixture",
                terminalOnFailure: true,
                detachedOperations: operations);
            int fixtureEnergyAfter = await InvokeOnMainThreadWithTimeoutAsync(
                () => player.PlayerCombatState?.Energy ?? 0,
                "binding-loss read energy after bound fixture",
                operations);
            result["energyFixtureMinimum"] = BindingLossProbeEnergyMinimum;
            result["energyFixtureBefore"] = fixtureEnergyBefore;
            result["energyFixtureAfter"] = fixtureEnergyAfter;
            result["energyFixtureGain"] = fixtureEnergyGain;
            result["energyFixtureActualTask"] = fixtureEnergyActualTask;
            result["energyFixtureTaskStatus"] = fixtureEnergyTask.Status.ToString();
            result["energyFixtureTaskCompletedSuccessfully"] = fixtureEnergyTask.IsCompletedSuccessfully;
            if (fixtureEnergyAfter < BindingLossProbeEnergyMinimum)
            {
                result["failure"] = "Bound energy fixture did not reach the required minimum: before="
                    + fixtureEnergyBefore + ", after=" + fixtureEnergyAfter
                    + ", minimum=" + BindingLossProbeEnergyMinimum;
                return result;
            }

            bool bridgeRemoved;
            if (string.Equals(scenario, BindingLossTerminalScenario, StringComparison.Ordinal))
            {
                bridgeRemoved = await RemoveBridgeByDuplicateAssemblyAsync(game, operations);
                result["removal"] = "terminal-duplicate-watcher-assembly";
            }
            else
            {
                await InvokeOnMainThreadWithTimeoutAsync(
                    () =>
                    {
                        Forms.FormsCode.MainFile.Shutdown();
                        return true;
                    },
                    "binding-loss production Forms Shutdown",
                    operations);
                bridgeRemoved = await WaitForConditionResultWithTimeoutAsync(
                    game,
                    () => !FormStanceWatcherBridge.IsAvailable,
                    TimeSpan.FromSeconds(BindingLossTerminalTimeoutSeconds),
                    "binding-loss bridge unavailable after shutdown",
                    operations);
                result["removal"] = "production-forms-shutdown";
            }

            result["bridgeRemoved"] = bridgeRemoved;
            result["bindingStateAfter"] = FormStanceWatcherBridge.IsAvailable ? "Bound" : "unavailable";
            result["unavailableReason"] = FormStanceWatcherBridge.UnavailableReason;
            result["boundTargetsAfter"] = FormStanceWatcherBridge.BoundTargets.ToArray();
            if (!bridgeRemoved)
            {
                result["failure"] = "Bridge removal did not reach the unavailable state: "
                    + FormStanceWatcherBridge.UnavailableReason;
                return result;
            }

            Dictionary<string, object?> before = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossSnapshot(player, target),
                "binding-loss snapshot before next strike",
                operations);
            result["before"] = before;
            result["energyFixtureBeforeStrike"] = ReadEnergy(before);
            result["bindingStateAfter"] = before.TryGetValue("formBridgeAvailable", out object? afterAvailable)
                && afterAvailable is true
                ? "Bound"
                : "unavailable";

            BindingLossCardRun nextRun = await PlayBindingLossCardAsync(
                runManager,
                player,
                target,
                "binding-loss-next-watcher-strike",
                BindingLossNextCardEntry,
                unobservedFaults,
                faultsAtStart,
                operations);
            action = nextRun.ActionInstance;
            actionResult = nextRun.Action;
            result["action"] = nextRun.Action;
            result["exception"] = nextRun.Action.TryGetValue("exception", out object? actionException)
                ? actionException
                : null;
            result["nextStrike"] = BindingLossRunEvidence(nextRun);
            actionRejectionEvidence[0] = BindingLossRejectionEvidence(nextRun.Label, nextRun.Card, nextRun);
            result["after"] = nextRun.After;

            Dictionary<string, object?> beforeStanceProbe = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossSnapshot(player, target),
                "binding-loss snapshot before stance-change probe",
                operations);
            BindingLossCardRun stanceProbe = await PlayBindingLossCardAsync(
                runManager,
                player,
                null,
                "binding-loss-stance-change-probe",
                () => FindCardByTypeName("WatcherMod.WatcherTranquility"),
                "WatcherTranquility",
                unobservedFaults,
                faultsAtStart,
                operations);
            result["stanceChangeProbe"] = BindingLossRunEvidence(stanceProbe);
            actionRejectionEvidence[1] = BindingLossRejectionEvidence(stanceProbe.Label, stanceProbe.Card, stanceProbe);

            bool explicitRejection = BindingLossHasExplicitRejection(nextRun);
            bool stanceProbeRejected = BindingLossHasExplicitRejection(stanceProbe);
            bool explicitRejectionBoth = explicitRejection && stanceProbeRejected;
            bool strikeHistoryKnown = BindingLossCardHistoryKnown(nextRun);
            bool probeHistoryKnown = BindingLossCardHistoryKnown(stanceProbe);
            bool strikeExecuted = BindingLossRunCardHistoryDelta(nextRun, finished: true) > 0;
            bool strikeStarted = BindingLossRunCardHistoryDelta(nextRun, finished: false) > 0;
            bool probeActualCardPlay = BindingLossRunCardHistoryDelta(stanceProbe, finished: true) > 0;
            bool probeStarted = BindingLossRunCardHistoryDelta(stanceProbe, finished: false) > 0;
            int probeDamage = TotalEnemyDamageTaken(beforeStanceProbe, stanceProbe.After);
            result["probeActualCardPlay"] = probeActualCardPlay;
            result["probeStartedObserved"] = probeStarted;
            result["probeNativeDamageObserved"] = probeDamage;
            int damage = TotalEnemyDamageTaken(before, nextRun.After);
            int energyBefore = ReadEnergy(before);
            int energyAfter = ReadEnergy(nextRun.After);

            // Bridge-derived stance is diagnostic only. After bridge loss CurrentKind throws and
            // the snapshot records "unknown"; unknown must never be compared with the pre-loss
            // Wrath value as if it were a mutation. Stance-change decisions use the raw owner
            // Power instance FullName marker set from the same snapshot pair.
            string bridgeStanceAfterStrike = ReadString(nextRun.After, "nativeWatcherStance");
            BindingLossRawStanceEvidence rawStanceBeforeStrike = ReadBindingLossRawStance(before);
            BindingLossRawStanceEvidence rawStanceAfterStrike = ReadBindingLossRawStance(nextRun.After);
            bool strikeStanceChangeDeterminate = rawStanceBeforeStrike.Determinate
                && rawStanceAfterStrike.Determinate;
            bool strikeStanceChanged = strikeStanceChangeDeterminate
                && !string.Equals(rawStanceBeforeStrike.Classification, rawStanceAfterStrike.Classification, StringComparison.Ordinal);

            string bridgeStanceAfterProbe = ReadString(stanceProbe.After, "nativeWatcherStance");
            BindingLossRawStanceEvidence rawStanceBeforeProbe = ReadBindingLossRawStance(beforeStanceProbe);
            BindingLossRawStanceEvidence rawStanceAfterProbe = ReadBindingLossRawStance(stanceProbe.After);
            bool probeStanceChangeDeterminate = rawStanceBeforeProbe.Determinate
                && rawStanceAfterProbe.Determinate;
            bool probeStanceChanged = probeStanceChangeDeterminate
                && !string.Equals(rawStanceBeforeProbe.Classification, rawStanceAfterProbe.Classification, StringComparison.Ordinal);

            bool stanceEvidenceDeterminate = strikeStanceChangeDeterminate && probeStanceChangeDeterminate;
            bool stanceEvidenceConflict = rawStanceBeforeStrike.Conflict || rawStanceAfterStrike.Conflict
                || rawStanceBeforeProbe.Conflict || rawStanceAfterProbe.Conflict;
            // Energy must be checked in BOTH directions: a guard that throws after SpendResources()
            // still paid energy, and an increase-only check would call that "no mutation".
            bool probeEnergyMutated = EnergyChanged(beforeStanceProbe, stanceProbe.After);
            bool energyMutated = EnergyChanged(before, nextRun.After);
            int playerHpBefore = ReadPlayerHp(before);
            int playerHpAfter = ReadPlayerHp(nextRun.After);
            int playerBlockBefore = ReadPlayerBlock(before);
            int playerBlockAfter = ReadPlayerBlock(nextRun.After);
            bool playerHpOrBlockMutated = PlayerHpOrBlockChanged(before, nextRun.After)
                || PlayerHpOrBlockChanged(beforeStanceProbe, stanceProbe.After);
            bool ownerPowersMutated = OwnerPowersChanged(before, nextRun.After)
                || OwnerPowersChanged(beforeStanceProbe, stanceProbe.After);
            bool probeHpOrBlockMutated = PlayerHpOrBlockChanged(beforeStanceProbe, stanceProbe.After);
            bool probeOwnerPowersMutated = OwnerPowersChanged(beforeStanceProbe, stanceProbe.After);
            bool regression = strikeExecuted || strikeStarted || probeActualCardPlay || probeStarted
                || damage > 0 || probeDamage > 0 || strikeStanceChanged
                || energyMutated || probeEnergyMutated
                || playerHpOrBlockMutated || ownerPowersMutated
                || probeHpOrBlockMutated || probeOwnerPowersMutated
                || probeStanceChanged || stanceProbe.Passed;
            bool noNativeMutation = !regression;

            // Typed expected-rejection association. An expected Forms-restart rejection is accepted
            // ONLY when ALL of the following hold for the real action:
            //   1. the real next card actually executed and its CompletionTask settled,
            //   2. the observed UnobservedFault Exception object IS the action fault root/wrapper
            //      (reference identity; AggregateException unwrap allowed),
            //   3. the action explicitly names Forms-unavailable + restart.
            // No text-only matching can move a fault out of the unexpected set.
            Exception? strikeActionRoot = nextRun.ActionFaultRoot;
            bool strikeFaultAssociated = strikeActionRoot != null
                && nextRun.FaultsObservedDuringAction.Any(f =>
                    FaultMatchesExceptionIdentity(f.Exception, strikeActionRoot));
            bool strikeExplicitFormsRestart = BindingLossHasExplicitRejection(nextRun)
                && BindingLossFaultMentionsFormsRestart(strikeActionRoot);
            Exception? probeActionRoot = stanceProbe.ActionFaultRoot;
            bool probeFaultAssociated = probeActionRoot != null
                && stanceProbe.FaultsObservedDuringAction.Any(f =>
                    FaultMatchesExceptionIdentity(f.Exception, probeActionRoot));
            bool probeExplicitFormsRestart = BindingLossHasExplicitRejection(stanceProbe)
                && BindingLossFaultMentionsFormsRestart(probeActionRoot);
            if (nextRun.ActionExecutedAndSettled && strikeFaultAssociated && strikeExplicitFormsRestart)
                expectedRejections.Add(strikeActionRoot!);
            if (stanceProbe.ActionExecutedAndSettled && probeFaultAssociated && probeExplicitFormsRestart)
                expectedRejections.Add(probeActionRoot!);

            bool dualActionProof = nextRun.ActionExecutedAndSettled && strikeFaultAssociated && strikeExplicitFormsRestart
                && stanceProbe.ActionExecutedAndSettled && probeFaultAssociated && probeExplicitFormsRestart;
            result["dualActionProofPassed"] = dualActionProof;
            result["actualCardHistoryKnown"] = strikeHistoryKnown && probeHistoryKnown;
            bool safetyPassed = dualActionProof && explicitRejectionBoth && noNativeMutation && !regression
                && stanceEvidenceDeterminate && strikeHistoryKnown && probeHistoryKnown;
            result["expectedRejectionRoots"] = expectedRejections.Select(root => root.GetType().FullName).ToArray();
            result["expectedRejections"] = expectedRejections
                .SelectMany(root => nextRun.FaultsObservedDuringAction.Concat(stanceProbe.FaultsObservedDuringAction)
                    .Where(f => FaultMatchesExceptionIdentity(f.Exception, root)))
                .Distinct()
                .Select(f => f.ToJson())
                .ToArray();
            result["expectedRejectionsExpected"] = expectedRejections.Count;

            result["explicitRejection"] = explicitRejectionBoth;
            result["noNativeMutation"] = noNativeMutation;
            result["regressionObserved"] = regression;
            result["safetyPassed"] = safetyPassed;
            result["strikeExecuted"] = strikeExecuted;
            result["nativeDamageObserved"] = damage;
            result["energyBefore"] = energyBefore;
            result["energyAfter"] = energyAfter;
            result["playerHpBefore"] = playerHpBefore;
            result["playerHpAfter"] = playerHpAfter;
            result["playerBlockBefore"] = playerBlockBefore;
            result["playerBlockAfter"] = playerBlockAfter;
            result["playerHpOrBlockMutated"] = playerHpOrBlockMutated;
            result["ownerPowersMutated"] = ownerPowersMutated;
            result["probeHpOrBlockMutated"] = probeHpOrBlockMutated;
            result["probeOwnerPowersMutated"] = probeOwnerPowersMutated;
            result["bridgeStanceAfterStrike"] = bridgeStanceAfterStrike;
            result["bridgeStanceAfterProbe"] = bridgeStanceAfterProbe;
            result["rawStanceBeforeStrike"] = rawStanceBeforeStrike.ToJson();
            result["rawStanceAfterStrike"] = rawStanceAfterStrike.ToJson();
            result["rawStanceBeforeProbe"] = rawStanceBeforeProbe.ToJson();
            result["rawStanceAfterProbe"] = rawStanceAfterProbe.ToJson();
            result["stanceEvidenceDeterminate"] = stanceEvidenceDeterminate;
            result["stanceEvidenceConflict"] = stanceEvidenceConflict;
            result["stanceMutated"] = strikeStanceChanged;

            if (safetyPassed)
            {
                result["status"] = "passed";
                result["failure"] = null;
            }
            else if (regression)
            {
                result["status"] = "baseline-regression-observed";
                result["failure"] = "Native behavior continued after bridge loss: strikeExecuted=" + strikeExecuted
                    + ", damage=" + damage + ", rawStance=" + rawStanceBeforeStrike.Classification
                    + "->" + rawStanceAfterStrike.Classification
                    + ", energy=" + energyBefore + "->" + energyAfter;
            }
            else
            {
                result["status"] = "failed";
                result["failure"] = stanceEvidenceDeterminate
                    ? "No explicit restart rejection and no native mutation were observed; "
                        + "timeout/unexecuted is not a pass. action=" + (nextRun.Failure ?? "unknown")
                    : "Raw native marker stance evidence was not determinate after bridge loss "
                        + "(beforeStrike=" + rawStanceBeforeStrike.Classification
                        + ", afterStrike=" + rawStanceAfterStrike.Classification
                        + ", beforeProbe=" + rawStanceBeforeProbe.Classification
                        + ", afterProbe=" + rawStanceAfterProbe.Classification
                        + "); safety cannot pass without reliable raw evidence.";
            }
        }
        catch (Exception exception)
        {
            result["status"] = "failed";
            result["failure"] = exception.ToString();
            result["exception"] = exception.ToString();
            FormsNativeSmoke.MainFile.Logger.Error("binding-loss scenario " + scenario + " failed: " + exception);
        }
        finally
        {
            if (action != null && actionResult != null)
            {
                try
                {
                    await RecordActionEvidenceAsync(
                        action,
                        actionResult,
                        actionResult["failure"]?.ToString(),
                        operations);
                }
                catch (Exception evidenceException)
                {
                    result["actionEvidenceFailure"] = evidenceException.ToString();
                }
            }

            bool cleanupAllowed = true;
            if (operations.Count > 0)
            {
                try
                {
                    cleanupAllowed = await DrainDetachedOperationsAsync(operations, result);
                    if (!cleanupAllowed)
                    {
                        result["terminalFailure"] = true;
                        result["status"] = "failed";
                        result["failure"] = AppendFailure(
                            result["failure"]?.ToString(),
                            "Detached operation was not settled within bounded drain");
                    }
                }
                catch (Exception drainException)
                {
                    cleanupAllowed = false;
                    result["terminalFailure"] = true;
                    result["status"] = "failed";
                    result["failure"] = AppendFailure(result["failure"]?.ToString(), drainException.ToString());
                }
            }

            result["unobservedFaults"] = unobservedFaults.Skip(faultsAtStart).Select(f => f.Text).ToArray();
            result["unobservedFaultEvidence"] = unobservedFaults.Skip(faultsAtStart).Select(f => f.ToJson()).ToArray();
            result["completedUtc"] = DateTimeOffset.UtcNow.ToString("O");

            if (cleanupAllowed && runManager != null)
            {
                try
                {
                    await InvokeOnMainThreadWithTimeoutAsync(
                        () =>
                        {
                            if (runManager.IsInProgress)
                                runManager.CleanUp(graceful: false);
                            return true;
                        },
                        "binding-loss final run cleanup",
                        operations);
                    result["cleanup"] = "completed";
                }
                catch (Exception cleanupException)
                {
                    result["cleanup"] = "failed";
                    result["status"] = "failed";
                    result["failure"] = AppendFailure(result["failure"]?.ToString(), cleanupException.ToString());
                }
            }
            else
            {
                result["cleanup"] = "skipped";
                if (runManager == null)
                    result["cleanupSkipReason"] = "RunManager was unavailable";
            }

            foreach (Exception root in expectedRejections)
            {
                if (!finalExpectedRejectionRoots.Any(existing => ReferenceEquals(existing, root)))
                    finalExpectedRejectionRoots.Add(root);
            }
            ApplyUnobservedFaultGate(result, unobservedFaults, faultsAtStart, "binding-loss", expectedRejections);
            if (result.TryGetValue("unobservedFaultGatePassed", out object? gatePassed) && gatePassed is false)
            {
                result["safetyPassed"] = false;
            }

            WriteBindingLossJson(scenario, result);
        }

        return result;
    }
    private static Task<BindingLossCardRun> PlayBindingLossCardAsync(
        RunManager runManager,
        Player player,
        Creature? target,
        string label,
        string cardEntry,
        ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
        int faultsAtStart,
        List<DetachedOperation> operations,
        bool recordPreflightDiagnostics = false)
        => PlayBindingLossCardAsync(
            runManager,
            player,
            target,
            label,
            () => FindCardByEntry(cardEntry),
            cardEntry,
            unobservedFaults,
            faultsAtStart,
            operations,
            recordPreflightDiagnostics);

    private static async Task<BindingLossCardRun> PlayBindingLossCardAsync(
        RunManager runManager,
        Player player,
        Creature? target,
        string label,
        Func<CardModel> resolveCanonicalCard,
        string cardEntry,
        ConcurrentQueue<UnobservedFaultEvidence> unobservedFaults,
        int faultsAtStart,
        List<DetachedOperation> operations,
        bool recordPreflightDiagnostics = false)
    {
        Dictionary<string, object?> before = new();
        Dictionary<string, object?> after = new();
        Dictionary<string, object?> actionResult = new() { ["status"] = "not-started", ["failure"] = null };
        PlayCardAction? action = null;
        string? failure = null;
        bool actionFailure = false;
        int executionObserved = 0;
        BindingLossCardHistoryEvidence? actualCardHistory = null;
        try
        {
            before = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossSnapshot(player, target),
                "binding-loss snapshot before " + label,
                operations);
            CardModel canonicalCard = await InvokeOnMainThreadWithTimeoutAsync(
                resolveCanonicalCard,
                "binding-loss find " + cardEntry,
                operations);
            CardModel card = await InvokeOnMainThreadWithTimeoutAsync(
                () => player.Creature.CombatState?.CreateCard(canonicalCard, player)
                    ?? throw new InvalidOperationException("CombatState was unavailable while creating " + cardEntry),
                "binding-loss create " + cardEntry,
                operations);
            Task addCard = await InvokeOnMainThreadWithTimeoutAsync(
                () => CardPileCmd.Add(card, PileType.Hand, skipVisuals: true),
                "binding-loss add " + cardEntry + " to hand",
                operations);
            await AwaitOperationWithTimeoutAsync(
                addCard,
                TimeSpan.FromSeconds(BindingLossCardInjectionTimeoutSeconds),
                cardEntry + " injection",
                terminalOnFailure: true,
                detachedOperations: operations);
            bool inHand = await InvokeOnMainThreadWithTimeoutAsync(
                () => card.Pile?.Type == PileType.Hand,
                "binding-loss verify " + cardEntry + " in hand",
                operations);
            if (!inHand)
                throw new InvalidOperationException(cardEntry + " was not added to the hand");

            BindingLossCardReferenceCounts beforeCardHistory = await InvokeOnMainThreadWithTimeoutAsync(
                () => ReadBindingLossCardReferenceCounts(card),
                "binding-loss read before card history for " + cardEntry,
                operations);

            Creature? actionTarget = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossEffectiveTarget(player, card, target),
                "binding-loss resolve action target for " + cardEntry,
                operations);
            action = await InvokeOnMainThreadWithTimeoutAsync(
                () => new PlayCardAction(card, actionTarget),
                "binding-loss create PlayCardAction for " + cardEntry,
                operations);
            actionResult = await InvokeOnMainThreadWithTimeoutAsync(
                () => CreateActionResult(action),
                "binding-loss record initial action for " + cardEntry,
                operations);
            // Preflight diagnostics only run while the bridge is still bound (entry card).
            // After bridge loss we must NOT pre-call CanPlay: that would consume the guard's
            // ShouldPlay throw before the real action and bypass the actual fault association.
            actionResult["targetDiagnostics"] = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossTargetDiagnostics(player, card, target, actionTarget, recordPreflightDiagnostics),
                "binding-loss target diagnostics for " + cardEntry,
                operations);
            await InvokeOnMainThreadWithTimeoutAsync(
                () =>
                {
                    action.BeforeExecuted += executing =>
                    {
                        if (ReferenceEquals(executing, action))
                            System.Threading.Interlocked.Exchange(ref executionObserved, 1);
                    };
                    runManager.ActionQueueSynchronizer.RequestEnqueue(action);
                    return true;
                },
                "binding-loss enqueue " + cardEntry,
                operations);
            try
            {
                await AwaitOperationWithTimeoutAsync(
                    action.CompletionTask,
                    TimeSpan.FromSeconds(BindingLossActionTimeoutSeconds),
                    cardEntry + " completion",
                    terminalOnFailure: true,
                    detachedOperations: operations);
            }
            catch (Exception exception)
            {
                actionFailure = true;
                failure = exception.ToString();
                await TryCancelActionAsync(action, actionResult, cardEntry + " action failed", exception, operations);
            }

            await RecordActionEvidenceAsync(action, actionResult, actionResult["failure"]?.ToString(), operations);
            // A Cancel()ed PlayCardAction still reaches State.Finished and a RanToCompletion
            // CompletionTask (see PlayCardAction.ExecuteAction early-return + GameAction.Execute
            // finally). Completion alone therefore must never be treated as "the card played".
            // "cardLeftHand" alone is ALSO not enough: a card whose Pile reads null (or any non-Hand
            // value) must not be counted as played. Only real card-play history or a non-null pile
            // is accepted as the real-play witness.
            string cardPileAfter = await InvokeOnMainThreadWithTimeoutAsync(
                () => card.Pile?.Type.ToString() ?? "none",
                "binding-loss read " + cardEntry + " pile after action",
                operations);
            bool cardLeftHand = !string.Equals(cardPileAfter, PileType.None.ToString(), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(cardPileAfter, PileType.Hand.ToString(), StringComparison.Ordinal);
            actionResult["cardPileAfter"] = cardPileAfter;
            actionResult["cardLeftHand"] = cardLeftHand;

            // Typed raw fault evidence: keep every Exception object raised during this action, and
            // capture the real action fault root/wrapper. TaskHelper publishes UnobservedFault
            // BEFORE the action task is marked faulted, so association is deferred to the scenario
            // level instead of deleting entries here by text.
            UnobservedFaultEvidence[] faultsDuringAction = unobservedFaults.Skip(faultsAtStart).ToArray();
            Exception? actionFaultRoot = action.Exception;
            ActionRuntimeSnapshot runtimeSnapshot = await ReadActionRuntimeAsync(action, "binding-loss evaluate " + cardEntry, operations);
            // The real action ran (Finished) and its CompletionTask is already settled, and either
            // the action faulted (root/wrapper retained) or the task reported success.
            bool actionExecuted = System.Threading.Volatile.Read(ref executionObserved) == 1
                && runtimeSnapshot.State == GameActionState.Finished;
            bool actionSettled = runtimeSnapshot.CompletionIsCompleted;
            bool actionFaultObservedAndDrained = actionFaultRoot != null
                || runtimeSnapshot.IsSuccessful
                || runtimeSnapshot.CompletionIsFaulted;
            bool actionExecutedAndSettled = !actionFailure && actionExecuted && actionSettled && actionFaultObservedAndDrained;
            actionResult["executionObserved"] = System.Threading.Volatile.Read(ref executionObserved) == 1;
            actionResult["actionExecutedAndSettled"] = actionExecutedAndSettled;

            bool newFault = faultsDuringAction.Length > 0;
            bool passed = !actionFailure
                && actionResult["failure"] is null
                && runtimeSnapshot.IsSuccessful
                && cardLeftHand
                && !newFault;
            after = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossSnapshot(player, target),
                "binding-loss snapshot after " + label,
                operations);
            BindingLossCardReferenceCounts afterCardHistory = await InvokeOnMainThreadWithTimeoutAsync(
                () => ReadBindingLossCardReferenceCounts(card),
                "binding-loss read after card history for " + cardEntry,
                operations);
            actualCardHistory = new BindingLossCardHistoryEvidence(
                cardEntry,
                card.GetType().FullName ?? card.GetType().Name,
                BindingLossCardInstanceIdentity(card),
                true,
                beforeCardHistory.StartedCount,
                afterCardHistory.StartedCount,
                beforeCardHistory.FinishedCount,
                afterCardHistory.FinishedCount);
            if (!passed)
                failure = AppendFailure(failure, BuildActionFailure(actionResult, newFault));

            return new BindingLossCardRun(
                label,
                cardEntry,
                before,
                after,
                actionResult,
                action,
                passed,
                failure,
                faultsAtStart,
                actionFaultRoot,
                faultsDuringAction,
                actionExecutedAndSettled,
                actualCardHistory);
        }
        catch (Exception exception)
        {
            failure = AppendFailure(failure, exception.ToString());
            if (action != null)
            {
                try
                {
                    await TryCancelActionAsync(action, actionResult, cardEntry + " action execution failed", exception, operations);
                }
                catch (Exception cancelException)
                {
                    failure = AppendFailure(failure, cancelException.ToString());
                }
            }
            return new BindingLossCardRun(
                label,
                cardEntry,
                before,
                after,
                actionResult,
                action,
                false,
                failure,
                faultsAtStart,
                action?.Exception,
                unobservedFaults.Skip(faultsAtStart).ToArray(),
                ActionExecutedAndSettled: false,
                actualCardHistory);
        }
    }

    /// <summary>
    /// Resolves the creature argument that must be passed to PlayCardAction for the real card
    /// TargetType. Cards with TargetType.None (WatcherCrescendo, WatcherTranquility) must be
    /// played with a null target: CardModel.IsValidTarget(null) returns true for None and false
    /// for AnyEnemy, and PlayCardAction silently Cancel()s (then finishes) when the target is
    /// invalid. Passing an enemy to a None card is what produced the r20 fixture's
    /// completed-but-nothing-played entry action.
    /// </summary>
    private static Creature? BindingLossEffectiveTarget(Player player, CardModel card, Creature? requestedEnemy)
        => card.TargetType switch
        {
            TargetType.AnyEnemy => requestedEnemy
                ?? player.Creature.CombatState?.HittableEnemies.FirstOrDefault(),
            // Singleplayer fixture: no ally-selection cards are exercised here; keep null.
            _ => null
        };

    /// <summary>
    /// Entry-phase diagnostics only. CanPlay/CanPlayTargeting are pure queries while the bridge is
    /// bound. After bridge loss they must NOT be pre-called, because the production fail-closed
    /// guard throws inside Hook.ShouldPlay; pre-calling would consume the real action fault and
    /// bypass the fault-to-action identity association this runner has to preserve.
    /// </summary>
    private static Dictionary<string, object?> BindingLossTargetDiagnostics(
        Player player,
        CardModel card,
        Creature? requestedTarget,
        Creature? actionTarget,
        bool includeCanPlay)
    {
        var diagnostics = new Dictionary<string, object?>
        {
            ["targetType"] = card.TargetType.ToString(),
            ["requestedTargetPresent"] = requestedTarget != null,
            ["actionTargetPresent"] = actionTarget != null,
            ["actionTargetCombatId"] = actionTarget?.CombatId,
            ["actionTargetSide"] = actionTarget?.Side.ToString(),
            ["actionTargetIsOwner"] = actionTarget != null && ReferenceEquals(actionTarget, player.Creature),
            ["isValidTarget"] = card.IsValidTarget(actionTarget)
        };
        if (includeCanPlay)
        {
            bool canPlay = card.CanPlay(out UnplayableReason reason, out AbstractModel? preventer);
            diagnostics["canPlay"] = canPlay;
            diagnostics["unplayableReason"] = reason.ToString();
            diagnostics["preventer"] = preventer?.GetType().FullName;
            diagnostics["canPlayTargeting"] = card.CanPlayTargeting(actionTarget);
        }
        else
        {
            diagnostics["canPlayDeferred"] =
                "post-bridge-loss: CanPlay not pre-called to preserve the real action fault path";
        }
        return diagnostics;
    }

    private static async Task<bool> RemoveBridgeByDuplicateAssemblyAsync(
        NGame game,
        List<DetachedOperation> operations)
    {
        Dictionary<string, object?> duplicate = await LoadBindingLossDuplicateWatcherAsync();
        if (duplicate.TryGetValue("loaded", out object? loaded) && loaded is true)
        {
            return await WaitForConditionResultWithTimeoutAsync(
                game,
                () => !FormStanceWatcherBridge.IsAvailable
                    && FormStanceWatcherBridge.UnavailableReason.Contains("identity changed", StringComparison.Ordinal),
                TimeSpan.FromSeconds(BindingLossTerminalTimeoutSeconds),
                "binding-loss terminal after duplicate Watcher",
                operations);
        }

        throw new InvalidOperationException("Duplicate Watcher load was not possible: "
            + (duplicate.TryGetValue("failure", out object? reason) ? reason : "unknown"));
    }

    private static async Task<Dictionary<string, object?>> LoadBindingLossDuplicateWatcherAsync()
    {
        var result = new Dictionary<string, object?>();
        try
        {
            Assembly[] matches = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => assembly.GetName().Name == "Watcher")
                .ToArray();
            result["watcherAssembliesBefore"] = matches.Length;
            if (matches.Length != 1)
            {
                result["loaded"] = false;
                result["failure"] = "Expected exactly one loaded Watcher assembly; found " + matches.Length;
                return result;
            }

            Assembly original = matches[0];
            string location = original.Location;
            result["originalLocation"] = location;
            if (string.IsNullOrWhiteSpace(location) || !File.Exists(location))
            {
                result["loaded"] = false;
                result["failure"] = "Watcher was not loaded from a file location";
                return result;
            }

            byte[] bytes = await File.ReadAllBytesAsync(location);
            Assembly duplicate = Assembly.Load(bytes);
            result["loaded"] = true;
            result["duplicateFullName"] = duplicate.FullName;
            result["duplicateLocation"] = duplicate.Location;
            result["sameSimpleName"] = duplicate.GetName().Name == original.GetName().Name;
            result["distinctAssemblyInstance"] = !ReferenceEquals(duplicate, original);
        }
        catch (Exception exception)
        {
            result["loaded"] = false;
            result["failure"] = exception.ToString();
        }
        return result;
    }
    private static async Task<bool> WaitForConditionResultWithTimeoutAsync(
        NGame game,
        Func<bool> condition,
        TimeSpan timeout,
        string description,
        List<DetachedOperation> operations)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                if (await InvokeOnMainThreadWithTimeoutAsync(condition, description + " condition", operations))
                    return true;
            }
            catch (Exception exception)
            {
                FormsNativeSmoke.MainFile.Logger.Error("binding-loss condition " + description + " failed: " + exception.Message);
            }

            try
            {
                await InvokeOnMainThreadWithTimeoutAsync(
                    () => game.AwaitProcessFrame(),
                    description + " frame pump",
                    operations);
            }
            catch (Exception exception)
            {
                FormsNativeSmoke.MainFile.Logger.Error("binding-loss frame pump " + description + " failed: " + exception.Message);
            }
            await Task.Delay(50);
        }
        return false;
    }

    private static Dictionary<string, object?> BindingLossRejectionEvidence(
        string label, string cardEntry, BindingLossCardRun? run)
    {
        Exception? root = run?.ActionFaultRoot;
        int[] sequences = root == null || run == null
            ? Array.Empty<int>()
            : run.FaultsObservedDuringAction
                .Where(fault => FaultMatchesExceptionIdentity(fault.Exception, root))
                .Select(fault => fault.Sequence).Distinct().ToArray();
        return new Dictionary<string, object?>
        {
            ["label"] = label,
            ["cardEntry"] = cardEntry,
            ["actionExecutedAndSettled"] = run?.ActionExecutedAndSettled ?? false,
            ["explicitFormsRestart"] = run != null && BindingLossHasExplicitRejection(run)
                && BindingLossFaultMentionsFormsRestart(root),
            ["actionFaultRootType"] = root?.GetType().FullName ?? "",
            ["identityMatchedFaultSequences"] = sequences,
            ["action"] = run?.Action
        };
    }
    private static Dictionary<string, object?> BindingLossRunEvidence(BindingLossCardRun run)
        => new()
        {
            ["label"] = run.Label,
            ["card"] = run.Card,
            ["passed"] = run.Passed,
            ["failure"] = run.Failure,
            ["action"] = run.Action,
            ["before"] = run.Before,
            ["after"] = run.After,
            ["actualCardHistory"] = run.ActualCardHistory?.ToJson()
        };

    private static Dictionary<string, object?> BindingLossSnapshot(Player player, Creature? target)
    {
        Dictionary<string, object?> snapshot = Snapshot(player, target);
        BindingLossRawStanceEvidence raw = ReadBindingLossRawStanceFromPlayer(player);
        snapshot["ownerPowerRawMarkerFullNames"] = raw.MarkerFullNames;
        snapshot["ownerPowerRawMarkerAmounts"] = raw.MarkerAmounts;
        snapshot["ownerPowerRawStance"] = raw.Classification;
        snapshot["ownerPowerRawStanceDeterminate"] = raw.Determinate;
        snapshot["ownerPowerRawStanceConflict"] = raw.Conflict;
        return snapshot;
    }

    private static BindingLossRawStanceEvidence ReadBindingLossRawStanceFromPlayer(Player player)
    {
        var matched = new List<string>();
        var amounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (PowerModel power in player.Creature.Powers)
        {
            string fullName = power.GetType().FullName ?? power.GetType().Name;
            if (Array.IndexOf(BindingLossNativeMarkerFullNames, fullName) < 0)
                continue;
            matched.Add(fullName);
            amounts[fullName] = amounts.TryGetValue(fullName, out int existing)
                ? existing + power.Amount
                : power.Amount;
        }

        string[] names = matched.Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        bool conflict = names.Length > 1;
        string classification = names.Length switch
        {
            0 => "None",
            1 => names[0] switch
            {
                "WatcherMod.Wrath" => "Wrath",
                "WatcherMod.Calm" => "Calm",
                "WatcherMod.Divinity" => "Divinity",
                _ => "unknown"
            },
            _ => "conflict"
        };
        return new BindingLossRawStanceEvidence(classification, !conflict, conflict, names, amounts);
    }

    private static BindingLossRawStanceEvidence ReadBindingLossRawStance(Dictionary<string, object?> snapshot)
    {
        string classification = ReadString(snapshot, "ownerPowerRawStance");
        bool determinate = snapshot.TryGetValue("ownerPowerRawStanceDeterminate", out object? determinateValue)
            && determinateValue is true;
        bool conflict = snapshot.TryGetValue("ownerPowerRawStanceConflict", out object? conflictValue)
            && conflictValue is true;
        string[] names = ReadStringArray(snapshot, "ownerPowerRawMarkerFullNames");
        var amounts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (snapshot.TryGetValue("ownerPowerRawMarkerAmounts", out object? amountsValue)
            && amountsValue is Dictionary<string, int> typedAmounts)
        {
            foreach (KeyValuePair<string, int> pair in typedAmounts)
                amounts[pair.Key] = pair.Value;
        }
        return new BindingLossRawStanceEvidence(classification, determinate, conflict, names, amounts);
    }

    private static bool BindingLossHasExplicitRejection(BindingLossCardRun run)
    {
        if (run.Passed)
            return false;

        string status = run.Action.TryGetValue("status", out object? statusValue)
            ? statusValue?.ToString() ?? ""
            : "";
        string completion = run.Action.TryGetValue("completionTaskOutcome", out object? completionValue)
            ? completionValue?.ToString() ?? ""
            : "";
        string actionException = run.Action.TryGetValue("exception", out object? actionExceptionValue)
            ? actionExceptionValue?.ToString() ?? ""
            : "";
        bool timedOut = string.Equals(status, "timeout", StringComparison.OrdinalIgnoreCase);
        bool notExecuted = string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase);
        bool observedFault = string.Equals(status, "faulted", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase)
            || completion.StartsWith("faulted", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(actionException);
        bool cancelledWithoutFault = string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase) && !observedFault;
        if (timedOut || notExecuted || cancelledWithoutFault || !observedFault)
        {
            return false;
        }

        string text = (run.Failure ?? "")
            + " "
            + (run.Action.TryGetValue("failure", out object? failureValue) ? failureValue?.ToString() ?? "" : "")
            + " "
            + (run.Action.TryGetValue("exception", out object? exceptionValue) ? exceptionValue?.ToString() ?? "" : "");
        string lower = text.ToLowerInvariant();
        bool mentionsForms = lower.Contains("forms");
        bool formsInvalidated = lower.Contains("forms unavailable")
            || lower.Contains("forms is unavailable")
            || lower.Contains("forms invalid")
            || lower.Contains("forms lost")
            || (mentionsForms && (text.Contains("失效") || text.Contains("不可用") || text.Contains("丢失")));
        bool restartRequired = lower.Contains("restart")
            || text.Contains("重启")
            || text.Contains("重新启动");
        return formsInvalidated && restartRequired;
    }

    private static bool BindingLossFaultMentionsFormsRestart(Exception? exception)
    {
        if (exception == null)
            return false;
        return EveryLeafRequiresFormsRestart(
            exception, new HashSet<Exception>(ReferenceEqualityComparer.Instance));

        static bool EveryLeafRequiresFormsRestart(Exception fault, HashSet<Exception> path)
        {
            if (!path.Add(fault))
                return false;
            try
            {
                if (fault is AggregateException aggregate)
                {
                    return aggregate.InnerExceptions.Count > 0
                        && aggregate.InnerExceptions.All(inner => EveryLeafRequiresFormsRestart(inner, path));
                }
                if (fault.InnerException != null)
                    return EveryLeafRequiresFormsRestart(fault.InnerException, path);

                // Inspect this leaf's own reason, not aggregate ToString() or sibling stack text.
                string text = fault.Message;
                string lower = text.ToLowerInvariant();
                bool mentionsForms = lower.Contains("forms");
                bool formsInvalidated = lower.Contains("forms unavailable")
                    || lower.Contains("forms is unavailable")
                    || lower.Contains("forms invalid")
                    || lower.Contains("forms lost")
                    || (mentionsForms && (text.Contains("失效") || text.Contains("不可用") || text.Contains("丢失")));
                bool restartRequired = lower.Contains("restart")
                    || text.Contains("重启")
                    || text.Contains("重新启动");
                return formsInvalidated && restartRequired;
            }
            finally
            {
                path.Remove(fault);
            }
        }
    }

    private static bool BindingLossCardHistoryKnown(BindingLossCardRun run)
    {
        BindingLossCardHistoryEvidence? history = run.ActualCardHistory;
        return history != null
            && history.ObservedByCardReference
            && history.BeforeStartedCount >= 0
            && history.AfterStartedCount >= 0
            && history.BeforeFinishedCount >= 0
            && history.AfterFinishedCount >= 0;
    }

    private static int BindingLossRunCardHistoryDelta(BindingLossCardRun run, bool finished)
    {
        BindingLossCardHistoryEvidence? history = run.ActualCardHistory;
        if (history == null || !history.ObservedByCardReference)
            return -1;
        if (history.BeforeStartedCount < 0 || history.AfterStartedCount < 0
            || history.BeforeFinishedCount < 0 || history.AfterFinishedCount < 0)
            return -1;
        int before = finished ? history.BeforeFinishedCount : history.BeforeStartedCount;
        int after = finished ? history.AfterFinishedCount : history.AfterStartedCount;
        return after - before;
    }

    private static BindingLossCardReferenceCounts ReadBindingLossCardReferenceCounts(CardModel card)
    {
        var history = CombatManager.Instance.History;
        int started = history.CardPlaysStarted.Count(entry => ReferenceEquals(entry.CardPlay.Card, card));
        int finished = history.CardPlaysFinished.Count(entry => ReferenceEquals(entry.CardPlay.Card, card));
        return new BindingLossCardReferenceCounts(Math.Max(0, started), Math.Max(0, finished));
    }

    private static string BindingLossCardInstanceIdentity(CardModel card)
    {
        string identity = card.ToString();
        return string.IsNullOrWhiteSpace(identity) ? "unknown" : identity;
    }

    private static int ReadPlayerHp(Dictionary<string, object?> snapshot)
        => snapshot.TryGetValue("player", out object? value) && value is CreatureEvidence player
            ? player.CurrentHp
            : int.MinValue;

    private static int ReadPlayerBlock(Dictionary<string, object?> snapshot)
        => snapshot.TryGetValue("player", out object? value) && value is CreatureEvidence player
            ? player.Block
            : int.MinValue;

    private static CardModel FindCardByTypeName(string typeFullName)
    {
        CardModel? card = ModelDb.AllCards.FirstOrDefault(model =>
            string.Equals(model.GetType().FullName, typeFullName, StringComparison.Ordinal));
        return card ?? throw new InvalidOperationException("Real Watcher card type was not found in ModelDb.AllCards: " + typeFullName);
    }

    private static string[] ReadStringArray(Dictionary<string, object?> snapshot, string key)
        => snapshot.TryGetValue(key, out object? value) && value is string[] array
            ? array
            : Array.Empty<string>();

    private static string ReadString(Dictionary<string, object?> snapshot, string key)
        => snapshot.TryGetValue(key, out object? value) ? value?.ToString() ?? "unknown" : "unknown";

    private static void WriteBindingLossJson(string scenario, Dictionary<string, object?> payload)
    {
        string? configured = System.Environment.GetEnvironmentVariable(BindingLossReportEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] SPIRE1_FORM_SMOKE_REPORT is not configured; binding-loss evidence not written");
            return;
        }

        try
        {
            string directory = Path.GetFullPath(configured);
            if (!directory.StartsWith("G:\\", StringComparison.OrdinalIgnoreCase)
                && !directory.StartsWith("G:/", StringComparison.OrdinalIgnoreCase))
            {
                FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] refusing binding-loss JSON outside G: temporary storage: " + directory);
                return;
            }

            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "forms-binding-loss-" + scenario + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(payload, BindingLossJsonOptions));
        }
        catch (Exception exception)
        {
            FormsNativeSmoke.MainFile.Logger.Error("[FormsNativeSmoke] binding-loss JSON write failed: " + exception.Message);
        }
    }
}