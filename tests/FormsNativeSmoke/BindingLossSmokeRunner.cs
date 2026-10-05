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
        string? Failure);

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
        ConcurrentQueue<string> unobservedFaults)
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
                    character,
                    shouldSave: false,
                    acts,
                    new[] { ModelDb.Modifier<FormStanceModifier>().ToMutable() },
                    FixedSeed,
                    GameMode.Custom,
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
                operations);
            result["entry"] = BindingLossRunEvidence(enterRun);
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

            bool explicitRejection = BindingLossHasExplicitRejection(nextRun);
            bool stanceProbeRejected = BindingLossHasExplicitRejection(stanceProbe);
            bool explicitRejectionBoth = explicitRejection && stanceProbeRejected;
            bool strikeExecuted = nextRun.Passed
                && ReadCardPlayHistory(nextRun.After).FinishedCount
                    > ReadCardPlayHistory(before).FinishedCount;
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
            int stanceProbeEnergyBefore = ReadEnergy(beforeStanceProbe);
            int stanceProbeEnergyAfter = ReadEnergy(stanceProbe.After);
            bool probeEnergyMutated = stanceProbeEnergyAfter > stanceProbeEnergyBefore;
            bool energyMutated = energyAfter > energyBefore;
            bool regression = strikeExecuted || damage > 0 || strikeStanceChanged || energyMutated || probeStanceChanged || probeEnergyMutated || stanceProbe.Passed;
            bool noNativeMutation = !regression;
            // Fail closed: if the raw marker evidence is missing or conflicting, safety cannot pass
            // even when no mutation was observed. Unknown stays unknown, never a pass.
            bool safetyPassed = explicitRejectionBoth && noNativeMutation && !regression && stanceEvidenceDeterminate;

            result["explicitRejection"] = explicitRejectionBoth;
            result["noNativeMutation"] = noNativeMutation;
            result["regressionObserved"] = regression;
            result["safetyPassed"] = safetyPassed;
            result["strikeExecuted"] = strikeExecuted;
            result["nativeDamageObserved"] = damage;
            result["energyBefore"] = energyBefore;
            result["energyAfter"] = energyAfter;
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

            result["unobservedFaults"] = unobservedFaults.Skip(faultsAtStart).ToArray();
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

            if (unobservedFaults.Count > faultsAtStart)
            {
                result["status"] = "failed";
                result["safetyPassed"] = false;
                result["failure"] = AppendFailure(
                    result["failure"]?.ToString(),
                    "TaskHelper.UnobservedFault observed after the binding-loss action gate: "
                        + string.Join(" | ", unobservedFaults.Skip(faultsAtStart)));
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
        ConcurrentQueue<string> unobservedFaults,
        int faultsAtStart,
        List<DetachedOperation> operations)
        => PlayBindingLossCardAsync(
            runManager,
            player,
            target,
            label,
            () => FindCardByEntry(cardEntry),
            cardEntry,
            unobservedFaults,
            faultsAtStart,
            operations);

    private static async Task<BindingLossCardRun> PlayBindingLossCardAsync(
        RunManager runManager,
        Player player,
        Creature? target,
        string label,
        Func<CardModel> resolveCanonicalCard,
        string cardEntry,
        ConcurrentQueue<string> unobservedFaults,
        int faultsAtStart,
        List<DetachedOperation> operations)
    {
        Dictionary<string, object?> before = new();
        Dictionary<string, object?> after = new();
        Dictionary<string, object?> actionResult = new() { ["status"] = "not-started", ["failure"] = null };
        PlayCardAction? action = null;
        string? failure = null;
        bool actionFailure = false;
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

            action = await InvokeOnMainThreadWithTimeoutAsync(
                () => new PlayCardAction(card, target),
                "binding-loss create PlayCardAction for " + cardEntry,
                operations);
            actionResult = await InvokeOnMainThreadWithTimeoutAsync(
                () => CreateActionResult(action),
                "binding-loss record initial action for " + cardEntry,
                operations);
            await InvokeOnMainThreadWithTimeoutAsync(
                () =>
                {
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
            bool newFault = unobservedFaults.Count > faultsAtStart;
            ActionRuntimeSnapshot runtime = await ReadActionRuntimeAsync(action, "binding-loss evaluate " + cardEntry, operations);
            bool passed = !actionFailure
                && actionResult["failure"] is null
                && runtime.IsSuccessful
                && !newFault;
            after = await InvokeOnMainThreadWithTimeoutAsync(
                () => BindingLossSnapshot(player, target),
                "binding-loss snapshot after " + label,
                operations);
            if (!passed)
                failure = AppendFailure(failure, BuildActionFailure(actionResult, newFault));

            return new BindingLossCardRun(label, cardEntry, before, after, actionResult, action, passed, failure);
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
            return new BindingLossCardRun(label, cardEntry, before, after, actionResult, action, false, failure);
        }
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

    private static Dictionary<string, object?> BindingLossRunEvidence(BindingLossCardRun run)
        => new()
        {
            ["label"] = run.Label,
            ["card"] = run.Card,
            ["passed"] = run.Passed,
            ["failure"] = run.Failure,
            ["action"] = run.Action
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