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
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

namespace Forms.FormsCode;

/// <summary>
/// Scopes the actual host energy/draw commands to one captured Celestial combat. The host
/// algorithms still run; the adapters below check after their awaiters complete and before
/// the resumed host state machines can publish another side effect. Model callback scopes are
/// suspended so a listener's own independent commands are not mistaken for this grant.
///
/// The remove-then-add move performed by the native draw is one synchronous segment. It opens a
/// <see cref="CelestialPilePublication.Frame"/> before the real source removal and closes it in the
/// same segment, so every UI consumer of that one source publishes exactly once from the final real
/// pile instead of watching a transiently missing card. Business events, the state tracker and every
/// model mutation still execute in their native order; no business delegate is captured, replayed,
/// forced to a task terminal state, or given a speculative Card/Pile view.
/// </summary>
internal static class CelestialResourceTransaction
{
    private sealed class Scope
    {
        internal required CelestialFormPower.EntryCombat Entry;
        internal volatile bool Active = true;
        internal CelestialPilePublication.Frame? PendingRemoval;
    }

    private static readonly AsyncLocal<Scope?> Current = new();

    internal static async Task Grant(CelestialFormPower.EntryCombat entry, PlayerChoiceContext context, int amount)
    {
        Scope? previous = Current.Value;
        var scope = new Scope { Entry = entry };
        Current.Value = scope;
        try
        {
            entry.RequireCurrent();
            await PlayerCmd.GainEnergy(amount, entry.Player);
            entry.RequireCurrent();
            await CardPileCmd.Draw(context, amount, entry.Player);
            entry.RequireCurrent();
        }
        catch (Exception error)
        {
            FinishPendingFailure(scope, error);
            throw;
        }
        finally
        {
            // Detached child tasks may retain this execution context after the grant has ended.
            // A pending frame can only survive a segment that never reached its destination, so it
            // is restored and published here; no thread-local barrier outlives this segment.
            scope.Active = false;
            Current.Value = previous;
            CelestialPilePublication.Frame? dangling = scope.PendingRemoval;
            scope.PendingRemoval = null;
            DetachedAbort(dangling, null);
        }
    }

    private static Scope? ActiveScope()
    {
        Scope? scope = Current.Value;
        if (scope != null && !scope.Active)
            throw new OperationCanceledException("Celestial resource transaction already completed.");
        return scope;
    }

    private static void RequireCurrent() => ActiveScope()?.Entry.RequireCurrent();

    // Awaiter.GetResult must run first: a real host/listener failure keeps its original identity.
    internal static void GetResult(ref TaskAwaiter awaiter)
    {
        awaiter.GetResult();
        RequireCurrent();
    }

    internal static T GetResult<T>(ref TaskAwaiter<T> awaiter)
    {
        T result = awaiter.GetResult();
        RequireCurrent();
        return result;
    }

    internal static void CommitEnergy(PlayerCombatState playerState, decimal amount)
    {
        Scope? scope = ActiveScope();
        if (scope == null) { playerState.GainEnergy(amount); return; }
        scope.Entry.RequireCurrent();
        if (!ReferenceEquals(playerState, scope.Entry.PlayerState))
            throw new OperationCanceledException("Celestial energy target changed.");
        Current.Value = null;
        try { playerState.GainEnergy(amount); }
        finally { Current.Value = scope; }
        scope.Entry.RequireCurrent();
    }

    /// <summary>
    /// The real source removal of the granted move. The barrier frame is activated before this
    /// mutation, so every source UI consumer reached from the removal, from a nested independent
    /// command and from the destination insert sees one source-local barrier instead of the
    /// half-applied move. A card without a pile keeps the native body and opens no frame.
    /// </summary>
    internal static void RemoveFromCurrentPile(CardModel card, bool silent)
    {
        Scope? scope = ActiveScope();
        if (scope == null) { card.RemoveFromCurrentPile(silent); return; }
        scope.Entry.RequireCurrent();
        CardPile? source = card.Pile;
        // The fixed host exposes its backing List through Cards; validate before mutation.
        List<CardModel>? storage = source?.Cards as List<CardModel>;
        if (source != null && storage == null)
            throw new InvalidOperationException("Unsupported Celestial source pile storage.");
        if (scope.PendingRemoval != null)
            throw new InvalidOperationException("Celestial removal did not reach its destination.");
        if (source == null) { card.RemoveFromCurrentPile(silent); return; }
        int index = storage!.IndexOf(card);
        if (index < 0)
            throw new InvalidOperationException("Celestial source pile does not contain its own card.");
        CelestialPilePublication.Frame frame =
            CelestialPilePublication.Begin(scope.Entry, source, storage, card, index);
        CelestialPilePublication.OwnToken? own =
            CelestialPilePublication.EnterOwn(source, card, removal: true);
        Scope? previous = Current.Value;
        try
        {
            // Business listeners run as independent commands, never as part of this grant.
            CelestialPilePublication.Activate(frame);
            Current.Value = null;
            try { card.RemoveFromCurrentPile(silent); }
            finally { Current.Value = previous; }
            CelestialPilePublication.Deactivate(frame);
            scope.Entry.RequireCurrent();
            scope.PendingRemoval = frame;
        }
        catch (Exception error)
        {
            // Pre-insert failure: restore only this still-eligible card, then publish the final view.
            CelestialPilePublication.Deactivate(frame);
            DetachedAbort(frame, error);
            throw;
        }
        finally { CelestialPilePublication.ExitOwn(own); }
    }

    /// <summary>
    /// The real destination insert of the granted move. The physical insert commits the move: from
    /// that point on no failure restores the card to its source. A card already taken over by an
    /// independent business mutation is never inserted a second time.
    /// </summary>
    internal static void AddToPile(CardPile pile, CardModel card, int index, bool silent)
    {
        Scope? scope = ActiveScope();
        if (scope == null) { pile.AddInternal(card, index, silent); return; }
        CelestialPilePublication.Frame? frame = scope.PendingRemoval;
        if (frame != null && !ReferenceEquals(frame.Card, card))
            throw new InvalidOperationException("Celestial destination card changed.");
        try
        {
            scope.Entry.RequireCurrent();
            if (frame != null && frame.State != CelestialPilePublication.FrameState.Prepared)
                throw new OperationCanceledException(
                    "Celestial destination card was moved independently before its granted insertion.");
            // An independent ownership or removed-from-state write touches no pile list, so no storage
            // recorder can see it. Re-check at the real destination boundary: a card the business has
            // re-owned or retired must never be inserted by this grant.
            if (frame != null && !StillOurs(frame))
            {
                frame.State = CelestialPilePublication.FrameState.ExternallyTakenOver;
                throw new OperationCanceledException(
                    "Celestial destination card was independently re-owned or removed from state before its granted insertion.");
            }
            CelestialPilePublication.OwnToken? own = frame == null
                ? null
                : CelestialPilePublication.EnterOwn(pile, card, removal: false);
            Scope? previous = Current.Value;
            try
            {
                if (frame != null) CelestialPilePublication.Activate(frame);
                Current.Value = null;
                try { pile.AddInternal(card, index, silent); }
                finally { Current.Value = previous; }
            }
            finally
            {
                if (frame != null) CelestialPilePublication.Deactivate(frame);
                CelestialPilePublication.ExitOwn(own);
            }
            scope.Entry.RequireCurrent();
        }
        catch (Exception error)
        {
            FinishPendingFailure(scope, error);
            throw;
        }
        if (frame == null) return;
        scope.PendingRemoval = null;
        DetachedClose(frame,
            frame.State == CelestialPilePublication.FrameState.Prepared
                ? CelestialPilePublication.FrameState.DestinationInserted
                : frame.State, null);
    }

    internal static void InvokeDrawn(CardModel card)
    {
        Scope? scope = ActiveScope();
        if (scope == null) { card.InvokeDrawn(); return; }
        scope.Entry.RequireCurrent();
        Current.Value = null;
        try { card.InvokeDrawn(); }
        finally { Current.Value = scope; }
        scope.Entry.RequireCurrent();
    }

    private static readonly object ForeignLock = new();
    private static readonly Dictionary<MethodInfo, int> ForeignSlots = new();
    private static readonly List<Delegate> ForeignDelegates = new();

    internal static int RegisterForeignVoid2(MethodInfo method, Type t1, Type t2)
    {
        lock (ForeignLock)
        {
            if (ForeignSlots.TryGetValue(method, out int existing))
                return existing;
            Type delegateType = typeof(Action<,>).MakeGenericType(t1, t2);
            Delegate del = Delegate.CreateDelegate(delegateType, method);
            ForeignDelegates.Add(del);
            int slot = ForeignDelegates.Count - 1;
            ForeignSlots[method] = slot;
            return slot;
        }
    }

    internal static void InvokeForeignVoid<T1, T2>(T1 arg1, T2 arg2, int slot)
    {
        Action<T1, T2> del;
        lock (ForeignLock) { del = (Action<T1, T2>)ForeignDelegates[slot]; }
        Scope? scope = Suspend();
        try { del(arg1, arg2); }
        finally { Restore(scope); }
        scope?.Entry.RequireCurrent();
    }

    // Model callbacks are independent work, including callbacks which start a new entry.
    // Disable only while invoking the callback; its own async continuation captures null.
    private static Scope? Suspend()
    {
        Scope? scope = ActiveScope();
        if (scope == null) return null;
        scope.Entry.RequireCurrent();
        Current.Value = null;
        return scope;
    }

    private static void Restore(Scope? scope)
    {
        if (scope != null) Current.Value = scope;
    }

    internal static Task AfterModifyingEnergyGain(AbstractModel model)
    {
        Scope? scope = Suspend();
        try { return model.AfterModifyingEnergyGain(); }
        finally { Restore(scope); }
    }

    internal static Task AfterPreventingDraw(AbstractModel model)
    {
        Scope? scope = Suspend();
        try { return model.AfterPreventingDraw(); }
        finally { Restore(scope); }
    }

    internal static Task AfterCardEnteredCombat(AbstractModel model, CardModel card)
    {
        Scope? scope = Suspend();
        try { return model.AfterCardEnteredCombat(card); }
        finally { Restore(scope); }
    }

    internal static Task AfterCardChangedPiles(AbstractModel model, CardModel card, PileType oldPile, AbstractModel? clonedBy)
    {
        Scope? scope = Suspend();
        try { return model.AfterCardChangedPiles(card, oldPile, clonedBy); }
        finally { Restore(scope); }
    }

    internal static Task AfterCardChangedPilesLate(AbstractModel model, CardModel card, PileType oldPile, AbstractModel? clonedBy)
    {
        Scope? scope = Suspend();
        try { return model.AfterCardChangedPilesLate(card, oldPile, clonedBy); }
        finally { Restore(scope); }
    }

    internal static Task AfterCardDrawnEarly(AbstractModel model, PlayerChoiceContext context, CardModel card, bool fromHandDraw)
    {
        Scope? scope = Suspend();
        try { return model.AfterCardDrawnEarly(context, card, fromHandDraw); }
        finally { Restore(scope); }
    }

    internal static Task AfterCardDrawn(AbstractModel model, PlayerChoiceContext context, CardModel card, bool fromHandDraw)
    {
        Scope? scope = Suspend();
        try { return model.AfterCardDrawn(context, card, fromHandDraw); }
        finally { Restore(scope); }
    }

    internal static Task AfterShuffle(AbstractModel model, PlayerChoiceContext context, Player player)
    {
        Scope? scope = Suspend();
        try { return model.AfterShuffle(context, player); }
        finally { Restore(scope); }
    }

    internal static decimal ModifyEnergyGain(AbstractModel model, Player player, decimal amount)
    {
        Scope? previous = ActiveScope();
        if (previous == null) return model.ModifyEnergyGain(player, amount);
        previous.Entry.RequireCurrent();
        Current.Value = null;
        decimal result;
        try { result = model.ModifyEnergyGain(player, amount); }
        finally { Current.Value = previous; }
        previous.Entry.RequireCurrent();
        return result;
    }

    internal static bool ShouldDraw(AbstractModel model, Player player, bool fromHandDraw)
    {
        Scope? previous = ActiveScope();
        if (previous == null) return model.ShouldDraw(player, fromHandDraw);
        previous.Entry.RequireCurrent();
        Current.Value = null;
        bool result;
        try { result = model.ShouldDraw(player, fromHandDraw); }
        finally { Current.Value = previous; }
        previous.Entry.RequireCurrent();
        return result;
    }

    internal static void ModifyShuffleOrder(AbstractModel model, Player player, List<CardModel> cards, bool isInitialShuffle)
    {
        Scope? previous = ActiveScope();
        if (previous == null) { model.ModifyShuffleOrder(player, cards, isInitialShuffle); return; }
        previous.Entry.RequireCurrent();
        Current.Value = null;
        try { model.ModifyShuffleOrder(player, cards, isInitialShuffle); }
        finally { Current.Value = previous; }
        previous.Entry.RequireCurrent();
    }

    // The grant may only insert a card that is still the captured player's and still part of the
    // combat/run state. Both facts are host-owned and are re-read at the real destination boundary.
    private static bool StillOurs(CelestialPilePublication.Frame frame) =>
        ReferenceEquals(frame.Card.Owner, frame.Entry.Player) && !frame.Card.HasBeenRemovedFromState;

    private static void FinishPendingFailure(Scope scope, Exception original)
    {
        CelestialPilePublication.Frame? pending = scope.PendingRemoval;
        scope.PendingRemoval = null;
        if (pending != null) DetachedAbort(pending, original);
    }

    // UI publication is not part of the grant: a continuation it resumes synchronously must not be
    // captured by this transaction's async scope, exactly like a listener's own command.
    private static void DetachedClose(CelestialPilePublication.Frame frame,
        CelestialPilePublication.FrameState terminal, Exception? original)
    {
        Scope? scope = Current.Value;
        Current.Value = null;
        try { CelestialPilePublication.Close(frame, terminal, original); }
        finally { Current.Value = scope; }
    }

    private static void DetachedAbort(CelestialPilePublication.Frame? frame, Exception? original)
    {
        Scope? scope = Current.Value;
        Current.Value = null;
        try { CelestialPilePublication.Abort(frame, original); }
        finally { Current.Value = scope; }
    }

    internal static void EnsurePileConsumersSupported() => CelestialPilePublication.EnsureSupported();
}

/// <summary>
/// Source-local UI publication barrier for one Celestial remove-then-add synchronous segment.
///
/// Only the concrete host UI methods that publish a pile view are intercepted
/// (NCombatCardPile.RemoveCard/AddCard, NCardPileScreen.OnPileContentsChanged,
/// NCombatPileCardSelectScreen.UpdatePileContents). The model, the state tracker, every business
/// event and every card collection stays real; nothing here fabricates a Cards list, a Card.Pile or
/// a filter result. While a frame for a pile is unresolved those concrete methods record their target
/// and do not run. When the segment terminates the frame is closed and each still-live consumer of
/// that same source runs once against the final real pile, and only when no unresolved ancestor for
/// the same source remains. There is no publication permit and no frame epoch: while an active frame
/// covers that source every one of those calls is withheld, including one started by a synchronous
/// continuation of an earlier publication.
/// </summary>
internal static class CelestialPilePublication
{
    internal enum FrameState
    {
        Prepared,
        DestinationInserted,
        Restored,
        ExternallyTakenOver,
        Closed
    }

    internal sealed class Frame
    {
        internal required CelestialFormPower.EntryCombat Entry;
        internal required CardPile Source;
        internal required List<CardModel> Storage;
        internal required CardModel Card;
        internal required int Index;
        internal Frame? Parent;
        internal FrameState State = FrameState.Prepared;
        internal FrameState Terminal = FrameState.Prepared;
        internal bool Restored;
        internal bool SourceMutated;
        internal bool Forced;
        internal readonly List<Dirty> Contents = new();
        internal readonly List<object> CountTargets = new();
        internal readonly HashSet<object> Bound = new(ReferenceEqualityComparer.Instance);
        internal readonly HashSet<object> Fresh = new(ReferenceEqualityComparer.Instance);

        internal void Mark(object target, MethodInfo method)
        {
            if (IsCountMethod(method))
            {
                if (!CountTargets.Any(existing => ReferenceEquals(existing, target))) CountTargets.Add(target);
            }
            else if (!Contents.Any(entry => ReferenceEquals(entry.Target, target)
                && CelestialResourceSites.Same(entry.Method, method)))
            {
                Contents.Add(new Dirty { Target = target, Method = method, Event = ContentsChanged });
            }
            if (!Bound.Contains(target)) Fresh.Add(target);
        }

        internal void RegisterCount(object target)
        {
            if (!CountTargets.Any(existing => ReferenceEquals(existing, target))) CountTargets.Add(target);
            if (!Bound.Contains(target)) Fresh.Add(target);
        }

        internal void Snapshot()
        {
            foreach (FieldInfo pileEvent in new[] { ContentsChanged, AddFinished, RemoveFinished })
            {
                if (pileEvent.GetValue(Source) is not Action callbacks) continue;
                foreach (Action callback in callbacks.GetInvocationList())
                    if (callback.Target != null && KnownConsumer(callback.Method)) Bound.Add(callback.Target);
            }
        }

        internal void Absorb(Frame child)
        {
            foreach (Dirty entry in child.Contents)
                if (!Contents.Any(existing => ReferenceEquals(existing.Target, entry.Target)
                    && CelestialResourceSites.Same(existing.Method, entry.Method)))
                    Contents.Add(entry);
            foreach (object target in child.CountTargets)
                if (!CountTargets.Any(existing => ReferenceEquals(existing, target))) CountTargets.Add(target);
            foreach (object target in child.Fresh) Fresh.Add(target);
            SourceMutated |= child.SourceMutated;
            Forced |= NeedsPublish(child);
        }
    }

    internal sealed class Dirty
    {
        internal required object Target;
        internal required MethodInfo Method;
        internal required FieldInfo Event;
    }

    /// <summary>
    /// One terminal count publication. It names only the receiver and its source, and is consumed by the
    /// single Math.Min/Math.Max call that receiver makes. A frame appearing during publication does not
    /// invalidate it: the value adopted is the count the host itself just read.
    /// </summary>
    private sealed class CountToken
    {
        internal required object Target;
        internal required CardPile Source;
    }

    internal sealed class OwnToken
    {
        internal required CardPile Pile;
        internal required CardModel Card;
        internal required bool Removal;
        private bool _consumed;

        internal bool TryConsume(CardPile pile, CardModel card, bool removal)
        {
            if (_consumed || Removal != removal
                || !ReferenceEquals(Pile, pile) || !ReferenceEquals(Card, card))
                return false;
            _consumed = true;
            return true;
        }
    }

    [ThreadStatic] private static Frame? _top;
    [ThreadStatic] private static CountToken? _countToken;
    [ThreadStatic] private static OwnToken? _own;

    private static readonly FieldInfo ContentsChanged = Event("ContentsChanged");
    private static readonly FieldInfo AddFinished = Event("CardAddFinished");
    private static readonly FieldInfo RemoveFinished = Event("CardRemoveFinished");

    private static readonly Type CountPile = CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile");
    private static readonly Type GridPile = CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Screens.NCardPileScreen");
    private static readonly Type SelectionPile = CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen");

    private static readonly FieldInfo CountPileField = CelestialResourceSites.Field(CountPile, "_pile");
    private static readonly PropertyInfo GridPileProperty = GridPile.GetProperty("Pile", BindingFlags.Instance | BindingFlags.Public)
        ?? throw new MissingMemberException(GridPile.FullName, "Pile");
    private static readonly FieldInfo SelectionPileField = CelestialResourceSites.Field(SelectionPile, "_pile");
    private static readonly FieldInfo CurrentCountField = CelestialResourceSites.Field(CountPile, "_currentCount");
    // A selection screen owns exactly one completion source for its whole lifetime: the host cancels it
    // in _ExitTree and _EnterTree only swaps the cancellation token, so a re-subscribed screen keeps a
    // finished task. Publishing such a screen again would call the real SetResult a second time.
    private static readonly FieldInfo SelectionSubscribedField = CelestialResourceSites.Field(SelectionPile, "_isSubscribedToPile");
    private static readonly FieldInfo SelectionCompletionField = CelestialResourceSites.FieldInHierarchy(SelectionPile, "_completionSource");
    private static readonly PropertyInfo CompletionTaskProperty =
        SelectionCompletionField.FieldType.GetProperty("Task", BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(SelectionCompletionField.FieldType.FullName, "Task");

    internal static readonly MethodInfo BaseAddCard =
        CelestialResourceSites.MethodInHierarchy(CountPile, "AddCard", Type.EmptyTypes);
    internal static readonly MethodInfo BaseRemoveCard =
        CelestialResourceSites.MethodInHierarchy(CountPile, "RemoveCard", Type.EmptyTypes);

    internal static void EnsureSupported()
    {
        _ = ContentsChanged; _ = AddFinished; _ = RemoveFinished;
        _ = CountPile; _ = GridPile; _ = SelectionPile;
        _ = CountPileField; _ = GridPileProperty; _ = SelectionPileField; _ = CurrentCountField;
        _ = SelectionSubscribedField; _ = SelectionCompletionField; _ = CompletionTaskProperty;
        _ = BaseAddCard; _ = BaseRemoveCard;
    }

    private static FieldInfo Event(string name)
    {
        FieldInfo field = typeof(CardPile).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(CardPile).FullName, name);
        if (field.FieldType != typeof(Action))
            throw new InvalidOperationException($"Unexpected Celestial pile event type: {name}.");
        return field;
    }

    private static bool IsCountMethod(MethodInfo method)
    {
        Type? declaring = method.DeclaringType;
        if (declaring == null || !CountPile.IsAssignableFrom(declaring)) return false;
        if (method.GetParameters().Length != 0) return false;
        return method.Name == "RemoveCard" || method.Name == "AddCard";
    }

    private static bool KnownConsumer(MethodInfo method)
    {
        if (IsCountMethod(method)) return true;
        Type? declaring = method.DeclaringType;
        if (declaring == null) return false;
        if (GridPile.IsAssignableFrom(declaring))
            return method.Name == "OnPileContentsChanged" && method.GetParameters().Length == 0;
        if (SelectionPile.IsAssignableFrom(declaring))
            return method.Name == "UpdatePileContents" && method.GetParameters().Length == 0;
        return false;
    }

    private static CardPile? SourceOf(object? receiver)
    {
        if (receiver == null) return null;
        Type type = receiver.GetType();
        if (CountPile.IsAssignableFrom(type)) return CountPileField.GetValue(receiver) as CardPile;
        if (GridPile.IsAssignableFrom(type)) return GridPileProperty.GetValue(receiver) as CardPile;
        if (SelectionPile.IsAssignableFrom(type)) return SelectionPileField.GetValue(receiver) as CardPile;
        return null;
    }

    private static Frame? FrameFor(CardPile pile)
    {
        for (Frame? frame = _top; frame != null; frame = frame.Parent)
            if (ReferenceEquals(frame.Source, pile)) return frame;
        return null;
    }

    private static Frame? FrameOf(CardModel card)
    {
        for (Frame? frame = _top; frame != null; frame = frame.Parent)
            if (ReferenceEquals(frame.Card, card)) return frame;
        return null;
    }

    private static void MarkSourceMutated(CardPile pile)
    {
        for (Frame? frame = _top; frame != null; frame = frame.Parent)
            if (ReferenceEquals(frame.Source, pile)) frame.SourceMutated = true;
    }

    internal static Frame Begin(CelestialFormPower.EntryCombat entry, CardPile source,
        List<CardModel> storage, CardModel card, int index)
    {
        var frame = new Frame { Entry = entry, Source = source, Storage = storage, Card = card, Index = index };
        frame.Snapshot();
        return frame;
    }

    /// <summary>
    /// Each synchronous wrapper activates the barrier around its own host call and deactivates it in
    /// its own finally. Between the two wrappers the frame lives only in the grant scope, so no
    /// thread-local barrier spans further host statements, an await or a frame boundary.
    /// </summary>
    internal static void Activate(Frame frame)
    {
        frame.Parent = _top;
        _top = frame;
    }

    internal static void Deactivate(Frame frame)
    {
        if (ReferenceEquals(_top, frame)) _top = frame.Parent;
        else Unlink(frame);
    }

    internal static OwnToken? EnterOwn(CardPile pile, CardModel card, bool removal)
    {
        OwnToken? previous = _own;
        _own = new OwnToken { Pile = pile, Card = card, Removal = removal };
        return previous;
    }

    internal static void ExitOwn(OwnToken? previous) => _own = previous;

    /// <summary>
    /// Prefix on the five concrete source UI consumers. Returns false only for the exact receiver whose
    /// pile is an unresolved source frame. There is no bypass for an in-flight publication call: while a
    /// frame for that source exists, every one of these methods is withheld, including one started by a
    /// continuation of an earlier publication.
    /// </summary>
    internal static bool Intercept(object? receiver, MethodBase? method)
    {
        if (receiver == null || method is not MethodInfo info) return true;
        CardPile? pile = SourceOf(receiver);
        if (pile == null) return true;
        Frame? frame = FrameFor(pile);
        if (frame == null) return true;
        frame.Mark(receiver, info);
        return false;
    }

    /// <summary>
    /// Terminal count publication. The host method keeps its own cache store, label, pivot and tween
    /// flow; only the value of this one Math.Min/Math.Max call adopts the pile count it just read, and
    /// only for the one receiver the token names. Ordinary calls keep the native rule.
    /// </summary>
    internal static int CountAdd(int candidate, int count, object receiver) =>
        AdoptCount(count, receiver) ?? Math.Min(candidate, count);

    internal static int CountRemove(int candidate, int count, object receiver) =>
        AdoptCount(count, receiver) ?? Math.Max(candidate, count);

    private static int? AdoptCount(int count, object receiver)
    {
        CountToken? token = _countToken;
        if (token == null) return null;
        if (!ReferenceEquals(token.Target, receiver)) return null;
        if (!ReferenceEquals(SourceOf(receiver), token.Source)) return null;
        // Consumed exactly once: no ambient forced value survives into the label/tween callbacks.
        _countToken = null;
        return count;
    }

    /// <summary>
    /// The selection screen's one extra source read during initialization. Only a receiver already
    /// bound to an unresolved source frame uses the frame's player; every other call keeps the
    /// native Cards.First().Owner expression, including its failure on an empty pile.
    /// </summary>
    internal static Player PileOwnerForInit(CardPile pile)
    {
        Frame? frame = FrameFor(pile);
        if (frame != null) return frame.Entry.Player;
        return pile.Cards.First().Owner;
    }

    internal static void AfterCountInitialize(object? receiver)
    {
        if (receiver == null) return;
        CardPile? pile = SourceOf(receiver);
        if (pile == null) return;
        FrameFor(pile)?.RegisterCount(receiver);
    }

    // Physical list mutations of the host. The recorder runs after the real Insert/Add/Remove and
    // before the tracker, CardAdded and ContentsChanged notifications of the same host method.
    internal static void StorageInsert(List<CardModel> storage, int index, CardModel card, CardPile pile)
    {
        storage.Insert(index, card);
        Inserted(pile, card);
    }

    internal static void StorageAdd(List<CardModel> storage, CardModel card, CardPile pile)
    {
        storage.Add(card);
        Inserted(pile, card);
    }

    internal static bool StorageRemove(List<CardModel> storage, CardModel card, CardPile pile)
    {
        if (!storage.Remove(card)) return false;
        Removed(pile, card);
        return true;
    }

    private static void Inserted(CardPile pile, CardModel card)
    {
        OwnToken? own = _own;
        if (own != null && own.TryConsume(pile, card, removal: false))
        {
            Frame? destination = FrameOf(card);
            if (destination != null && destination.State == FrameState.Prepared)
                destination.State = FrameState.DestinationInserted;
            return;
        }
        MarkSourceMutated(pile);
        Frame? taken = FrameOf(card);
        if (taken != null) taken.State = FrameState.ExternallyTakenOver;
    }

    private static void Removed(CardPile pile, CardModel card)
    {
        OwnToken? own = _own;
        if (own != null && own.TryConsume(pile, card, removal: true)) return;
        MarkSourceMutated(pile);
        Frame? taken = FrameOf(card);
        if (taken != null) taken.State = FrameState.ExternallyTakenOver;
    }

    /// <summary>
    /// Failure path of the granted move. The card is put back only while it is still Prepared, still
    /// owned by the captured player, still absent from every pile and the source storage is still the
    /// same list. Any independent mutation of it or of the source stays exactly as the business left it.
    /// </summary>
    internal static void Abort(Frame? frame, Exception? original)
    {
        if (frame == null || frame.State == FrameState.Closed) return;
        FrameState terminal = frame.State;
        if (terminal == FrameState.Prepared)
        {
            frame.Restored = TryRestore(frame);
            terminal = frame.Restored ? FrameState.Restored : FrameState.Prepared;
        }
        Close(frame, terminal, original);
    }

    internal static void Close(Frame frame, FrameState terminal, Exception? original)
    {
        if (frame.State == FrameState.Closed) return;
        frame.Terminal = terminal;
        frame.State = FrameState.Closed;
        Deactivate(frame);
        Frame? ancestor = FrameFor(frame.Source);
        if (ancestor != null) { ancestor.Absorb(frame); return; }
        if (NeedsPublish(frame)) Publish(frame, original);
    }

    private static void Unlink(Frame frame)
    {
        for (Frame? parent = _top; parent != null; parent = parent.Parent)
            if (ReferenceEquals(parent.Parent, frame)) { parent.Parent = frame.Parent; return; }
    }

    /// <summary>
    /// A publication happens only when this frame actually withheld a real host UI publication, or when
    /// a receiver was newly bound during the segment. A silent source mutation dispatches no UI event,
    /// so it never synthesizes one here; and a bare parent rollback with no independent change and no
    /// new binding leaves the previously committed view untouched.
    /// </summary>
    private static bool NeedsPublish(Frame frame)
    {
        bool withheld = frame.Contents.Count > 0 || frame.CountTargets.Count > 0 || frame.Fresh.Count > 0;
        if (!withheld) return false;
        if (frame.Forced || frame.Fresh.Count > 0 || frame.SourceMutated) return true;
        return frame.Terminal != FrameState.Restored;
    }

    private static bool TryRestore(Frame frame)
    {
        // The removal never took effect, so the source view is already correct.
        if (frame.Storage.Contains(frame.Card)) return true;
        if (!ReferenceEquals(frame.Source.Cards, frame.Storage)) return false;
        if (frame.Card.HasBeenRemovedFromState) return false;
        if (!ReferenceEquals(frame.Card.Owner, frame.Entry.Player)) return false;
        if (frame.Card.Pile != null) return false;
        if (frame.Entry.PlayerState.AllPiles.Any(pile => pile.Cards.Contains(frame.Card))) return false;
        frame.Storage.Insert(Math.Min(frame.Index, frame.Storage.Count), frame.Card);
        if (ReferenceEquals(frame.Entry.Player.PlayerCombatState, frame.Entry.PlayerState)
            && ReferenceEquals(CombatManager.Instance.DebugOnlyGetState(), frame.Entry.Combat)
            && CombatManager.Instance.IsInProgress)
            CombatManager.Instance.StateTracker.Subscribe(frame.Card);
        return true;
    }

    private static void Publish(Frame frame, Exception? original)
    {
        try
        {
            // §4.4: an entry that left its combat/owner retires this frame's publication. The permitted
            // old-source restore already ran; nothing more is published into the old or a new combat.
            if (!EntryCurrent(frame)) return;
            foreach (Dirty entry in frame.Contents)
            {
                if (!EntryCurrent(frame)) return;
                Action? callback = Find(frame.Source, entry.Event, entry.Target, entry.Method);
                if (callback != null) callback();
            }
            PublishCounts(frame);
        }
        catch (Exception error)
        {
            // The granted move is already committed; an earlier business exception keeps its identity.
            if (original == null) throw;
            original.Data["Celestial UI publication failure"] = error;
        }
    }

    private static void PublishCounts(Frame frame)
    {
        int count = frame.Source.Cards.Count;
        foreach (object target in frame.CountTargets)
        {
            if (!EntryCurrent(frame)) return;
            if (!ReferenceEquals(SourceOf(target), frame.Source)) continue;
            if (CurrentCountField.GetValue(target) is not int cached || cached == count) continue;
            bool additive = cached < count;
            Action? callback = FindCount(frame.Source, target, additive)
                ?? FindCount(frame.Source, target, !additive);
            if (callback == null) continue;
            CountToken? previous = _countToken;
            _countToken = new CountToken { Target = target, Source = frame.Source };
            try { callback(); }
            finally { _countToken = previous; }
        }
    }

    private static bool EntryCurrent(Frame frame)
    {
        try { frame.Entry.RequireCurrent(); return true; }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>
    /// A consumer is published only while it still belongs to this exact source. A selection screen that
    /// dropped its subscription, or whose single completion source is already completed or cancelled, is
    /// retired: the host cancels that source in _ExitTree and never rebuilds it, so a re-subscribed screen
    /// must not reach the real SetResult a second time.
    /// </summary>
    private static bool ConsumerLive(object target)
    {
        if (!SelectionPile.IsInstanceOfType(target)) return true;
        if (SelectionSubscribedField.GetValue(target) is not bool subscribed || !subscribed) return false;
        if (SelectionCompletionField.GetValue(target) is not object completion) return false;
        return CompletionTaskProperty.GetValue(completion) is Task task && !task.IsCompleted;
    }

    private static Action? Find(CardPile pile, FieldInfo pileEvent, object target, MethodInfo method)
    {
        if (!ReferenceEquals(SourceOf(target), pile)) return null;
        if (!ConsumerLive(target)) return null;
        if (pileEvent.GetValue(pile) is not Action callbacks) return null;
        foreach (Action callback in callbacks.GetInvocationList())
            if (ReferenceEquals(callback.Target, target) && CelestialResourceSites.Same(callback.Method, method)) return callback;
        return null;
    }

    private static Action? FindCount(CardPile pile, object target, bool additive)
    {
        if (!ReferenceEquals(SourceOf(target), pile)) return null;
        if ((additive ? AddFinished : RemoveFinished).GetValue(pile) is not Action callbacks) return null;
        foreach (Action callback in callbacks.GetInvocationList())
            if (ReferenceEquals(callback.Target, target) && IsCountMethod(callback.Method)) return callback;
        return null;
    }
}

/// <summary>
/// Adapts only the host command, hook and pile storage call sites reached by these resources. A
/// changed, missing or duplicated host call site fails the normal all-or-nothing patch installation.
/// No host method body, energy modification, draw ordering, or exception is replaced.
/// </summary>
internal static class CelestialResourceSites
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    internal static MethodInfo Method(Type type, string name, params Type[] arguments)
        => type.GetMethod(name, Flags, null, arguments, null)
            ?? throw new MissingMethodException(type.FullName, name);

    internal static MethodInfo MethodInHierarchy(Type type, string name, params Type[] arguments)
    {
        for (Type? current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            MethodInfo? found = current.GetMethod(name, Flags, null, arguments, null);
            if (found != null) return found;
        }
        throw new MissingMethodException(type.FullName, name);
    }

    internal static FieldInfo Field(Type type, string name)
        => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(type.FullName, name);

    internal static FieldInfo FieldInHierarchy(Type type, string name)
    {
        for (Type? current = type; current != null && current != typeof(object); current = current.BaseType)
        {
            FieldInfo? found = current.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (found != null) return found;
        }
        throw new MissingFieldException(type.FullName, name);
    }

    internal static Type NodeType(string fullName)
    {
        Type? found = typeof(CardPile).Assembly.GetType(fullName, throwOnError: false);
        if (found != null) return found;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            try { found = assembly.GetType(fullName, throwOnError: false); }
            catch (Exception) { found = null; }
            if (found != null) return found;
        }
        throw new TypeLoadException($"Host type not found for the Celestial UI barrier: {fullName}.");
    }

    internal static MethodInfo ListMethod(string name, params Type[] arguments)
        => typeof(List<CardModel>).GetMethod(name, Flags, null, arguments, null)
            ?? throw new MissingMethodException(typeof(List<CardModel>).FullName, name);

    /// <summary>
    /// Exact host call-site identity: same declaring type, name, generic instantiation and parameter
    /// types. Reflection may hand back different MethodInfo instances for one method, so the call sites
    /// below compare shape instead of instance identity.
    /// </summary>
    internal static bool Same(MethodInfo? actual, MethodInfo expected)
    {
        if (actual == null) return false;
        if (actual.Name != expected.Name || actual.DeclaringType != expected.DeclaringType) return false;
        if (actual.IsGenericMethod != expected.IsGenericMethod) return false;
        if (actual.IsGenericMethod && !actual.GetGenericArguments().SequenceEqual(expected.GetGenericArguments())) return false;
        return actual.GetParameters().Select(parameter => parameter.ParameterType)
            .SequenceEqual(expected.GetParameters().Select(parameter => parameter.ParameterType));
    }

    private static bool IsFirstCardModel(MethodInfo method)
    {
        if (method.Name != nameof(Enumerable.First) || method.DeclaringType != typeof(Enumerable)) return false;
        if (!method.IsGenericMethod || method.GetParameters().Length != 1) return false;
        Type[] arguments = method.GetGenericArguments();
        return arguments.Length == 1 && arguments[0] == typeof(CardModel);
    }

    internal static MethodBase MoveNext(MethodInfo method)
    {
        Type state = method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType
            ?? throw new InvalidOperationException($"{method.DeclaringType?.FullName}.{method.Name} is not async.");
        if (state.DeclaringType != method.DeclaringType || !typeof(IAsyncStateMachine).IsAssignableFrom(state))
            throw new InvalidOperationException($"Unexpected state machine for {method.Name}.");
        return Method(state, "MoveNext");
    }

    internal static IEnumerable<CodeInstruction> GuardAwaits(IEnumerable<CodeInstruction> instructions, int expected)
    {
        var code = instructions as List<CodeInstruction> ?? new List<CodeInstruction>(instructions);
        MethodInfo plain = Method(typeof(CelestialResourceTransaction), nameof(CelestialResourceTransaction.GetResult), typeof(TaskAwaiter).MakeByRefType());
        MethodInfo generic = typeof(CelestialResourceTransaction).GetMethods(Flags)
            .Single(m => m.Name == nameof(CelestialResourceTransaction.GetResult) && m.IsGenericMethodDefinition);
        int count = 0;
        foreach (CodeInstruction instruction in code)
        {
            if (instruction.opcode != OpCodes.Call && instruction.opcode != OpCodes.Callvirt) continue;
            if (instruction.operand is not MethodInfo original || original.Name != nameof(TaskAwaiter.GetResult)
                || original.GetParameters().Length != 0) continue;
            Type? declaring = original.DeclaringType;
            MethodInfo adapter;
            if (declaring == typeof(TaskAwaiter)) adapter = plain;
            else if (declaring != null && declaring.IsGenericType
                && declaring.GetGenericTypeDefinition() == typeof(TaskAwaiter<>))
                adapter = generic.MakeGenericMethod(declaring.GetGenericArguments());
            else throw new InvalidOperationException($"Unsupported awaiter in Celestial host boundary: {original}.");
            instruction.opcode = OpCodes.Call;
            instruction.operand = adapter;
            count++;
        }
        if (count != expected)
            throw new InvalidOperationException($"Expected {expected} Celestial host await sites, found {count}.");
        return code;
    }

    internal static IEnumerable<CodeInstruction> ReplaceCallback(IEnumerable<CodeInstruction> instructions,
        string name, Type[] parameters)
    {
        MethodInfo original = Method(typeof(AbstractModel), name, parameters);
        Type[] adapterParameters = new[] { typeof(AbstractModel) }.Concat(parameters).ToArray();
        return ReplaceCall(instructions, original, name, adapterParameters);
    }

    internal static IEnumerable<CodeInstruction> ReplaceCall(IEnumerable<CodeInstruction> instructions,
        MethodInfo original, string replacement, Type[] adapterParameters)
    {
        var code = instructions as List<CodeInstruction> ?? new List<CodeInstruction>(instructions);
        MethodInfo adapter = Method(typeof(CelestialResourceTransaction), replacement, adapterParameters);
        if (original.ReturnType != adapter.ReturnType)
            throw new InvalidOperationException($"Celestial adapter return type changed: {original}.");
        int count = 0;
        foreach (CodeInstruction instruction in code)
        {
            if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt)
                && Same(instruction.operand as MethodInfo, original))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = adapter;
                count++;
            }
        }
        if (count == 0 && !original.IsStatic && original.ReturnType == typeof(void)
            && original.GetParameters().Length == 0 && code.Count > 0)
        {
            int foreignIndex = -1;
            MethodInfo? foreignTarget = null;
            int foreignCount = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Call && code[i].opcode != OpCodes.Callvirt) continue;
                if (code[i].operand is not MethodInfo candidate || !candidate.IsStatic) continue;
                if (candidate.Name != original.Name || candidate.ReturnType != typeof(void)) continue;
                ParameterInfo[] ps = candidate.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != original.DeclaringType) continue;
                foreignIndex = i;
                foreignTarget = candidate;
                foreignCount++;
            }
            if (foreignCount == 1 && foreignTarget != null)
            {
                ParameterInfo[] ps = foreignTarget.GetParameters();
                int slot = CelestialResourceTransaction.RegisterForeignVoid2(foreignTarget, ps[0].ParameterType, ps[1].ParameterType);
                MethodInfo invoker = typeof(CelestialResourceTransaction).GetMethods(Flags)
                    .Single(m => m.Name == nameof(CelestialResourceTransaction.InvokeForeignVoid) && m.IsGenericMethodDefinition)
                    .MakeGenericMethod(ps[0].ParameterType, ps[1].ParameterType);
                CodeInstruction loadSlot = new(OpCodes.Ldc_I4, slot);
                loadSlot.labels.AddRange(code[foreignIndex].labels);
                loadSlot.blocks.AddRange(code[foreignIndex].blocks);
                code[foreignIndex].labels.Clear();
                code[foreignIndex].blocks.Clear();
                code[foreignIndex].opcode = OpCodes.Call;
                code[foreignIndex].operand = invoker;
                code.Insert(foreignIndex, loadSlot);
                return code;
            }
        }
        if (count != 1) throw new InvalidOperationException($"Expected one Celestial {original} site, found {count}.");
        return code;
    }

    /// <summary>
    /// Replaces one backing-list call with an adapter that also receives the pile instance. The
    /// receiver push is inserted before the call and inherits its labels, so no branch target changes
    /// meaning and the adapter runs at the exact host boundary.
    /// </summary>
    internal static IEnumerable<CodeInstruction> ReplaceStorageCall(IEnumerable<CodeInstruction> instructions,
        MethodInfo original, string replacement, Type[] adapterParameters, int expected)
    {
        var code = instructions as List<CodeInstruction> ?? new List<CodeInstruction>(instructions);
        MethodInfo adapter = Method(typeof(CelestialPilePublication), replacement, adapterParameters);
        if (original.ReturnType != adapter.ReturnType)
            throw new InvalidOperationException($"Celestial storage adapter return type changed: {original}.");
        var sites = new List<int>();
        for (int index = 0; index < code.Count; index++)
            if ((code[index].opcode == OpCodes.Call || code[index].opcode == OpCodes.Callvirt)
                && Same(code[index].operand as MethodInfo, original))
                sites.Add(index);
        if (sites.Count != expected)
            throw new InvalidOperationException($"Expected {expected} Celestial storage {original} sites, found {sites.Count}.");
        foreach (int site in Enumerable.Reverse(sites))
        {
            var loadSelf = new CodeInstruction(OpCodes.Ldarg_0);
            loadSelf.labels.AddRange(code[site].labels);
            loadSelf.blocks.AddRange(code[site].blocks);
            code[site].labels.Clear();
            code[site].blocks.Clear();
            code.Insert(site, loadSelf);
            code[site + 1].opcode = OpCodes.Call;
            code[site + 1].operand = adapter;
        }
        return code;
    }

    /// <summary>
    /// Replaces the selection screen's <c>_pile.Cards.First().Owner</c> initialization read with the
    /// exact owner of the pile when a frame is unresolved, and with the unmodified host expression
    /// otherwise. Only that one owner value is adapted; the grid keeps its empty-list initialization.
    /// </summary>
    internal static IEnumerable<CodeInstruction> ReplaceSelectionOwnerRead(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions as List<CodeInstruction> ?? new List<CodeInstruction>(instructions);
        if (code.Any(instruction => instruction.blocks.Count != 0))
            throw new InvalidOperationException("Unexpected exception block in the Celestial selection initialization.");
        FieldInfo pileField = Field(NodeType("MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen"), "_pile");
        MethodInfo getCards = typeof(CardPile).GetProperty(nameof(CardPile.Cards))?.GetMethod
            ?? throw new MissingMethodException(typeof(CardPile).FullName, "get_Cards");
        MethodInfo getOwner = typeof(CardModel).GetProperty(nameof(CardModel.Owner))?.GetMethod
            ?? throw new MissingMethodException(typeof(CardModel).FullName, "get_Owner");
        MethodInfo adapter = Method(typeof(CelestialPilePublication), nameof(CelestialPilePublication.PileOwnerForInit), typeof(CardPile));
        var sites = new List<int>();
        for (int index = 0; index < code.Count; index++)
            if (code[index].opcode == OpCodes.Call && code[index].operand is MethodInfo call && IsFirstCardModel(call))
                sites.Add(index);
        if (sites.Count != 1)
            throw new InvalidOperationException($"Expected one Celestial selection owner read, found {sites.Count}.");
        int at = sites[0];
        if (at < 3 || at + 1 >= code.Count
            || code[at - 3].opcode != OpCodes.Ldarg_0
            || code[at - 2].opcode != OpCodes.Ldfld
            || !Equals(code[at - 2].operand, pileField)
            || !Same(code[at - 1].operand as MethodInfo, getCards)
            || !Same(code[at + 1].operand as MethodInfo, getOwner))
            throw new InvalidOperationException("Celestial selection owner read changed shape.");
        var loadSelf = new CodeInstruction(OpCodes.Ldarg_0);
        loadSelf.labels.AddRange(code[at - 3].labels);
        loadSelf.blocks.AddRange(code[at - 3].blocks);
        code.RemoveRange(at - 3, 5);
        code.InsertRange(at - 3, new CodeInstruction[] {
            loadSelf,
            new CodeInstruction(OpCodes.Ldfld, pileField),
            new CodeInstruction(OpCodes.Call, adapter)
        });
        return code;
    }
}

[HarmonyPatch]
internal static class CelestialPileConsumerBarrierPatch
{
    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        CelestialResourceTransaction.EnsurePileConsumersSupported();
        // If a host release stops declaring one override, two of these resolve to the same base method.
        // Dedupe by method identity so Harmony patches each target once.
        var candidates = new List<MethodBase>
        {
            CelestialResourceSites.Method(CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile"), "RemoveCard", Type.EmptyTypes),
            CelestialResourceSites.Method(CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile"), "AddCard", Type.EmptyTypes),
            CelestialResourceSites.Method(CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Combat.NExhaustPileButton"), "AddCard", Type.EmptyTypes),
            CelestialResourceSites.Method(CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Screens.NCardPileScreen"), "OnPileContentsChanged", Type.EmptyTypes),
            CelestialResourceSites.Method(CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen"), "UpdatePileContents", Type.EmptyTypes)
        };
        var unique = new List<MethodBase>(candidates.Count);
        foreach (MethodBase candidate in candidates)
        {
            if (candidate is not MethodInfo method) continue;
            if (unique.Any(existing => existing is MethodInfo other && CelestialResourceSites.Same(method, other))) continue;
            unique.Add(candidate);
        }
        return unique;
    }

    [HarmonyPrefix]
    private static bool Prefix(object __instance, MethodBase __originalMethod)
        => CelestialPilePublication.Intercept(__instance, __originalMethod);
}

[HarmonyPatch]
internal static class CelestialCountRefreshPatch
{
    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        CelestialResourceTransaction.EnsurePileConsumersSupported();
        yield return CelestialPilePublication.BaseRemoveCard;
        yield return CelestialPilePublication.BaseAddCard;
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var code = instructions as List<CodeInstruction> ?? new List<CodeInstruction>(instructions);
        if (code.Any(instruction => instruction.blocks.Count != 0))
            throw new InvalidOperationException($"Unexpected exception block in Celestial consumer {__originalMethod}.");
        bool additive = __originalMethod.Name == "AddCard";
        MethodInfo original = CelestialResourceSites.Method(typeof(Math), additive ? nameof(Math.Min) : nameof(Math.Max), typeof(int), typeof(int));
        MethodInfo adapter = CelestialResourceSites.Method(typeof(CelestialPilePublication),
            additive ? nameof(CelestialPilePublication.CountAdd) : nameof(CelestialPilePublication.CountRemove),
            typeof(int), typeof(int), typeof(object));
        var sites = new List<int>();
        for (int index = 0; index < code.Count; index++)
            if (code[index].opcode == OpCodes.Call && CelestialResourceSites.Same(code[index].operand as MethodInfo, original))
                sites.Add(index);
        if (sites.Count != 1)
            throw new InvalidOperationException($"Expected one Celestial count site in {__originalMethod}, found {sites.Count}.");
        int at = sites[0];
        var loadSelf = new CodeInstruction(OpCodes.Ldarg_0);
        loadSelf.labels.AddRange(code[at].labels);
        loadSelf.blocks.AddRange(code[at].blocks);
        code[at].labels.Clear();
        code[at].blocks.Clear();
        code.Insert(at, loadSelf);
        code[at + 1].opcode = OpCodes.Call;
        code[at + 1].operand = adapter;
        return code;
    }
}

[HarmonyPatch]
internal static class CelestialPileConsumerInitPatch
{
    [HarmonyTargetMethod]
    private static MethodBase TargetMethod()
    {
        CelestialResourceTransaction.EnsurePileConsumersSupported();
        return CelestialResourceSites.MethodInHierarchy(
            CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile"),
            "Initialize", typeof(Player));
    }

    [HarmonyPostfix]
    private static void Postfix(object __instance) => CelestialPilePublication.AfterCountInitialize(__instance);
}

[HarmonyPatch]
internal static class CelestialSelectionOwnerInitPatch
{
    [HarmonyTargetMethod]
    private static MethodBase TargetMethod()
    {
        CelestialResourceTransaction.EnsurePileConsumersSupported();
        return CelestialResourceSites.MethodInHierarchy(
            CelestialResourceSites.NodeType("MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen"),
            "ConnectSignalsAndInitGrid", Type.EmptyTypes);
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        => CelestialResourceSites.ReplaceSelectionOwnerRead(instructions);
}

[HarmonyPatch(typeof(CardPile), nameof(CardPile.AddInternal))]
internal static class CelestialPileInsertCommitPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        CelestialResourceTransaction.EnsurePileConsumersSupported();
        IEnumerable<CodeInstruction> code = CelestialResourceSites.ReplaceStorageCall(instructions,
            CelestialResourceSites.ListMethod("Insert", typeof(int), typeof(CardModel)),
            nameof(CelestialPilePublication.StorageInsert),
            new[] { typeof(List<CardModel>), typeof(int), typeof(CardModel), typeof(CardPile) }, 1);
        return CelestialResourceSites.ReplaceStorageCall(code,
            CelestialResourceSites.ListMethod("Add", typeof(CardModel)),
            nameof(CelestialPilePublication.StorageAdd),
            new[] { typeof(List<CardModel>), typeof(CardModel), typeof(CardPile) }, 1);
    }
}

[HarmonyPatch(typeof(CardPile), nameof(CardPile.RemoveInternal))]
internal static class CelestialPileRemoveCommitPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        CelestialResourceTransaction.EnsurePileConsumersSupported();
        return CelestialResourceSites.ReplaceStorageCall(instructions,
            CelestialResourceSites.ListMethod("Remove", typeof(CardModel)),
            nameof(CelestialPilePublication.StorageRemove),
            new[] { typeof(List<CardModel>), typeof(CardModel), typeof(CardPile) }, 1);
    }
}

[HarmonyPatch]
internal static class CelestialEnergyContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(PlayerCmd), nameof(PlayerCmd.GainEnergy), typeof(decimal), typeof(Player)));
    [HarmonyTranspiler] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCall(code,
            CelestialResourceSites.Method(typeof(PlayerCombatState), nameof(PlayerCombatState.GainEnergy), typeof(decimal)),
            nameof(CelestialResourceTransaction.CommitEnergy), new[] { typeof(PlayerCombatState), typeof(decimal) }), 1);
}

[HarmonyPatch]
internal static class CelestialDrawContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(CardPileCmd), "DrawInternal", typeof(PlayerChoiceContext), typeof(decimal), typeof(Player), typeof(bool)));
    // Harmony treats -1 as unset (defaults to Normal=400); -2 sorts strictly after Priority.Last (0)
    // so Spire1's continuation transpilers always run first regardless of mod load order.
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCall(code,
            CelestialResourceSites.Method(typeof(CardModel), nameof(CardModel.InvokeDrawn)),
            nameof(CelestialResourceTransaction.InvokeDrawn), new[] { typeof(CardModel) }), 4);
}

[HarmonyPatch]
internal static class CelestialShuffleIfNecessaryContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(CardPileCmd), nameof(CardPileCmd.ShuffleIfNecessary), typeof(PlayerChoiceContext), typeof(Player)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(code, 2);
}

[HarmonyPatch]
internal static class CelestialShuffleContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(CardPileCmd), nameof(CardPileCmd.Shuffle), typeof(PlayerChoiceContext), typeof(Player)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(code, 5);
}

[HarmonyPatch]
internal static class CelestialAddContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(CardPileCmd), nameof(CardPileCmd.Add), typeof(IEnumerable<CardModel>), typeof(CardPile), typeof(CardPilePosition), typeof(AbstractModel), typeof(bool), typeof(bool)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCall(
            CelestialResourceSites.ReplaceCall(code,
                CelestialResourceSites.Method(typeof(CardModel), nameof(CardModel.RemoveFromCurrentPile), typeof(bool)),
                nameof(CelestialResourceTransaction.RemoveFromCurrentPile), new[] { typeof(CardModel), typeof(bool) }),
            CelestialResourceSites.Method(typeof(CardPile), nameof(CardPile.AddInternal), typeof(CardModel), typeof(int), typeof(bool)),
            nameof(CelestialResourceTransaction.AddToPile), new[] { typeof(CardPile), typeof(CardModel), typeof(int), typeof(bool) }), 4);
}

[HarmonyPatch]
internal static class CelestialEnergyHookContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(Hook), nameof(Hook.AfterModifyingEnergyGain), typeof(MegaCrit.Sts2.Core.Combat.ICombatState), typeof(IEnumerable<AbstractModel>)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.AfterModifyingEnergyGain), Type.EmptyTypes), 1);
}

[HarmonyPatch]
internal static class CelestialPreventDrawHookContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(Hook), nameof(Hook.AfterPreventingDraw), typeof(MegaCrit.Sts2.Core.Combat.ICombatState), typeof(AbstractModel)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.AfterPreventingDraw), Type.EmptyTypes), 1);
}

[HarmonyPatch]
internal static class CelestialEnteredCombatHookContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(Hook), nameof(Hook.AfterCardEnteredCombat), typeof(MegaCrit.Sts2.Core.Combat.ICombatState), typeof(CardModel)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.AfterCardEnteredCombat), new[] { typeof(CardModel) }), 1);
}

[HarmonyPatch]
internal static class CelestialChangedPilesHookContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(Hook), nameof(Hook.AfterCardChangedPiles), typeof(MegaCrit.Sts2.Core.Runs.IRunState), typeof(MegaCrit.Sts2.Core.Combat.ICombatState), typeof(CardModel), typeof(PileType), typeof(AbstractModel)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
    {
        Type[] args = { typeof(CardModel), typeof(PileType), typeof(AbstractModel) };
        return CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCallback(
            CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.AfterCardChangedPiles), args),
            nameof(AbstractModel.AfterCardChangedPilesLate), args), 2);
    }
}

[HarmonyPatch]
internal static class CelestialDrawHookContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(Hook), nameof(Hook.AfterCardDrawn), typeof(MegaCrit.Sts2.Core.Combat.ICombatState), typeof(PlayerChoiceContext), typeof(CardModel), typeof(bool)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
    {
        Type[] args = { typeof(PlayerChoiceContext), typeof(CardModel), typeof(bool) };
        return CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCallback(
            CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.AfterCardDrawnEarly), args),
            nameof(AbstractModel.AfterCardDrawn), args), 2);
    }
}

[HarmonyPatch]
internal static class CelestialShuffleHookContinuationPatch
{
    [HarmonyTargetMethod] private static MethodBase TargetMethod() => CelestialResourceSites.MoveNext(
        CelestialResourceSites.Method(typeof(Hook), nameof(Hook.AfterShuffle), typeof(MegaCrit.Sts2.Core.Combat.ICombatState), typeof(PlayerChoiceContext), typeof(Player)));
    [HarmonyTranspiler, HarmonyPriority(-2)] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.GuardAwaits(CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.AfterShuffle), new[] { typeof(PlayerChoiceContext), typeof(Player) }), 1);
}

[HarmonyPatch(typeof(Hook), nameof(Hook.ModifyEnergyGain))]
internal static class CelestialEnergyModifierScopePatch
{
    [HarmonyTranspiler] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.ModifyEnergyGain), new[] { typeof(Player), typeof(decimal) });
}

[HarmonyPatch(typeof(Hook), nameof(Hook.ShouldDraw))]
internal static class CelestialShouldDrawScopePatch
{
    [HarmonyTranspiler] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.ShouldDraw), new[] { typeof(Player), typeof(bool) });
}

[HarmonyPatch(typeof(Hook), nameof(Hook.ModifyShuffleOrder))]
internal static class CelestialShuffleModifierScopePatch
{
    [HarmonyTranspiler] private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        => CelestialResourceSites.ReplaceCallback(code, nameof(AbstractModel.ModifyShuffleOrder), new[] { typeof(Player), typeof(List<CardModel>), typeof(bool) });
}
