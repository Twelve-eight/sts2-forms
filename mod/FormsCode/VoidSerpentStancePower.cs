using BaseLib.Utils.Attributes;

namespace Forms.FormsCode;

/// <summary>Visible form carrier for the real Watcher Calm marker. Text comes from powers.json.</summary>
[CustomID("SPIRE1-VOID_SERPENT_STANCE_POWER")]
public sealed class VoidSerpentStancePower : WatcherFormStancePower
{
    public override FormStanceKind Kind => FormStanceKind.Calm;
}
