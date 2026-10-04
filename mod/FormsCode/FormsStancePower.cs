using MegaCrit.Sts2.Core.Entities.Powers;

namespace Forms.FormsCode;

/// <summary>
/// Forms-owned stance carrier base. Replaces Spire1's <c>Spire1.Spire1Code.Powers.StancePower</c>
/// so Forms.dll carries no Spire1 AssemblyRef. The six-form effect contract is unchanged; only the
/// base type identity moved into this assembly.
/// </summary>
public abstract class FormsStancePower : BaseLib.Abstracts.CustomPowerModel
{
    public override PowerStackType StackType => PowerStackType.Single;

    public abstract string StanceName { get; }
}