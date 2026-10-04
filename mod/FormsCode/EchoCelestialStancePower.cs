using BaseLib.Utils.Attributes;

namespace Forms.FormsCode;

/// <summary>Visible form carrier for the real Watcher Divinity marker. Text comes from powers.json.</summary>
[CustomID("SPIRE1-ECHO_CELESTIAL_STANCE_POWER")]
public sealed class EchoCelestialStancePower : WatcherFormStancePower
{
    public override FormStanceKind Kind => FormStanceKind.Divinity;
}
