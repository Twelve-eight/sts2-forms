using BaseLib.Utils.Attributes;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BaseLib.Abstracts;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace Forms.FormsCode;

/// <summary>
/// Grants successive triangular Strength deltas and adds the round number to enemy damage.
/// Scheduled deltas and accepted Strength are separate ledgers: a blocked grant is not retried.
/// On removal the accepted-Strength ledger is consumed: if the aggregate instance that carried the
/// contribution still exists, only the recorded delta is withdrawn. If another source drove that
/// aggregate to zero, the cancelled source contribution is restored before the next Demon grant or
/// on form exit; an explicit purge is still treated as a loss of the aggregate and is not recreated.
/// </summary>
[CustomID("SPIRE1-DEMON_FORM_POWER")]
public sealed class DemonFormPower : CustomPowerModel
{
    // PowerModel.SetAmount clamps to these limits in the current engine.
    private const int StrengthLimit = 999999999;

    private sealed class Data
    {
        public decimal previousTarget;
        public decimal grantedStrength;
        public StrengthPower? strength;
        public Action? strengthRemovedHandler;
        public StrengthPower? removedStrength;
        public bool strengthRemovedAtZero;
        public Action<PowerModel>? replacementAppliedHandler;
        public Action? formRemovedHandler;
        public bool initialized;
        public bool refreshing;
        public bool removed;
        public bool cleanupComplete;
    }

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Single;

    public override PowerInstanceType InstanceType => PowerInstanceType.Instanced;

    protected override bool IsVisibleInternal => false;

    public override List<(string, string)>? Localization =>
        new PowerLoc(
            "Demon Form",
            "#Gain escalating *Strength*. Damage from enemies is increased by the round number.",
            "Escalating Strength and extra damage from enemies.");

    protected override object InitInternalData() => new Data();

    private int CurrentRound => Math.Max(0, Owner.CombatState?.RoundNumber ?? 1);

    public override async Task AfterApplied(Creature? applier, CardModel? cardSource)
    {
        Data data = GetInternalData<Data>();
        if (data.initialized)
        {
            return;
        }

        data.initialized = true;
        ObserveStrengthReplacements(Owner, data);
        await RefreshStrength(new ThrowingPlayerChoiceContext());
    }

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == Owner.Player)
        {
            await RefreshStrength(choiceContext);
        }
    }

    private async Task RefreshStrength(PlayerChoiceContext choiceContext)
    {
        Data data = GetInternalData<Data>();
        Creature owner = Owner;
        if (data.removed || data.refreshing || owner.CombatState == null
            || CombatManager.Instance.IsOverOrEnding)
        {
            return;
        }
        var lifetime = new DemonFormStrengthTransaction.Lifetime(owner);

        int round = CurrentRound;
        decimal target = (decimal)round * (round + 1m) / 2m;
        decimal delta = target - data.previousTarget;
        data.previousTarget = target;
        if (delta == 0m || !owner.CanReceivePowers)
        {
            return;
        }

        await ForgetPurgedStrength(owner, data);
        data.refreshing = true;
        Exception? primary = null;
        try
        {
            Flash();
            lifetime.RequireCurrent();
            StrengthPower? strength = owner.GetPower<StrengthPower>();
            if (strength == null)
            {
                await ApplyNewStrength(choiceContext, lifetime, delta, data);
            }
            else
            {
                // Attribute only the delta this form's own write actually produced. The old
                // before/after read across PowerCmd.ModifyAmount's awaited before hook also counted
                // whatever another source wrote in that window, and the exit rollback then removed
                // it. DemonFormStrengthTransaction observes the real SetAmount write instead, so a
                // before-hook write by another source never enters this ledger, and a post-write
                // failure still keeps the delta that was really stored.
                TrackStrength(data, strength);
                await DemonFormStrengthTransaction.ModifyAmountAsync(
                    choiceContext,
                    strength,
                    delta,
                    owner,
                    lifetime,
                    accepted => data.grantedStrength += accepted);
            }
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            data.refreshing = false;
            try
            {
                if (!lifetime.IsCurrent)
                {
                    // Reset removes powers without AfterRemoved. Retire the old subscription
                    // and ledger without ever restoring or withdrawing a new combat's Strength.
                    StopObservingStrengthReplacements(owner, data);
                    UntrackStrength(data);
                    data.removed = true;
                    data.cleanupComplete = true;
                    data.grantedStrength = 0m;
                    data.removedStrength = null;
                    data.strengthRemovedAtZero = false;
                }
                else
                {
                    await ForgetPurgedStrength(owner, data);
                    // Same-combat removal may finish while this grant is suspended.
                    if (data.removed) await RemoveGrantedStrength(owner, data);
                }
            }
            catch (Exception cleanup) when (primary != null)
            {
                throw new AggregateException("Demon Strength grant and withdrawal both failed.",
                    primary, cleanup);
            }
        }
    }

    private static async Task ApplyNewStrength(PlayerChoiceContext choiceContext,
        DemonFormStrengthTransaction.Lifetime lifetime, decimal delta, Data data)
    {
        Creature owner = lifetime.Owner;
        StrengthPower strength = (StrengthPower)ModelDb.Power<StrengthPower>().ToMutable();
        int acceptedAmount = 0;
        bool observed = false;
        bool recorded = false;
        void CaptureInitialAmount()
        {
            if (!observed)
            {
                observed = true;
                acceptedAmount = strength.Amount;
            }
        }
        void RecordAttachedStrength(PowerModel applied)
        {
            if (!recorded && observed && ReferenceEquals(applied, strength))
            {
                recorded = true;
                data.grantedStrength += acceptedAmount;
                TrackStrength(data, strength);
            }
        }

        // Capture the stored grant, then register its provenance at attachment, before any
        // awaited after-power hook can zero/remove it or apply a replacement aggregate.
        strength.DisplayAmountChanged += CaptureInitialAmount;
        owner.PowerApplied += RecordAttachedStrength;
        try
        {
            await DemonFormStrengthTransaction.ApplyNewAsync(choiceContext, strength, lifetime, delta);
        }
        finally
        {
            strength.DisplayAmountChanged -= CaptureInitialAmount;
            owner.PowerApplied -= RecordAttachedStrength;
            // A preceding PowerApplied listener may throw after the actual attachment. Account
            // for that stored grant too, but never charge an instance that was never attached.
            if (!recorded && ReferenceEquals(owner.GetPower<StrengthPower>(), strength))
                RecordAttachedStrength(strength);
        }
    }

    private void ObserveStrengthReplacements(Creature owner, Data data)
    {
        // Subscribe at attachment time, not on the next refresh: the replacement can itself
        // be purged before another turn or form exit, and that purge must end our old ledger.
        Action<PowerModel> applied = power =>
        {
            if (power is StrengthPower strength && data.strengthRemovedAtZero
                && data.grantedStrength != 0m
                && ReferenceEquals(data.removedStrength, data.strength))
            {
                TrackStrength(data, strength);
            }
        };
        Action removed = () => StopObservingStrengthReplacements(owner, data);
        data.replacementAppliedHandler = applied;
        data.formRemovedHandler = removed;
        owner.PowerApplied += applied;
        Removed += removed;
    }

    private void StopObservingStrengthReplacements(Creature owner, Data data)
    {
        if (data.replacementAppliedHandler != null)
            owner.PowerApplied -= data.replacementAppliedHandler;
        if (data.formRemovedHandler != null)
            Removed -= data.formRemovedHandler;
        data.replacementAppliedHandler = null;
        data.formRemovedHandler = null;
    }

    private static void TrackStrength(Data data, StrengthPower strength)
    {
        if (ReferenceEquals(data.strength, strength))
        {
            return;
        }

        UntrackStrength(data);
        data.strength = strength;
        data.removedStrength = null;
        data.strengthRemovedAtZero = false;
        Action removedHandler = () =>
        {
            if (ReferenceEquals(data.strength, strength))
            {
                // Removed fires before Creature.RemovePowerInternal removes the instance from
                // the owner's list. Keep the exact instance so a later replacement cannot be
                // mistaken for the aggregate that carried this ledger.
                data.removedStrength = strength;
                data.strengthRemovedAtZero = strength.Amount == 0;
            }
        };
        data.strengthRemovedHandler = removedHandler;
        strength.Removed += removedHandler;
    }

    private static void UntrackStrength(Data data)
    {
        if (data.strength != null && data.strengthRemovedHandler != null)
        {
            data.strength.Removed -= data.strengthRemovedHandler;
        }

        data.strength = null;
        data.strengthRemovedHandler = null;
    }

    private static Task ForgetPurgedStrength(Creature owner, Data data)
    {
        StrengthPower? tracked = data.strength;
        if (tracked == null)
        {
            return Task.CompletedTask;
        }

        StrengthPower? current = owner.GetPower<StrengthPower>();
        if (ReferenceEquals(current, tracked))
        {
            return Task.CompletedTask;
        }

        bool zeroAggregate = ReferenceEquals(data.removedStrength, tracked)
            && data.strengthRemovedAtZero
            && data.grantedStrength != 0m;
        if (zeroAggregate && current != null)
        {
            // Reaching zero cancels contributions, not their provenance. A later external grant
            // uses a new aggregate; carry our ledger forward so exit preserves the external net.
            // Tracking its removal also keeps an explicit later purge distinct from zeroing.
            TrackStrength(data, current);
            return Task.CompletedTask;
        }
        decimal granted = data.grantedStrength;
        UntrackStrength(data);
        data.removedStrength = null;
        data.strengthRemovedAtZero = false;

        if (!zeroAggregate)
        {
            // An explicit purge ends the old aggregate and all contributions it carried.
            // A later unrelated Strength must not absorb that already-purged withdrawal.
            data.grantedStrength = 0m;
            return Task.CompletedTask;
        }

        // Strength is an AllowNegative power. When an external -n modification cancels the
        // aggregate to zero, the engine removes the aggregate instance even though the external
        // source is still semantically active. Restore that external remainder directly, without
        // sending it through a new grant hook or CombatHistory entry. This runs before the next
        // Demon grant, or on form exit if no later grant occurs.
        data.grantedStrength = 0m;
        if (owner.IsDead || owner.CombatState == null || CombatManager.Instance.IsOverOrEnding)
        {
            return Task.CompletedTask;
        }

        // A replacement already inherited the ledger above. Without one, restore only the
        // external remainder and retire the form's old contribution.
        if (current == null)
        {
            StrengthPower restored = (StrengthPower)ModelDb.Power<StrengthPower>().ToMutable();
            restored.ApplyInternal(owner, -granted, silent: true);
        }

        return Task.CompletedTask;
    }

    public override decimal ModifyDamageAdditive(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
    {
        // Current CreatureCmd/Hook dispatches Unpowered damage through additive hooks too.
        // Do not filter by IsPoweredAttack, and do not duplicate this in an HP-loss hook.
        return target == Owner && dealer != null && dealer.Side != Owner.Side ? CurrentRound : 0m;
    }

    public override async Task AfterRemoved(Creature oldOwner)
    {
        Data data = GetInternalData<Data>();
        data.removed = true;
        StopObservingStrengthReplacements(oldOwner, data);
        if (!data.refreshing)
        {
            await RemoveGrantedStrength(oldOwner, data);
        }
    }

    private static async Task RemoveGrantedStrength(Creature owner, Data data)
    {
        if (data.cleanupComplete)
        {
            return;
        }

        await ForgetPurgedStrength(owner, data);
        decimal granted = data.grantedStrength;
        StrengthPower? tracked = data.strength;
        data.cleanupComplete = true;
        data.grantedStrength = 0m;
        UntrackStrength(data);
        data.removedStrength = null;
        data.strengthRemovedAtZero = false;
        if (granted == 0m || owner.IsDead || owner.CombatState == null
            || CombatManager.Instance.IsOverOrEnding)
        {
            return;
        }

        StrengthPower? strength = owner.GetPower<StrengthPower>();
        if (strength == null || tracked == null || !ReferenceEquals(strength, tracked))
        {
            // The aggregate instance that carried this form's accepted Strength is already gone
            // (for example, other Strength cancelled the total to zero and the engine removed the
            // zero instance), or a replacement instance took its place. The form's contribution
            // must not be withdrawn from an unrelated Strength generation.
            return;
        }

        int remaining = (int)Math.Clamp(strength.Amount - granted, -StrengthLimit, StrengthLimit);
        // Source cleanup is not a new Strength debuff. A second Apply would let Artifact or
        // grant multipliers block/amplify the withdrawal and corrupt unrelated Strength.
        // SetAmount keeps the normal amount/UI events; zero still uses awaited PowerCmd.Remove.
        strength.SetAmount(remaining, silent: true);
        if (strength.Amount == 0 && ReferenceEquals(owner.GetPower<StrengthPower>(), strength))
        {
            await PowerCmd.Remove(strength);
        }
    }
}
