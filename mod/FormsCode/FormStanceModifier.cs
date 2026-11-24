using System.Collections.Generic;
using System.Threading.Tasks;
using BaseLib.Abstracts;
using BaseLib.Utils.Attributes;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace Forms.FormsCode;

/// <summary>
/// Only the native custom-run tickbox list offers this modifier. No random pool registration.
/// The CustomID keeps the historical Spire1 identity so old saves that already carry this
/// modifier id continue to resolve after the move to the standalone Forms assembly.
///
/// The native model hooks below are the fail-closed surface that stays alive after the Watcher
/// bridge has been torn down: this modifier remains a RunState member, so the engine keeps
/// dispatching these hooks even when the bridge patches are gone. Only a selected Forms run in
/// the current live combat throws; ordinary runs and teardown keep native behavior.
/// </summary>
[CustomID("SPIRE1-FORM_STANCE_MODIFIER")]
public sealed class FormStanceModifier : CustomModifierModel
{
    public override ModifierAlignment Alignment => ModifierAlignment.None;

    protected override string IconPath => "res://Forms/images/powers/divinity_power.png";

    protected override void AfterRunCreated(RunState runState) => FormStanceMode.RequireAvailable();

    protected override void AfterRunLoaded(RunState runState) => FormStanceMode.RequireAvailable();

    public override Task BeforeCombatStart()
    {
        FormStanceMode.RequireAvailable();
        return Task.CompletedTask;
    }

    // Read-only playability query: CardModel.CanPlay dispatches Hook.ShouldPlay before SpendResources.
    // A selected live Forms run whose bridge is unavailable must report "not playable" without
    // throwing into UI refresh paths. Real manual and automatic actions are guarded separately
    // on PlayCardAction.ExecuteAction and CardCmd.AutoPlay by FormStanceSafetyGuard.
    public override bool ShouldPlay(CardModel card, AutoPlayType autoPlayType)
    {
        return !FormStanceMode.IsSelectedFormsCombatUnavailable(card.CombatState);
    }

    // Before HP/Block land: CreatureCmd.Damage dispatches this before DamageBlockInternal/LoseHp.
    public override Task BeforeDamageReceived(
        PlayerChoiceContext choiceContext,
        Creature target,
        decimal amount,
        ValueProp props,
        Creature? dealer,
        CardModel? cardSource)
    {
        FormStanceMode.ThrowIfSelectedFormsCombatUnavailable(target.CombatState);
        return Task.CompletedTask;
    }

    // Before a power amount changes: PowerCmd.Apply/ModifyAmount dispatch this before ApplyInternal.
    public override Task BeforePowerAmountChanged(
        PowerModel power,
        decimal amount,
        Creature target,
        Creature? applier,
        CardModel? cardSource)
    {
        FormStanceMode.ThrowIfSelectedFormsCombatUnavailable(target.CombatState);
        return Task.CompletedTask;
    }

    // Very early turn boundaries, before native Divinity exit and other end-turn hooks.
    public override Task BeforeSideTurnStart(
        PlayerChoiceContext choiceContext,
        CombatSide side,
        IReadOnlyList<Creature> participants,
        ICombatState combatState)
    {
        FormStanceMode.ThrowIfSelectedFormsCombatUnavailable(combatState);
        return Task.CompletedTask;
    }

    public override Task BeforeSideTurnEndVeryEarly(
        PlayerChoiceContext choiceContext,
        CombatSide side,
        IEnumerable<Creature> participants)
    {
        Creature? participant = null;
        foreach (Creature creature in participants)
        {
            participant = creature;
            break;
        }
        FormStanceMode.ThrowIfSelectedFormsCombatUnavailable(participant?.CombatState);
        return Task.CompletedTask;
    }
}