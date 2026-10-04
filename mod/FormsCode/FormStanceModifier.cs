using System.Threading.Tasks;
using BaseLib.Abstracts;
using BaseLib.Utils.Attributes;
using MegaCrit.Sts2.Core.Runs;

namespace Forms.FormsCode;

/// <summary>
/// Only the native custom-run tickbox list offers this modifier. No random pool registration.
/// The CustomID keeps the historical Spire1 identity so old saves that already carry this
/// modifier id continue to resolve after the move to the standalone Forms assembly.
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
}