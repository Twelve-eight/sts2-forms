using Godot;

namespace Forms.FormsCode;

/// <summary>
/// Bounded Godot main-thread pump for late Watcher AssemblyLoad notifications.
///
/// The AssemblyLoad callback only publishes a pending flag/epoch; this node consumes it on the
/// engine main thread after the main menu is already ready. It is alive only while the bridge is
/// Retryable and never runs Godot or Harmony work off the main thread. Per-frame work is O(1) and
/// an AppDomain assembly scan only happens inside an armed retry burst.
/// </summary>
internal sealed partial class FormStanceBridgePump : Node
{
    public override void _Process(double delta)
    {
        FormStanceWatcherBridge.PumpTick();
    }
}
