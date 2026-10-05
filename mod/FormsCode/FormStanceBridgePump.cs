using Godot;

namespace Forms.FormsCode;

/// <summary>
/// Bounded Godot main-thread pump for late Watcher AssemblyLoad notifications.
///
/// The AssemblyLoad callback only publishes a pending flag/epoch; this node consumes it on the
/// engine main thread after the main menu is already ready. It stays alive while the bridge is
/// Retryable or Bound and never runs Godot or Harmony work off the main thread. Per-frame work is
/// O(1) and an AppDomain assembly scan only happens inside an armed retry burst.
///
/// ProcessMode.Always is required: the bridge must keep consuming the pending Watcher AssemblyLoad
/// while the SceneTree is paused (combat FTUE/pause overlays). It does not unpause the game and
/// does not touch any other node's process mode.
/// </summary>
internal sealed partial class FormStanceBridgePump : Node
{
    public override void _Ready()
    {
        ProcessMode = Node.ProcessModeEnum.Always;
    }

    public override void _Process(double delta)
    {
        FormStanceWatcherBridge.PumpTick();
    }
}
