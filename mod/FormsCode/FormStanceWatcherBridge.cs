using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.ValueProps;

namespace Forms.FormsCode;

/// <summary>
/// Optional reflection-only bridge for a compatible Watcher mod. All targets are checked before installation,
/// and only this Harmony owner's patches are removed if any target fails. No Watcher AssemblyRef.
///
/// Lifecycle (contract section 3): Unbound -> Retryable -> Installing -> Bound, with Terminal for a
/// deterministic signature/identity failure and ShuttingDown after ProcessExit or an explicit
/// teardown. AssemblyLoad is a notification only; the real bind happens on a known main-thread
/// entry (ModelDb.Init postfix, the main-menu retry hook, or the bounded main-thread pump).
///
/// Round3 additions: a binding generation invalidates in-flight async callbacks after teardown,
/// the Bound fast path re-checks the exact Watcher assembly identity, and a persistent but bounded
/// main-thread pump consumes late AssemblyLoad notifications after the menu is already ready.
///
/// r41: when FormSpire1CoexistenceGuard detected the legacy Spire1 form models, the bridge is
/// permanently unavailable and never installs a patch or starts a pump. The initializer returns
/// before touching the bridge in that configuration, but this short-circuit also covers a late
/// load or a direct caller.
/// </summary>
public static class FormStanceWatcherBridge
{
    public const string HarmonyId = "Forms.FormStanceMode.Watcher";
    private const BindingFlags DeclaredMethods = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private const string WatcherAssemblyName = "Watcher";

    private enum BridgeState
    {
        Unbound,
        Retryable,
        Installing,
        Bound,
        Terminal,
        ShuttingDown,
    }

    private static readonly object Gate = new();
    // One lifecycle lock owns ordinary patches and the optional bridge; teardown is reentrant.
    internal static object LifecycleLock => Gate;
    private static BridgeState _state = BridgeState.Unbound;
    private static Binding? _binding;

    private static AssemblyLoadEventHandler? _assemblyLoadHandler;
    private static bool _assemblyLoadPending;
    private static readonly List<MethodInfo> InstalledTargets = new();
    private static Harmony? _harmony;

    // Binding generation: bumped whenever a Binding is published, invalidated, or the bridge leaves
    // Bound. Async callbacks capture the generation and refuse to touch native delegates when it
    // changed (Shutdown / Terminal / rollback), so a stale continuation can not pollute a new
    // lifecycle or dereference a cleared delegate.
    private static long _bindingGeneration;

    // Identity of the exact Watcher assembly the current Bound binding was validated against.
    private static Assembly? _boundAssembly;
    private static string? _boundAssemblyIdentity;

    // Main-thread pump. Created on the Godot main thread and kept alive while Retryable/Bound.
    // Its per-frame work is O(1): Bound only reacts to an AssemblyLoad notification, Retryable
    // uses a bounded burst plus a slow re-arm. It never scans AppDomain assemblies every frame.
    private static Godot.Node? _pumpNode;
    private static int _pumpPendingAttempts;
    private static int _pumpSkipCountdown;
    private static long _assemblyLoadEpoch;
    private static long _pumpBudgetEpoch = -1;
    private static int _pumpIdleFrames;
    private static bool _pumpStopRequested;
    private static bool _pumpAttachPending;
    private static int _mainThreadManagedId;

    public static bool IsAvailable
    {
        get
        {
            lock (Gate)
            {
                // A pending Watcher AssemblyLoad may be a replacement; report unavailable until
                // a known main-thread entry re-checks the exact identity.
                return _state == BridgeState.Bound
                    && _binding != null
                    && !Volatile.Read(ref _assemblyLoadPending);
            }
        }
    }

    public static string UnavailableReason { get; private set; } = "Watcher 兼容桥尚未绑定";

    public static IReadOnlyList<string> BoundTargets { get; private set; } = Array.Empty<string>();

    /// <summary>True while a retryable state is waiting for the next main-thread entry.</summary>
    public static bool RetryPending
    {
        get
        {
            lock (Gate)
            {
                return _state == BridgeState.Retryable;
            }
        }
    }

    private sealed record PatchSpec(MethodInfo Target, string? Prefix = null, string? Postfix = null, string? Transpiler = null);

    private sealed class Binding
    {
        public required Assembly WatcherAssembly { get; init; }
        public required string WatcherIdentity { get; init; }
        public required Type Calm { get; init; }
        public required Type Wrath { get; init; }
        public required Type Divinity { get; init; }
        public required Func<Player, CardModel?, Task> EnterCalm { get; init; }
        public required Func<Player, CardModel?, Task> EnterWrath { get; init; }
        public required Func<Player, CardModel?, Task> EnterDivinity { get; init; }
        public required Func<Player, Task> ExitStance { get; init; }
        public required Func<Creature, Type?> GetCurrentStance { get; init; }
        public required Func<Player, Func<PlayerChoiceContext, Task>, Task> RunWithHookContext { get; init; }
    }

    /// <summary>A deterministic contract/identity mismatch. Always converges to Terminal.</summary>
    internal sealed class WatcherContractException : Exception
    {
        public WatcherContractException(string message) : base(message) { }
    }

    /// <summary>
    /// The only retryable bind failure: the Watcher assembly is not loaded yet. Classification in
    /// <see cref="TryBind"/> is allow-list based, so every other escaping exception - contract
    /// mismatches, Harmony patch failures, engine lookup failures, transpiler site mismatches - is
    /// deterministic for this process image and converges to Terminal instead of being retried
    /// forever without ever running the Terminal cleanup.
    /// </summary>
    private sealed class WatcherRetryableException : Exception
    {
        public WatcherRetryableException(string message) : base(message) { }
    }

    /// <summary>
    /// Called synchronously after ModelDb.Init, from the main-menu retry hook and from the
    /// main-thread pump. Idempotent: a successful bind is a no-op, a retryable failure is
    /// re-attempted on the next entry, a deterministic failure is Terminal.
    /// </summary>
    public static bool TryBind()
    {
        lock (Gate)
        {
            if (FormSpire1CoexistenceGuard.CoexistenceDetected)
            {
                // r41 fail-closed: Spire1 owns the colliding form models. Never install bridge
                // patches. P3-2: this late/direct-call path must go through the same Terminal
                // cleanup as every other terminal transition so a bridge that was already Bound
                // cannot leave installed patches, a pump, an AssemblyLoad subscription or a
                // stale binding generation behind.
                EnterCoexistenceTerminalLocked();
                return false;
            }
            if (_state == BridgeState.Bound)
            {
                // Round3: a Bound bridge still has to notice a Watcher AssemblyLoad that could be a
                // replacement. Consume the pending flag; only then re-check the exact identity.
                if (!Volatile.Read(ref _assemblyLoadPending))
                    return true;
                Volatile.Write(ref _assemblyLoadPending, false);
                if (BoundIdentityStillValid())
                {
                    // The pending notification turned out to be a benign/identical load;
                    // clear the provisional reason so a Bound bridge never reports a stale one.
                    UnavailableReason = "";
                    return true;
                }
                // A replaced/ambiguous Watcher assembly is not hot-reloadable: fail closed and
                // require a full process restart instead of reusing the stale MethodInfo.
                EnterTerminalLocked(
                    "Watcher assembly identity changed after binding; hot reload is not supported, restart the process");
                return false;
            }
            if (_state is BridgeState.Terminal or BridgeState.ShuttingDown or BridgeState.Installing)
                return false;

            _state = BridgeState.Installing;
            Volatile.Write(ref _assemblyLoadPending, false);
            var specs = new List<PatchSpec>();
            Harmony? harmony = null;
            try
            {
                // Constructed inside the try: anything thrown here used to escape TryBind with
                // _state already at Installing, and Installing has no outgoing edge (TryBind and
                // TryBindOnMainThreadEntry both early-return on it, and PumpTick stops the pump),
                // so the bridge stayed non-terminal forever with a possibly empty UnavailableReason.
                harmony = new Harmony(HarmonyId);
                // Round3: a half-installed Forms owner must never publish a Bound bridge.
                if (!MainFile.PatchesHealthy)
                    throw new WatcherContractException(
                        "Forms own Harmony patches are not fully installed; refusing to publish Bound");
                Binding candidate = ValidateBinding(specs);
                if (AbortClosedInstallation(harmony, specs))
                    return false;
                foreach (PatchSpec spec in specs)
                {
                    harmony.Patch(spec.Target, ToPatch(spec.Prefix), ToPatch(spec.Postfix), ToPatch(spec.Transpiler));
                    if (AbortClosedInstallation(harmony, specs))
                        return false;
                }
                foreach (PatchSpec spec in specs)
                {
                    VerifyInstalled(spec);
                    if (AbortClosedInstallation(harmony, specs))
                        return false;
                }
                // Publish capability only after ALL patches, including the menu entry, have succeeded.
                _harmony = harmony;
                _binding = candidate;
                _boundAssembly = candidate.WatcherAssembly;
                _boundAssemblyIdentity = candidate.WatcherIdentity;
                _bindingGeneration++;
                InstalledTargets.Clear();
                InstalledTargets.AddRange(specs.Select(spec => spec.Target).Distinct());
                BoundTargets = Array.AsReadOnly(specs.Select(spec => Describe(spec.Target)).ToArray());
                UnavailableReason = "";
                _state = BridgeState.Bound;
                EnsureAssemblyLoadSubscription();
                // Keep the O(1) main-thread consumer alive while Bound so a later Watcher
                // AssemblyLoad notification can be consumed on the main thread. Identity is
                // re-checked only when a notification arrives.
                StartPumpLocked();
                Log.Info("Forms: Watcher bridge bound; custom-run modifier available. Targets: " + string.Join(", ", BoundTargets));
                return true;
            }
            catch (Exception error)
            {
                if (AbortClosedInstallation(harmony, specs))
                    return false;
                _binding = null;
                _harmony = null;
                _boundAssembly = null;
                _boundAssemblyIdentity = null;
                _bindingGeneration++;
                BoundTargets = Array.Empty<string>();
                InstalledTargets.Clear();
                List<string> rollbackFailures = RollbackInstallation(harmony, specs);
                // Unpatch can itself invoke third-party transpilers. Preserve a sink entered
                // during rollback rather than classifying the original exception over it.
                if (_state is BridgeState.Terminal or BridgeState.ShuttingDown)
                {
                    if (rollbackFailures.Count != 0)
                        Log.Error("Forms: closed installation rollback failed: " + string.Join("; ", rollbackFailures));
                    return false;
                }

                // Allow-list classification: only "Watcher assembly not loaded yet" is retryable.
                // Every other failure that escapes the install block is deterministic for this
                // process image, so it converges to Terminal (fail closed, restart required)
                // instead of retrying forever and never running the Terminal cleanup.
                bool terminal = error is not WatcherRetryableException;
                string reason = error.Message;
                if (rollbackFailures.Count != 0)
                {
                    reason += "; rollback failures: " + string.Join("; ", rollbackFailures);
                    // A partially-rolled-back owner is not safe to retry; fail closed as terminal.
                    terminal = true;
                }

                if (terminal)
                {
                    // Unified Terminal cleanup: unsubscribe AssemblyLoad, clear pending/retry
                    // budgets/native refs and reset the Spire1 notification cache.
                    EnterTerminalLocked(reason);
                }
                else
                {
                    UnavailableReason = reason;
                    _state = BridgeState.Retryable;
                    EnsureAssemblyLoadSubscription();
                }
                Log.Error("Forms: bridge " + (terminal ? "terminated" : "retryable")
                    + "; custom-run entry unavailable. " + UnavailableReason);
                return false;
            }
        }
    }

    private static bool AbortClosedInstallation(Harmony? harmony, IEnumerable<PatchSpec> specs)
    {
        if (_state is not (BridgeState.Terminal or BridgeState.ShuttingDown))
            return false;
        List<string> failures = RollbackInstallation(harmony, specs);
        if (failures.Count != 0)
            Log.Error("Forms: closed installation rollback failed: " + string.Join("; ", failures));
        return true;
    }

    private static List<string> RollbackInstallation(Harmony? harmony, IEnumerable<PatchSpec> specs)
    {
        var failures = new List<string>();
        foreach (MethodInfo target in specs.Select(spec => spec.Target).Distinct().Reverse())
        {
            try
            {
                harmony?.Unpatch(target, HarmonyPatchType.All, HarmonyId);
                if (Harmony.GetPatchInfo(target)?.Owners.Contains(HarmonyId) == true)
                    failures.Add(Describe(target) + ": owner still present");
            }
            catch (Exception error)
            {
                failures.Add(Describe(target) + ": " + error.Message);
            }
        }
        return failures;
    }

    public static bool TryBindOnMainThreadEntry()
    {
        lock (Gate)
        {
            if (FormSpire1CoexistenceGuard.CoexistenceDetected)
            {
                // P3-2: same Terminal cleanup as TryBind; a Bound bridge must not keep patches
                // or a pump after coexistence is observed on this main-thread entry.
                EnterCoexistenceTerminalLocked();
                return false;
            }
            if (_state == BridgeState.Bound)
            {
                // Keep the O(1) consumer alive even if the bind-time pump install failed (for
                // example no scene tree yet). StartPumpLocked is idempotent and a no-op when the
                // pump already exists.
                StartPumpLocked();
                // Bound is O(1) unless an AssemblyLoad notification arrived. The identity is
                // re-checked only on that epoch change, never on every frame.
                if (!Volatile.Read(ref _assemblyLoadPending))
                    return true;
            }
            else if (_state is BridgeState.Terminal or BridgeState.ShuttingDown or BridgeState.Installing)
            {
                return false;
            }

        }

        // Known main-thread entry: attempt the bind (idempotent). A missing Watcher or an
        // unavailable ModelDb marker transitions to Retryable and starts the bounded pump, so a
        // later Watcher AssemblyLoad is still consumed after the menu is already ready.
        bool bound = TryBind();
        if (!bound)
            EnsurePumpForRetry();
        return bound;
    }

    /// <summary>
    /// Process teardown / same-process reload. Publishes the non-runnable state BEFORE removing any
    /// patch, invalidates in-flight async callbacks, stops the pump, then removes this owner's
    /// patches and drops every static delegate / native marker / cached identity reference.
    /// Node release stays on the pump's creating (main) thread; other threads only publish the
    /// stop request. See StopPumpLocked.
    /// </summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            if (_state == BridgeState.ShuttingDown)
                return;

            // 1. Publish the non-runnable state BEFORE removing any patch, and invalidate every
            //    binding generation so in-flight async callbacks can not touch native delegates.
            _state = BridgeState.ShuttingDown;
            // Publish a concrete restart reason together with the non-runnable state: the last
            // Bound value is empty, and a selected Forms run must never surface a blank reason.
            UnavailableReason = "Forms bridge shut down; restart the game process";
            _bindingGeneration++;
            Volatile.Write(ref _assemblyLoadPending, false);

            // 2. Stop the main-thread pump and drop its node.
            StopPumpLocked();

            // 3. Remove this owner's patches.
            MethodInfo[] targets = InstalledTargets.ToArray();
            Harmony? harmony = _harmony;
            InstalledTargets.Clear();
            _harmony = null;
            foreach (MethodInfo target in targets)
            {
                try
                {
                    harmony?.Unpatch(target, HarmonyPatchType.All, HarmonyId);
                }
                catch (Exception error)
                {
                    Log.Error("Forms: shutdown unpatch failed for " + Describe(target) + ": " + error.Message);
                }
            }
            try
            {
                harmony?.UnpatchAll(HarmonyId);
            }
            catch (Exception error)
            {
                Log.Error("Forms: shutdown UnpatchAll failed: " + error.Message);
            }

            // 4. Drop every static delegate / native marker / cached identity reference.
            _binding = null;
            _boundAssembly = null;
            _boundAssemblyIdentity = null;
            BoundTargets = Array.Empty<string>();
            RemoveAssemblyLoadSubscription();
            Spire1StanceNotification.Reset();
        }
    }

    /// <summary>
    /// Hard unavailable state published by the Forms initializer when its own Harmony patch scan
    /// is not fully successful. Terminal never publishes Bound and never retries.
    /// </summary>
    public static void MarkOwnerPatchesFailed(string reason)
    {
        lock (Gate)
        {
            if (_state == BridgeState.ShuttingDown)
                return;
            EnterTerminalLocked(reason);
        }
    }

    private static void EnsureAssemblyLoadSubscription()
    {
        if (_assemblyLoadHandler != null)
            return;
        _assemblyLoadHandler = OnAssemblyLoad;
        AppDomain.CurrentDomain.AssemblyLoad += _assemblyLoadHandler;
    }

    private static void RemoveAssemblyLoadSubscription()
    {
        if (_assemblyLoadHandler == null)
            return;
        AppDomain.CurrentDomain.AssemblyLoad -= _assemblyLoadHandler;
        _assemblyLoadHandler = null;
    }

    /// <summary>
    /// Notification only. This runs on an arbitrary AssemblyLoad thread and therefore never touches
    /// Godot or Harmony: it only publishes a pending flag and a monotonic epoch that the main-thread
    /// pump consumes.
    /// </summary>
    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        if (!string.Equals(args.LoadedAssembly.GetName().Name, WatcherAssemblyName, StringComparison.Ordinal))
            return;
        // Notification only: no Godot/Harmony/loader-lock interaction. Release/acquire semantics
        // make the pending flag and epoch visible to the main-thread consumer.
        Volatile.Write(ref _assemblyLoadPending, true);
        UnavailableReason = "Watcher assembly load pending; restart the game process if identity verification fails";
        Interlocked.Increment(ref _assemblyLoadEpoch);
    }

    // ---------------------------------------------------------------- main-thread pump

    private const int PumpMaxAttempts = 120; // ~2 s of retries at 60 Hz
    private const int PumpSkipFrames = 3;

    /// <summary>
    /// Starts the O(1) main-thread pump while Retryable or Bound. Must run on the Godot main
    /// thread (it creates a Node). The node attach is queued through Godot's deferred call so a
    /// scene root that is still setting up children is never asked to AddChild synchronously.
    /// Idempotent: at most one pump exists.
    /// </summary>
    public static void EnsurePumpForRetry()
    {
        lock (Gate)
        {
            if (FormSpire1CoexistenceGuard.CoexistenceDetected)
            {
                // P3-2: ensure a coexistence observation cannot leave an existing Bound bridge
                // (and therefore its installed targets) alive without going through Terminal.
                EnterCoexistenceTerminalLocked();
                return;
            }
            StartPumpLocked();
        }
    }

    private static void StartPumpLocked()
    {
        if (_state is not (BridgeState.Retryable or BridgeState.Bound))
            return;
        // Establishing the pump touches Godot (scene tree / deferred AddChild). Every caller of
        // this method is a known main-thread entry (ModelDb.Init postfix or NMainMenu._Ready);
        // the AssemblyLoad notification thread never calls it.
        Godot.Node? root = null;
        try
        {
            root = ((Godot.SceneTree)Godot.Engine.GetMainLoop()).Root;
        }
        catch (Exception error)
        {
            // No scene tree yet (very early startup): the menu-ready hook will try again.
            Log.Error("Forms: main-thread pump unavailable (no scene tree yet): " + error.Message);
            return;
        }
        if (root == null)
            return;
        if (_pumpNode != null)
        {
            if (Godot.GodotObject.IsInstanceValid(_pumpNode) && _pumpNode.IsInsideTree())
                return; // Exactly one live consumer already exists.
            // A deferred attach for this node is already queued. Re-queue it instead of freeing
            // and recreating the node, so repeated init/menu/bind entries stay idempotent and a
            // dropped callable can not leave the pump permanently outside the tree;
            // AttachPumpDeferred re-checks ownership, so an extra queued attach is a no-op.
            if (_pumpAttachPending && _pumpNode is FormStanceBridgePump pending)
            {
                Godot.Callable.From(() => AttachPumpDeferred(root, pending)).CallDeferred();
                return;
            }
            // The node died, or a previous deferred attach was rejected: replace it on this
            // known main-thread entry. The stale deferred callable becomes a harmless no-op
            // because AttachPumpDeferred re-checks ownership under the gate.
            if (Godot.GodotObject.IsInstanceValid(_pumpNode))
                _pumpNode.QueueFree();
            _pumpNode = null;
            _pumpAttachPending = false;
            _pumpPendingAttempts = 0;
            _pumpSkipCountdown = 0;
            _pumpIdleFrames = 0;
        }
        FormStanceBridgePump? pump = null;
        try
        {
            FormStanceBridgePump created = new FormStanceBridgePump();
            pump = created;
            _pumpNode = created;
            _pumpPendingAttempts = 0;
            _pumpSkipCountdown = 0;
            _pumpBudgetEpoch = -1;
            _pumpIdleFrames = PumpIdleRearmFrames;
            _pumpStopRequested = false;
            _mainThreadManagedId = Environment.CurrentManagedThreadId;
            // ModelDb.Init runs while NGame is still entering the tree, so the scene root is
            // busy setting up children and a synchronous AddChild is rejected with the Godot
            // ERROR "Parent node is busy setting up children" (it does not throw, so the node
            // would silently never enter the tree). Use the Godot-recommended deferred attach:
            // the node is added on the next idle frame, after the scene tree has finished
            // setting up children. AttachPumpDeferred re-checks single-consumer ownership and
            // the lifecycle under the gate, so Shutdown/Terminal still refuse a late attach.
            _pumpAttachPending = true;
            Godot.Callable.From(() => AttachPumpDeferred(root, created)).CallDeferred();
        }
        catch (Exception error)
        {
            Log.Error("Forms: main-thread pump install failed: " + error.Message);
            _pumpAttachPending = false;
            _pumpNode = null;
            try
            {
                if (pump != null && Godot.GodotObject.IsInstanceValid(pump))
                    pump.QueueFree();
            }
            catch (Exception freeError)
            {
                Log.Error("Forms: pump cleanup after failed install failed: " + freeError.Message);
            }
        }
    }

    /// <summary>
    /// Idle-time attach for the main-thread pump. Every attach goes through here so the node is
    /// added by Godot's deferred queue instead of synchronously while the scene root is still
    /// setting up children. Runs on the Godot main thread; re-checks the single-consumer ownership
    /// and the current lifecycle under the gate so a Terminal/Shutdown that landed in between frees
    /// the pending node instead of adding it.
    /// </summary>
    private static void AttachPumpDeferred(Godot.Node root, FormStanceBridgePump pump)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_pumpNode, pump))
                return; // Replaced by a newer entry; leave its state alone.
            _pumpAttachPending = false; // This queued attach is now executing for the current node.
            if (_state is BridgeState.Terminal or BridgeState.ShuttingDown || _pumpStopRequested)
            {
                // The bridge closed after scheduling this attach: release on the main thread.
                StopPumpLocked();
                return;
            }
            if (_state is not (BridgeState.Retryable or BridgeState.Bound)
                || !Godot.GodotObject.IsInstanceValid(root)
                || !Godot.GodotObject.IsInstanceValid(pump)
                || pump.GetParent() != null)
                return;
            try
            {
                root.AddChild(pump);
                if (pump.GetParent() == null)
                {
                    // Still busy: drop the pending node so a later entry can start cleanly.
                    Log.Error("Forms: deferred main-thread pump attach was rejected by the scene tree");
                    _pumpNode = null;
                    pump.QueueFree();
                }
            }
            catch (Exception error)
            {
                Log.Error("Forms: deferred main-thread pump attach failed: " + error.Message);
                _pumpNode = null;
                try
                {
                    if (Godot.GodotObject.IsInstanceValid(pump))
                        pump.QueueFree();
                }
                catch (Exception freeError)
                {
                    Log.Error("Forms: deferred pump cleanup failed: " + freeError.Message);
                }
            }
        }
    }

    private static void StopPumpLocked()
    {
        Godot.Node? pump = _pumpNode;
        if (pump == null)
        {
            // No node means no Godot access is needed; safe from any thread.
            _pumpPendingAttempts = 0;
            _pumpSkipCountdown = 0;
            _pumpIdleFrames = 0;
            Volatile.Write(ref _assemblyLoadPending, false);
            _pumpAttachPending = false;
            _pumpStopRequested = false;
            return;
        }
        // Godot node access (IsInstanceValid / QueueFree) is only performed on the managed
        // thread that created the pump, which is a known main-thread entry. From any other
        // thread only the stop request is published; the next main-thread PumpTick frees it.
        if (_mainThreadManagedId == 0
            || Environment.CurrentManagedThreadId != _mainThreadManagedId)
        {
            _pumpStopRequested = true;
            return;
        }
        _pumpPendingAttempts = 0;
        _pumpSkipCountdown = 0;
        _pumpIdleFrames = 0;
        Volatile.Write(ref _assemblyLoadPending, false);
        _pumpNode = null;
        _pumpAttachPending = false;
        _pumpStopRequested = false;
        try
        {
            if (Godot.GodotObject.IsInstanceValid(pump))
                pump.QueueFree();
        }
        catch (Exception error)
        {
            Log.Error("Forms: main-thread pump teardown failed: " + error.Message);
        }
    }

    private const int PumpIdleRearmFrames = 120; // ~2 s of slow re-arms at 60 Hz while Retryable

    /// <summary>
    /// One O(1) main-thread tick, called by <see cref="FormStanceBridgePump"/>. While Bound it only
    /// reacts to an AssemblyLoad notification/epoch change; while Retryable it consumes the bounded
    /// retry burst and slowly re-arms so a late ModelDb marker can still be retried.
    /// </summary>
    internal static void PumpTick()
    {
        bool attempt = false;
        lock (Gate)
        {
            if (_pumpStopRequested)
            {
                StopPumpLocked();
                return;
            }
            if (_state is BridgeState.Terminal or BridgeState.ShuttingDown)
            {
                StopPumpLocked();
                return;
            }

            if (_state == BridgeState.Bound)
            {
                // Bound: O(1) per frame. Identity is re-checked only after a notification.
                if (!Volatile.Read(ref _assemblyLoadPending))
                    return;
                attempt = true;
            }
            else if (_state == BridgeState.Retryable)
            {
                long epoch = Interlocked.Read(ref _assemblyLoadEpoch);
                if (_pumpBudgetEpoch != epoch)
                {
                    // A new AssemblyLoad notification arms one bounded retry burst.
                    _pumpBudgetEpoch = epoch;
                    _pumpPendingAttempts = PumpMaxAttempts;
                    _pumpSkipCountdown = 0;
                    _pumpIdleFrames = PumpIdleRearmFrames;
                }
                if (_pumpPendingAttempts <= 0)
                {
                    // Late ModelDb marker availability may change without a new AssemblyLoad.
                    // Re-arm a single bounded attempt on a slow cadence; still O(1) per frame.
                    if (_pumpIdleFrames > 0)
                    {
                        _pumpIdleFrames--;
                        return;
                    }
                    _pumpIdleFrames = PumpIdleRearmFrames;
                    _pumpPendingAttempts = 1;
                }
                if (_pumpSkipCountdown > 0)
                {
                    _pumpSkipCountdown--;
                    return;
                }
                _pumpPendingAttempts--;
                attempt = true;
            }
            else
            {
                StopPumpLocked();
                return;
            }
        }

        if (attempt)
            TryBindOnMainThreadEntry();

        lock (Gate)
        {
            if (_state is BridgeState.Terminal or BridgeState.ShuttingDown)
            {
                StopPumpLocked();
                return;
            }
            if (_state == BridgeState.Retryable)
                _pumpSkipCountdown = PumpSkipFrames;
        }
    }

    // ---------------------------------------------------------------- binding generations

    private readonly struct BindingLease
    {
        public BindingLease(long generation, Binding binding)
        {
            Generation = generation;
            Binding = binding;
        }

        public long Generation { get; }
        public Binding Binding { get; }
    }

    private static bool TryAcquireLease(out BindingLease lease)
    {
        lock (Gate)
        {
            // A pending Watcher AssemblyLoad may be a replacement. Until the known main-thread
            // entry consumes it and re-checks identity, do not hand out the old native binding.
            if (_state != BridgeState.Bound || _binding == null
                || Volatile.Read(ref _assemblyLoadPending))
            {
                lease = default;
                return false;
            }
            lease = new BindingLease(_bindingGeneration, _binding);
            return true;
        }
    }

    private static bool IsLeaseCurrent(in BindingLease lease)
    {
        lock (Gate)
        {
            return _state == BridgeState.Bound
                && _binding != null
                && !Volatile.Read(ref _assemblyLoadPending)
                && lease.Generation == _bindingGeneration
                && ReferenceEquals(lease.Binding, _binding);
        }
    }

    /// <summary>
    /// True only while this owner is Bound. Patch callbacks use it so a teardown race can never
    /// turn a native hook into an exception or a stale native call.
    /// </summary>
    private static bool CallbacksAllowed
    {
        get
        {
            lock (Gate)
            {
                // A pending Watcher AssemblyLoad may be a replacement. Until the main-thread
                // entry re-checks identity, preserve native semantics instead of applying the
                // old binding's Forms behavior.
                return _state == BridgeState.Bound
                    && !Volatile.Read(ref _assemblyLoadPending);
            }
        }
    }

    // ---------------------------------------------------------------- Watcher identity

    private static string AssemblyIdentity(Assembly assembly)
    {
        try
        {
            return assembly.FullName + "|MVID=" + assembly.ManifestModule.ModuleVersionId.ToString("N");
        }
        catch (Exception error)
        {
            return assembly.FullName + "|MVID=unavailable(" + error.GetType().Name + ")";
        }
    }

    /// <summary>
    /// Re-checks the exact Watcher assembly instance and MVID the current Bound binding used.
    /// A single loaded Watcher assembly with the same identity stays valid; anything else fails
    /// closed (real hot reload is not proven).
    /// </summary>
    private static bool BoundIdentityStillValid()
    {
        Assembly? bound = _boundAssembly;
        if (bound == null)
            return false;
        Assembly[] matches = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name == WatcherAssemblyName).ToArray();
        if (matches.Length != 1)
            return false;
        Assembly current = matches[0];
        if (!ReferenceEquals(current, bound))
            return false;
        return string.Equals(AssemblyIdentity(current), _boundAssemblyIdentity, StringComparison.Ordinal);
    }

    private static void EnterCoexistenceTerminalLocked()
    {
        // Terminal and ShuttingDown are both sinks of the documented state machine. A main-thread
        // entry that lands after Shutdown must not move the published state back into Terminal.
        if (_state is BridgeState.Terminal or BridgeState.ShuttingDown)
            return;
        EnterTerminalLocked("Forms disabled: an enumerable Spire1 form model collides with Forms; "
            + "Forms does not register the colliding models or install patches in this configuration");
    }

    private static void EnterTerminalLocked(string reason)
    {
        if (_state is BridgeState.Terminal or BridgeState.ShuttingDown)
            return;
        _state = BridgeState.Terminal;
        UnavailableReason = reason;
        _bindingGeneration++;
        Volatile.Write(ref _assemblyLoadPending, false);
        _binding = null;
        _boundAssembly = null;
        _boundAssemblyIdentity = null;
        BoundTargets = Array.Empty<string>();
        MethodInfo[] targets = InstalledTargets.ToArray();
        Harmony? harmony = _harmony;
        InstalledTargets.Clear();
        _harmony = null;
        StopPumpLocked();
        RemoveAssemblyLoadSubscription();
        _pumpIdleFrames = 0;
        Spire1StanceNotification.Reset();
        foreach (MethodInfo target in targets)
        {
            try
            {
                harmony?.Unpatch(target, HarmonyPatchType.All, HarmonyId);
            }
            catch (Exception error)
            {
                Log.Error("Forms: terminal unpatch failed for " + Describe(target) + ": " + error.Message);
            }
        }
        MainFile.StopOrdinaryPatches();
        Log.Error("Forms: bridge terminal; " + reason);
    }

    private static Binding ValidateBinding(List<PatchSpec> specs)
    {
        Assembly[] matches = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly.GetName().Name == WatcherAssemblyName).ToArray();
        if (matches.Length == 0)
            throw new WatcherRetryableException("Watcher assembly not loaded yet");
        if (matches.Length != 1)
            throw new WatcherContractException("Expected one loaded Watcher assembly, found " + matches.Length);
        Assembly assembly = matches[0];
        string identity = AssemblyIdentity(assembly);
        Type calm = RequireMarker(assembly, "WatcherMod.Calm");
        Type wrath = RequireMarker(assembly, "WatcherMod.Wrath");
        Type divinity = RequireMarker(assembly, "WatcherMod.Divinity");
        Type? helper = assembly.GetType("WatcherMod.WatcherCombatHelper", throwOnError: false);
        if (helper == null)
            throw new WatcherContractException("WatcherCombatHelper is missing from the Watcher assembly");
        if (!helper.IsAbstract || !helper.IsSealed)
            throw new WatcherContractException("WatcherCombatHelper is no longer a static class");

        MethodInfo enterCalm = RequireMethod(helper, "EnterCalm", true, typeof(Task), typeof(Player), typeof(CardModel));
        MethodInfo enterWrath = RequireMethod(helper, "EnterWrath", true, typeof(Task), typeof(Player), typeof(CardModel));
        MethodInfo enterDivinity = RequireMethod(helper, "EnterDivinity", true, typeof(Task), typeof(Player), typeof(CardModel));
        MethodInfo exit = RequireMethod(helper, "ExitStance", true, typeof(Task), typeof(Player));
        MethodInfo current = RequireMethod(helper, "GetCurrentStance", true, typeof(Type), typeof(Creature));
        MethodInfo changed = RequireMethod(helper, "OnStanceChanged", true, typeof(Task), typeof(Player), typeof(Type), typeof(Type));
        MethodInfo context = RequireMethod(helper, "RunWithHookContext", true, typeof(Task), typeof(Player), typeof(Func<PlayerChoiceContext, Task>));
        if (!enterCalm.IsPublic || !enterWrath.IsPublic || !enterDivinity.IsPublic || !exit.IsPublic
            || !current.IsPrivate || !changed.IsPrivate)
            throw new WatcherContractException("Watcher stance method visibility changed");
        MethodInfo[] changes = helper.GetMethods(DeclaredMethods).Where(method => method.Name == "ChangeStance").ToArray();
        if (changes.Length != 1 || !changes[0].IsPrivate || !changes[0].IsStatic
            || !changes[0].IsGenericMethodDefinition || changes[0].GetGenericArguments().Length != 1
            || changes[0].ReturnType != typeof(Task)
            || !changes[0].GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(Player), typeof(CardModel) })
            || !changes[0].GetGenericArguments()[0].GetGenericParameterConstraints().Contains(typeof(PowerModel)))
            throw new WatcherContractException("Watcher ChangeStance<T> contract changed");

        foreach (Type marker in new[] { calm, wrath, divinity })
        {
            specs.Add(new PatchSpec(RequireMethod(marker, "AfterApplied", false, typeof(Task), typeof(Creature), typeof(CardModel)),
                Postfix: nameof(MarkerAppliedPostfix)));
            specs.Add(new PatchSpec(RequireMethod(marker, "AfterRemoved", false, typeof(Task), typeof(Creature)),
                Postfix: nameof(MarkerRemovedPostfix)));
        }
        Type[] damageArgs = { typeof(Creature), typeof(decimal), typeof(ValueProp), typeof(Creature), typeof(CardModel), typeof(CardPlay) };
        foreach (Type marker in new[] { wrath, divinity })
            specs.Add(new PatchSpec(RequireMethod(marker, "ModifyDamageMultiplicative", false, typeof(decimal), damageArgs),
                Prefix: nameof(NeutralizeDamagePrefix)));
        specs.Add(new PatchSpec(RequireMethod(divinity, "AfterSideTurnEnd", false, typeof(Task),
            typeof(PlayerChoiceContext), typeof(CombatSide), typeof(IEnumerable<Creature>)), Prefix: nameof(KeepDivinityUntilNextTurnPrefix)));
        specs.Add(new PatchSpec(changed, Prefix: nameof(StanceChangedPrefix), Postfix: nameof(StanceChangedPostfix)));

        MethodInfo divinityApplied = RequireMethod(divinity, "AfterApplied", false, typeof(Task), typeof(Creature), typeof(CardModel));
        MethodInfo divinityMoveNext = RequireMoveNext(divinityApplied);
        ValidateDivinityEnergySite(PatchProcessor.GetOriginalInstructions(divinityMoveNext));
        specs.Add(new PatchSpec(divinityMoveNext, Transpiler: nameof(DivinityEnergyTranspiler)));

        // EndTurnSafely has a second, multiplayer/non-play-phase removal path outside AfterSideTurnEnd.
        MethodInfo endTurn = RequireMethod(helper, "EndTurnSafely", true, typeof(Task), typeof(Player));
        MethodInfo endTurnMoveNext = RequireMoveNext(endTurn);
        ValidateEndTurnSites(PatchProcessor.GetOriginalInstructions(endTurnMoveNext));
        specs.Add(new PatchSpec(endTurnMoveNext, Transpiler: nameof(EndTurnTranspiler)));

        MethodInfo menu = RequireMethod(typeof(NCustomRunModifiersList), "GetAllModifiers", false, typeof(IEnumerable<ModifierModel>));
        if (!menu.IsPrivate)
            throw new WatcherContractException("Custom-run modifier list contract changed");
        specs.Add(new PatchSpec(menu, Postfix: nameof(CustomModifiersPostfix)));
        foreach (Type model in new[]
        {
            typeof(FormStanceModifier), typeof(VoidSerpentStancePower), typeof(DemonReaperStancePower),
            typeof(EchoCelestialStancePower), typeof(VoidFormEffectPower), typeof(SerpentFormPower),
            typeof(DemonFormPower), typeof(ReaperFormEffectPower), typeof(EchoFormEffectPower), typeof(CelestialFormPower)
        })
        {
            if (!ModelDb.Contains(model))
                throw new WatcherContractException("Required form model missing after ModelDb.Init: " + model.FullName);
        }
        return new Binding
        {
            WatcherAssembly = assembly,
            WatcherIdentity = identity,
            Calm = calm,
            Wrath = wrath,
            Divinity = divinity,
            EnterCalm = enterCalm.CreateDelegate<Func<Player, CardModel?, Task>>(),
            EnterWrath = enterWrath.CreateDelegate<Func<Player, CardModel?, Task>>(),
            EnterDivinity = enterDivinity.CreateDelegate<Func<Player, CardModel?, Task>>(),
            ExitStance = exit.CreateDelegate<Func<Player, Task>>(),
            GetCurrentStance = current.CreateDelegate<Func<Creature, Type?>>(),
            RunWithHookContext = context.CreateDelegate<Func<Player, Func<PlayerChoiceContext, Task>, Task>>()
        };
    }

    private static Type RequireMarker(Assembly assembly, string name)
    {
        // throwOnError: false so a missing marker surfaces as our own contract exception rather
        // than a TypeLoadException. Contract failures and every other escaping exception are
        // deterministic for this process image, so TryBind converges them to Terminal
        // (DEVELOP.md section 5); only "Watcher assembly not loaded yet" is retried.
        Type? type = assembly.GetType(name, throwOnError: false);
        if (type == null)
            throw new WatcherContractException(name + " is missing from the Watcher assembly");
        if (!type.IsSealed || type.IsAbstract || !typeof(PowerModel).IsAssignableFrom(type))
            throw new WatcherContractException(name + " is no longer a sealed PowerModel");
        return type;
    }

    private static MethodInfo RequireMethod(Type type, string name, bool isStatic, Type result, params Type[] parameters)
    {
        MethodInfo[] methods = type.GetMethods(DeclaredMethods).Where(method => method.Name == name).ToArray();
        if (methods.Length != 1 || methods[0].IsStatic != isStatic || methods[0].IsGenericMethod
            || methods[0].ReturnType != result
            || !methods[0].GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameters))
            throw new WatcherContractException(type.FullName + "." + name + " signature changed");
        return methods[0];
    }

    private static MethodInfo RequirePropertyGetter(Type type, string name)
        => type.GetProperty(name)?.GetMethod
            ?? throw new WatcherContractException(type.FullName + "." + name + " getter is missing from the engine");

    private static MethodInfo RequireMoveNext(MethodInfo asyncMethod)
    {
        Type? stateMachine = asyncMethod.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
        if (stateMachine == null || stateMachine.DeclaringType != asyncMethod.DeclaringType
            || !typeof(IAsyncStateMachine).IsAssignableFrom(stateMachine))
            throw new WatcherContractException(Describe(asyncMethod) + " async state-machine contract changed");
        return RequireMethod(stateMachine, "MoveNext", false, typeof(void));
    }

    private static string Describe(MethodInfo method) => method.DeclaringType?.FullName + "." + method.Name;
    private static MethodInfo Hook(string name) => typeof(FormStanceWatcherBridge).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new WatcherContractException("Forms own hook " + typeof(FormStanceWatcherBridge).FullName + "." + name + " is missing");
    private static HarmonyMethod? ToPatch(string? name) => name == null ? null : new HarmonyMethod(Hook(name));

    private static void VerifyInstalled(PatchSpec spec)
    {
        HarmonyLib.Patches? info = Harmony.GetPatchInfo(spec.Target);
        if (info == null
            || (spec.Prefix != null && !info.Prefixes.Any(patch => patch.owner == HarmonyId && patch.PatchMethod == Hook(spec.Prefix)))
            || (spec.Postfix != null && !info.Postfixes.Any(patch => patch.owner == HarmonyId && patch.PatchMethod == Hook(spec.Postfix)))
            || (spec.Transpiler != null && !info.Transpilers.Any(patch => patch.owner == HarmonyId && patch.PatchMethod == Hook(spec.Transpiler))))
            throw new WatcherContractException("Incomplete form bridge patch: " + Describe(spec.Target));
    }

    public static FormStanceKind KindOfMarker(Type? markerType)
    {
        Binding? binding = Volatile.Read(ref _binding);
        if (binding == null || markerType == null)
            return FormStanceKind.None;
        if (markerType == binding.Calm) return FormStanceKind.Calm;
        if (markerType == binding.Wrath) return FormStanceKind.Wrath;
        if (markerType == binding.Divinity) return FormStanceKind.Divinity;
        return FormStanceKind.None;
    }

    public static FormStanceKind CurrentKind(Player player)
    {
        FormStanceMode.RequireAvailable();
        if (!TryAcquireLease(out BindingLease lease))
            throw new InvalidOperationException("Forms unavailable: " + UnavailableReason);
        return KindOfMarker(lease.Binding.GetCurrentStance(player.Creature));
    }

    public static async Task Enter(Player player, FormStanceKind kind, CardModel? source)
    {
        if (!FormStanceMode.IsEnabled(player))
            throw new InvalidOperationException("Watcher form entry requires the custom-run modifier");
        if (!TryAcquireLease(out BindingLease lease))
            throw new InvalidOperationException("Forms unavailable: " + UnavailableReason);
        Binding binding = lease.Binding;
        // Every supported internal caller now comes here, rather than applying a second stance system.
        await RemoveLegacyInternalStances(player);
        if (!IsLeaseCurrent(lease))
            throw new InvalidOperationException("Forms binding changed during entry; operation aborted");
        switch (kind)
        {
            case FormStanceKind.Calm: await binding.EnterCalm(player, source); break;
            case FormStanceKind.Wrath: await binding.EnterWrath(player, source); break;
            case FormStanceKind.Divinity: await binding.EnterDivinity(player, source); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    public static async Task Exit(Player player)
    {
        if (!FormStanceMode.IsEnabled(player))
            throw new InvalidOperationException("Watcher form exit requires the custom-run modifier");
        if (!TryAcquireLease(out BindingLease lease))
            throw new InvalidOperationException("Forms unavailable: " + UnavailableReason);
        if (!IsLeaseCurrent(lease))
            throw new InvalidOperationException("Forms binding changed during exit; operation aborted");
        await lease.Binding.ExitStance(player);
    }

    /// <summary>
    /// Protect an old/direct internal caller without ever removing the new form carriers here.
    /// The optional Spire1 stance types are matched by full name; Forms.dll has no Spire1 reference.
    /// </summary>
    private static async Task RemoveLegacyInternalStances(Player player)
    {
        PowerModel[] legacy = player.Creature.Powers
            .Where(power => power.GetType().FullName is
                "Spire1.Spire1Code.Powers.CalmPower"
                or "Spire1.Spire1Code.Powers.WrathPower"
                or "Spire1.Spire1Code.Powers.DivinityPower")
            .ToArray();
        foreach (PowerModel power in legacy)
            await PowerCmd.Remove(power);
    }
    private static void MarkerAppliedPostfix(PowerModel __instance, CardModel? __1, ref Task __result)
    {
        // Non-throwing selection test: a shutdown race must not turn this native hook into an
        // exception, and a non-Forms run keeps its native behavior untouched.
        if (FormStanceMode.IsSelectedAndBound(__instance.Owner.Player))
            __result = AfterMarkerApplied(__result, __instance, __1);
    }

    private static async Task AfterMarkerApplied(Task original, PowerModel marker, CardModel? source)
    {
        await original;
        if (!TryAcquireLease(out BindingLease lease))
            return; // teardown/terminal: stop before touching native delegates
        Creature owner = marker.Owner;
        if (owner.Player == null || owner.CombatState == null || CombatManager.Instance.IsEnding || !owner.Powers.Contains(marker))
            return;
        await RemoveLegacyInternalStances(owner.Player);
        if (!IsLeaseCurrent(lease) || !owner.Powers.Contains(marker))
            return;
        WatcherFormStancePower[] carriers = owner.Powers.OfType<WatcherFormStancePower>().ToArray();
        if (carriers.Any(carrier => ReferenceEquals(carrier.NativeMarker, marker)))
            return;
        foreach (WatcherFormStancePower old in carriers)
            await PowerCmd.Remove(old);
        if (!IsLeaseCurrent(lease) || !owner.Powers.Contains(marker) || CombatManager.Instance.IsEnding)
            return;
        // The hook context owns the complete carrier-entry task, including its exact-effect
        // cleanup on a late fault. A player choice may pause this task onto a native hook action;
        // do not await the paused body again after the helper returns.
        await lease.Binding.RunWithHookContext(owner.Player, async context =>
        {
            if (!IsLeaseCurrent(lease) || !owner.Powers.Contains(marker) || CombatManager.Instance.IsEnding)
                return;
            WatcherFormStancePower tracking = FormStanceMode.CreateTracking(KindOfMarker(marker.GetType()), marker);
            tracking.BindEntryContext(context);
            try
            {
                await PowerCmd.Apply(context, tracking, owner, 1m, owner, source);
                if (IsLeaseCurrent(lease) && !CombatManager.Instance.IsEnding
                    && owner.Powers.Contains(marker) && !owner.Powers.Contains(tracking))
                    throw new InvalidOperationException("A power hook rejected the required Watcher form carrier");
            }
            catch (Exception entryError)
            {
                // PowerCmd also awaits AfterPowerAmountChanged after the carrier's own
                // AfterApplied has returned. Keep cleanup inside this complete hook task.
                try
                {
                    if (owner.Powers.Contains(tracking))
                        await PowerCmd.Remove(tracking);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("Form entry and exact-carrier cleanup both failed", entryError, cleanupError);
                }
                throw;
            }
        });
    }

    private static void MarkerRemovedPostfix(PowerModel __instance, Creature __0, ref Task __result)
    {
        if (FormStanceMode.IsSelectedAndBound(__0.Player))
            __result = AfterMarkerRemoved(__result, __instance, __0);
    }

    private static async Task AfterMarkerRemoved(Task original, PowerModel marker, Creature owner)
    {
        // Capture the exact binding generation BEFORE the native await, then verify it after the
        // await and before every PowerCmd.Remove. A shutdown/terminal during the await therefore
        // performs no further side effects while the native semantics still complete.
        bool hadLease = TryAcquireLease(out BindingLease lease);
        try
        {
            await original; // Preserve native VFX removal and native Calm's sole +2 energy.
        }
        finally
        {
            if (hadLease && IsLeaseCurrent(lease))
            {
                foreach (WatcherFormStancePower carrier in owner.Powers.OfType<WatcherFormStancePower>()
                    .Where(carrier => ReferenceEquals(carrier.NativeMarker, marker)).ToArray())
                {
                    if (!IsLeaseCurrent(lease))
                        break;
                    await PowerCmd.Remove(carrier);
                }
            }
        }
    }

    private static bool NeutralizeDamagePrefix(PowerModel __instance, ref decimal __result)
    {
        if (!FormStanceMode.IsSelectedAndBound(__instance.Owner.Player))
            return true;
        __result = 1m;
        return false;
    }

    private static bool KeepDivinityUntilNextTurnPrefix(PowerModel __instance, ref Task __result)
    {
        if (!FormStanceMode.IsSelectedAndBound(__instance.Owner.Player))
            return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool StanceChangedPrefix(Player __0, ref Task __result)
    {
        if (!FormStanceMode.IsSelectedAndBound(__0) || !CombatManager.Instance.IsOverOrEnding)
            return true;
        // Combat-end cleanup must not pay Violet Lotus or draw cards through this notification.
        __result = Task.CompletedTask;
        return false;
    }

    private static void StanceChangedPostfix(Player __0, Type? __1, Type? __2, ref Task __result)
    {
        if (FormStanceMode.IsSelectedAndBound(__0) && __1 != __2 && !CombatManager.Instance.IsOverOrEnding)
            __result = AfterStanceChanged(__result, __0, __1, __2);
    }

    private static async Task AfterStanceChanged(Task original, Player player, Type? previous, Type? next)
    {
        await original; // Original Type comparisons dispatch Watcher's Rushdown, Fortress, Flurry and Lotus.
        if (!TryAcquireLease(out BindingLease lease) || CombatManager.Instance.IsOverOrEnding)
            return;
        FormStanceKind fromKind = KindOfMarker(previous);
        FormStanceKind toKind = KindOfMarker(next);
        // Foreseen is not one of the replaced stances. Do not invent a local None -> None change.
        if (fromKind == FormStanceKind.None && toKind == FormStanceKind.None)
            return;
        if (!IsLeaseCurrent(lease))
            return;
        // Notify the optional Spire1 stance-change consumers through the documented reflection
        // entry point. Spire1 absent or mismatched -> skip; Forms' own lifecycle is unaffected.
        await lease.Binding.RunWithHookContext(player,
            ctx => Spire1StanceNotification.Dispatch(player, ctx, (int)fromKind, (int)toKind));
    }

    private static IEnumerable<ModifierModel> CustomModifiersPostfix(IEnumerable<ModifierModel> __result)
    {
        bool found = false;
        foreach (ModifierModel modifier in __result)
        {
            if (modifier is FormStanceModifier)
            {
                if (!IsAvailable || found)
                    continue;
                found = true;
            }
            yield return modifier;
        }
        if (IsAvailable && !found)
            yield return ModelDb.Modifier<FormStanceModifier>().ToMutable();
    }

    private static bool Calls(CodeInstruction instruction, MethodInfo method)
        => (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt)
            && instruction.operand is MethodInfo operand && operand == method;

    private static MethodInfo GainEnergyMethod => RequireMethod(typeof(PlayerCmd), nameof(PlayerCmd.GainEnergy), true,
        typeof(Task), typeof(decimal), typeof(Player));
    private static MethodInfo RemovePowerMethod => typeof(PowerCmd).GetMethod(nameof(PowerCmd.Remove), new[] { typeof(PowerModel) })
        ?? throw new WatcherContractException("PowerCmd.Remove(PowerModel) is missing from the engine");

    private static int ValidateDivinityEnergySite(IReadOnlyList<CodeInstruction> instructions)
    {
        // Validate the actual transpiler input too, not just the unpatched body during preflight.
        MethodInfo gain = GainEnergyMethod;
        List<CodeInstruction> body = instructions.Where(instruction => instruction.opcode != OpCodes.Nop).ToList();
        int[] gainSites = body.Select((instruction, index) => (instruction, index))
            .Where(item => item.instruction.operand is MethodInfo method && method.DeclaringType == typeof(PlayerCmd)
                && method.Name == nameof(PlayerCmd.GainEnergy)).Select(item => item.index).ToArray();
        if (gainSites.Length != 1 || !Calls(body[gainSites[0]], gain))
            throw new WatcherContractException("Divinity.AfterApplied must contain exactly one PlayerCmd.GainEnergy(decimal, Player) call");
        int site = gainSites[0];
        MethodInfo ownerGetter = RequirePropertyGetter(typeof(PowerModel), nameof(PowerModel.Owner));
        MethodInfo playerGetter = RequirePropertyGetter(typeof(Creature), nameof(Creature.Player));
        if (site < 5 || !Calls(body[site - 1], playerGetter) || !Calls(body[site - 2], ownerGetter))
            throw new WatcherContractException("Divinity entry energy recipient is no longer this.Owner.Player");
        int load = site - 3;
        int constructor;
        if (IsLocalLoad(body[load]))
            constructor = load - 1;
        else if (body[load].opcode == OpCodes.Ldfld && body[load].operand is FieldInfo field
            && field.FieldType.FullName == "WatcherMod.Divinity" && load > 0 && body[load - 1].opcode == OpCodes.Ldarg_0)
            constructor = load - 2;
        else
            throw new WatcherContractException("Divinity entry energy receiver load changed");
        ConstructorInfo decimalInt = typeof(decimal).GetConstructor(new[] { typeof(int) })!;
        if (constructor < 1 || body[constructor].opcode != OpCodes.Newobj
            || !Equals(body[constructor].operand, decimalInt) || !LoadsThree(body[constructor - 1]))
            throw new WatcherContractException("Divinity entry energy must be the literal decimal 3");
        return instructions.IndexOfReference(body[site]);
    }

    private static bool IsLocalLoad(CodeInstruction instruction)
        => instruction.opcode == OpCodes.Ldloc || instruction.opcode == OpCodes.Ldloc_S
            || instruction.opcode == OpCodes.Ldloc_0 || instruction.opcode == OpCodes.Ldloc_1
            || instruction.opcode == OpCodes.Ldloc_2 || instruction.opcode == OpCodes.Ldloc_3;

    private static bool LoadsThree(CodeInstruction instruction)
        => instruction.opcode == OpCodes.Ldc_I4_3
            || ((instruction.opcode == OpCodes.Ldc_I4 || instruction.opcode == OpCodes.Ldc_I4_S)
                && Convert.ToInt32(instruction.operand) == 3);

    private static IEnumerable<CodeInstruction> DivinityEnergyTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> body = instructions.Select(instruction => new CodeInstruction(instruction)).ToList();
        int site = ValidateDivinityEnergySite(body);
        body[site].opcode = OpCodes.Call;
        body[site].operand = Hook(nameof(GainDivinityEntryEnergy));
        return body;
    }

    private static async Task GainDivinityEntryEnergy(decimal amount, Player player)
    {
        // Preserve the native grant for ordinary (non-Forms) runs and after teardown. Only an
        // active Bound Forms run suppresses it, because CelestialFormPower grants it instead.
        if (!CallbacksAllowed || !FormStanceMode.IsSelected(player))
            await PlayerCmd.GainEnergy(amount, player);
        // In form mode CelestialFormPower alone grants max(round, 3). No grant-then-subtract.
    }

    private static int ValidateEndTurnSites(IReadOnlyList<CodeInstruction> body)
    {
        int[] removes = body.Select((instruction, index) => (instruction, index))
            .Where(item => Calls(item.instruction, RemovePowerMethod)).Select(item => item.index).ToArray();
        int[] notifications = body.Select((instruction, index) => (instruction, index))
            .Where(item => item.instruction.operand is MethodInfo method
                && method.DeclaringType?.FullName == "WatcherMod.WatcherCombatHelper" && method.Name == "OnStanceChanged")
            .Select(item => item.index).ToArray();
        int currentCalls = body.Count(instruction => instruction.operand is MethodInfo method
            && method.DeclaringType?.FullName == "WatcherMod.WatcherCombatHelper" && method.Name == "GetCurrentStance");
        int endCalls = body.Count(instruction => instruction.operand is MethodInfo method
            && method.DeclaringType == typeof(PlayerCmd) && method.Name == nameof(PlayerCmd.EndTurn));
        int divinityTokens = body.Count(instruction => instruction.opcode == OpCodes.Ldtoken
            && instruction.operand is Type type && type.FullName == "WatcherMod.Divinity");
        if (removes.Length != 1 || notifications.Length != 1 || removes[0] >= notifications[0]
            || currentCalls != 1 || endCalls != 2 || divinityTokens != 1)
            throw new WatcherContractException("Watcher EndTurnSafely fallback removal/notification contract changed");
        MethodInfo notify = (MethodInfo)body[notifications[0]].operand;
        if (!notify.IsStatic || notify.ReturnType != typeof(Task)
            || !notify.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(Player), typeof(Type), typeof(Type) }))
            throw new WatcherContractException("EndTurnSafely notification signature changed");
        int remove = removes[0];
        int branch = remove - 2;
        if (remove < 5
            || body[remove - 5].operand is not MethodInfo getPower
            || getPower.DeclaringType != typeof(Creature) || getPower.Name != nameof(Creature.GetPower)
            || !getPower.IsGenericMethod || getPower.GetGenericArguments().Length != 1
            || getPower.GetGenericArguments()[0].FullName != "WatcherMod.Divinity"
            || (body[branch].opcode != OpCodes.Brfalse && body[branch].opcode != OpCodes.Brfalse_S)
            || body[branch].operand is not Label exitLabel)
            throw new WatcherContractException("EndTurnSafely Divinity null-branch shape changed");
        int markerLocal = LocalIndex(body[remove - 4], store: true);
        if (markerLocal < 0 || LocalIndex(body[branch - 1], store: false) != markerLocal
            || LocalIndex(body[remove - 1], store: false) != markerLocal)
            throw new WatcherContractException("EndTurnSafely removal no longer uses its checked Divinity local");
        int[] exits = body.Select((instruction, index) => (instruction, index))
            .Where(item => item.instruction.labels.Contains(exitLabel)).Select(item => item.index).ToArray();
        if (exits.Length != 1 || exits[0] <= notifications[0]
            || (body[exits[0]].opcode != OpCodes.Leave && body[exits[0]].opcode != OpCodes.Leave_S)
            || body.Skip(remove - 4).Take(4).Any(instruction => instruction.blocks.Count != 0)
            || body[remove - 1].labels.Count != 0 || body[remove].labels.Count != 0)
            throw new WatcherContractException("EndTurnSafely fallback branch no longer encloses removal and notification");
        return branch;
    }

    private static int LocalIndex(CodeInstruction instruction, bool store)
    {
        OpCode code = instruction.opcode;
        if (code == (store ? OpCodes.Stloc_0 : OpCodes.Ldloc_0)) return 0;
        if (code == (store ? OpCodes.Stloc_1 : OpCodes.Ldloc_1)) return 1;
        if (code == (store ? OpCodes.Stloc_2 : OpCodes.Ldloc_2)) return 2;
        if (code == (store ? OpCodes.Stloc_3 : OpCodes.Ldloc_3)) return 3;
        if (code != (store ? OpCodes.Stloc : OpCodes.Ldloc)
            && code != (store ? OpCodes.Stloc_S : OpCodes.Ldloc_S)) return -1;
        return instruction.operand switch
        {
            LocalBuilder local => local.LocalIndex,
            LocalVariableInfo local => local.LocalIndex,
            byte index => index,
            short index => index,
            int index => index,
            _ => -1
        };
    }

    private static IEnumerable<CodeInstruction> EndTurnTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        List<CodeInstruction> body = instructions.Select(instruction => new CodeInstruction(instruction)).ToList();
        int branch = ValidateEndTurnSites(body);
        var predicate = new CodeInstruction(OpCodes.Call, Hook(nameof(ShouldRunEndTurnDivinityRemoval)));
        predicate.labels.AddRange(body[branch].labels);
        body[branch].labels.Clear();
        body.Insert(branch, predicate);
        // Keep the original Remove/await/OnStanceChanged calls. An ordinary run that becomes
        // pending during Remove must still finish its own native continuation, without a lease.
        return body;
    }

    private static bool ShouldRunEndTurnDivinityRemoval(PowerModel? marker)
        => marker != null && !(CallbacksAllowed && FormStanceMode.IsSelected(marker.Owner.Player)
            && KindOfMarker(marker.GetType()) == FormStanceKind.Divinity);
}

internal static class FormStanceInstructionLookup
{
    internal static int IndexOfReference(this IReadOnlyList<CodeInstruction> instructions, CodeInstruction target)
    {
        for (int i = 0; i < instructions.Count; i++)
            if (ReferenceEquals(instructions[i], target))
                return i;
        throw new FormStanceWatcherBridge.WatcherContractException(
            "Validated IL instruction disappeared from the transpiler input");
    }
}

/// <summary>
/// Reflection-only notification to the optional Spire1 stance-change consumers
/// (<c>Spire1.Spire1Code.Interop.FormsCompatibilityEntryPoint.Dispatch</c>). No Spire1 AssemblyRef:
/// the type and method are resolved from the loaded assembly by full name. Missing or mismatched
/// Spire1 -> the notification is skipped and Forms keeps running.
/// </summary>
internal static class Spire1StanceNotification
{
    private const string Spire1NotificationType = "Spire1.Spire1Code.Interop.FormsCompatibilityEntryPoint";
    private static readonly object Gate = new();
    private static bool _resolved;
    private static MethodInfo? _dispatch;
    private static Assembly? _assembly;
    private static string? _identity;

    internal static Task Dispatch(Player player, PlayerChoiceContext ctx, int previousKind, int nextKind)
    {
        MethodInfo? dispatch = Resolve();
        if (dispatch == null)
            return Task.CompletedTask;
        try
        {
            object? result = dispatch.Invoke(null, new object[] { player, ctx, previousKind, nextKind });
            return result as Task ?? Task.CompletedTask;
        }
        catch (Exception error)
        {
            Log.Error("Forms: Spire1 stance-change notification failed (skipped): "
                + (error.InnerException ?? error).Message);
            return Task.CompletedTask;
        }
    }

    /// <summary>Drops the cached Spire1 MethodInfo (called from bridge Shutdown).</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _resolved = false;
            _dispatch = null;
            _assembly = null;
            _identity = null;
        }
    }

    private static MethodInfo? Resolve()
    {
        lock (Gate)
        {
            Assembly[] carriers = AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => assembly.GetType(Spire1NotificationType, throwOnError: false) != null)
                .ToArray();
            if (carriers.Length == 0)
            {
                // Spire1 absent: nothing to notify. Do not cache a negative result, so a later
                // Spire1 load is picked up.
                _resolved = false;
                _dispatch = null;
                _assembly = null;
                _identity = null;
                return null;
            }
            if (carriers.Length != 1)
            {
                Log.Error("Forms: multiple Spire1 assemblies expose the compatibility entry point; notification disabled.");
                _resolved = true;
                _dispatch = null;
                _assembly = null;
                _identity = null;
                return null;
            }

            Assembly assembly = carriers[0];
            string identity = AssemblyIdentity(assembly);
            if (_resolved && _dispatch != null && ReferenceEquals(_assembly, assembly)
                && string.Equals(_identity, identity, StringComparison.Ordinal))
                return _dispatch;

            // Identity changed (or first resolve): never keep an old static MethodInfo.
            _dispatch = null;
            _assembly = null;
            _identity = null;
            _resolved = true;
            Type? type = assembly.GetType(Spire1NotificationType, throwOnError: false);
            if (type == null)
                return null;
            MethodInfo? method = type.GetMethod("Dispatch",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(Player), typeof(PlayerChoiceContext), typeof(int), typeof(int) },
                modifiers: null);
            if (method == null || method.ReturnType != typeof(Task))
            {
                Log.Error("Forms: Spire1 compatibility entry point signature mismatch; notification disabled.");
                return null;
            }
            _dispatch = method;
            _assembly = assembly;
            _identity = identity;
            return _dispatch;
        }
    }

    private static string AssemblyIdentity(Assembly assembly)
    {
        try
        {
            return assembly.FullName + "|MVID=" + assembly.ManifestModule.ModuleVersionId.ToString("N");
        }
        catch (Exception error)
        {
            return assembly.FullName + "|MVID=unavailable(" + error.GetType().Name + ")";
        }
    }
}
