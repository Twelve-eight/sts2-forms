using BaseLib.Utils.Attributes;

namespace Forms.FormsCode;

/// <summary>Visible form carrier for the real Watcher Wrath marker. Text comes from powers.json.</summary>
[CustomID("SPIRE1-DEMON_REAPER_STANCE_POWER")]
public sealed class DemonReaperStancePower : WatcherFormStancePower
{
    public override FormStanceKind Kind => FormStanceKind.Wrath;
}
