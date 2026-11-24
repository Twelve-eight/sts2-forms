using BaseLib.Utils.Attributes;
using System;
using System.Threading.Tasks;
using BaseLib.Abstracts;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;

namespace Forms.FormsCode;

/// <summary>
/// Entry resources only. The stance carrier owns the next-turn exit and notifications.
/// Native Divinity's entry energy is suppressed by integration, not subtracted here.
/// </summary>
[CustomID("SPIRE1-CELESTIAL_FORM_POWER")]
public sealed class CelestialFormPower : CustomPowerModel
{
    private sealed class Data
    {
        public bool granted;
        public WatcherFormStancePower? entryCarrier;
        public PlayerChoiceContext? entryContext;
    }

    // The carrier is checked only before the grant starts: an already-started draw keeps
    // its choice context across same-combat stance removal. Combat identity is different:
    // it must stay fixed until every resource command and its continuations have finished.
    internal readonly struct EntryCombat
    {
        internal readonly Creature Owner;
        internal readonly Player Player;
        internal readonly PlayerCombatState PlayerState;
        internal readonly ICombatState Combat;
        private readonly CombatId? _id;

        internal EntryCombat(Creature owner)
        {
            Owner = owner;
            Player = owner.Player ?? throw new OperationCanceledException("Celestial grant owner has no player.");
            PlayerState = Player.PlayerCombatState ?? throw new OperationCanceledException("Celestial grant player left combat.");
            Combat = owner.CombatState ?? throw new OperationCanceledException("Celestial grant owner left combat.");
            _id = CombatManager.Instance.CurrentCombatId;
            RequireCurrent();
        }

        internal void RequireCurrent()
        {
            CombatManager manager = CombatManager.Instance;
            if (!manager.IsCurrentLiveCombat(_id) || manager.IsOverOrEnding
                || !ReferenceEquals(manager.DebugOnlyGetState(), Combat)
                || !ReferenceEquals(Owner.CombatState, Combat) || !Combat.ContainsCreature(Owner)
                || Owner.IsDead || !ReferenceEquals(Owner.Player, Player)
                || !ReferenceEquals(Player.Creature, Owner)
                || !ReferenceEquals(Player.PlayerCombatState, PlayerState))
                throw new OperationCanceledException("Celestial grant left its captured owner/combat.");
        }
    }

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Single;

    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;

    protected override bool IsVisibleInternal => false;

    public override List<(string, string)>? Localization =>
        new PowerLoc(
            "Celestial Form",
            "#Immediately gain Energy and draw cards equal to the round number, at least 3.",
            "Gain Energy and draw cards on entry.");

    protected override object InitInternalData() => new Data();

    internal void BindEntryContext(PlayerChoiceContext context, WatcherFormStancePower carrier)
    {
        AssertMutable();
        Data data = GetInternalData<Data>();
        if (data.granted || data.entryContext != null || data.entryCarrier != null)
            throw new InvalidOperationException("Celestial entry context cannot be rebound");
        data.entryContext = context;
        data.entryCarrier = carrier;
    }

    public override async Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        Data data = GetInternalData<Data>();
        Creature owner = Owner;
        if (data.granted || owner.Player == null || owner.CombatState == null
            || CombatManager.Instance.IsOverOrEnding)
        {
            return;
        }

        PlayerChoiceContext context = data.entryContext
            ?? throw new InvalidOperationException("Celestial entry requires the carrier's player-choice context");
        WatcherFormStancePower carrier = data.entryCarrier
            ?? throw new InvalidOperationException("Celestial entry requires its exact stance carrier");
        data.entryContext = null;
        data.granted = true;
        data.entryCarrier = null;
        // RemoveInternal detaches marker/carrier before native AfterRemoved awaits finish.
        // A not-yet-started grant must not outlive either part of this exact entry.
        if (!carrier.IsCurrentEntry(owner))
            return;
        var entry = new EntryCombat(owner);
        int amount = Math.Max(entry.Combat.RoundNumber, 3);
        Flash();
        await CelestialResourceTransaction.Grant(entry, context, amount);
    }
}