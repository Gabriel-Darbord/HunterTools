using SharpPluginLoader.Core.Components;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Hunter speed: multiplies the playback speed of the local hunter's body
// animation layer (player+0x468, layer speed +0x11C). Movement in MH:W follows
// the animation (root motion), so walking, running and every other motion of
// the hunter play faster or slower; other hunters, the Palico and monsters
// are untouched.
// Write point: SharpPluginLoader's animation-layer update hook calls
// OnEntityAnimationUpdate right before the game's own update, at the same
// place it applies AnimationLayer.LockSpeed. TravelQuick (MIT, reference\)
// shows that hold working on this layer, and that the speed must be set back
// afterwards. Unlike a lock, this multiplies the game's speed, so hitstop and
// slow motions keep their shape. If the game does not refresh the value
// between updates, our own last write is recognised and not multiplied again.
// A layer that another plugin holds (LockedSpeed) is left alone.
public sealed partial class Plugin
{
    private volatile float _hunterSpeed = 1;
    private nint _speedPlayer;            // local hunter, set on the game thread
    private nint _speedLayer;             // layer we last wrote to
    private float _speedBase = 1, _speedWritten = float.NaN;
    private readonly HashSet<(int, int)> _seenActions = [];

    private void StepHunterSpeed(int direction) => SetHunterSpeed(ToolRules.StepSpeed(_hunterSpeed, direction));

    private void SetHunterSpeed(float speed, bool say = true)
    {
        _hunterSpeed = speed;
        if (say) Say(speed == 1 ? "Hunter speed normal." : $"Hunter speed x{speed:0.##}.");
    }

    // Game thread: remembers the local hunter and, while the speed is changed,
    // logs each new action once (set, id, name) so a later version can limit
    // the speed to walking and running.
    private void UpdateHunterSpeed(Player? player)
    {
        _speedPlayer = player?.Instance ?? 0;
        if (player is null || _hunterSpeed == 1 || _seenActions.Count >= 200) return;
        try
        {
            var current = player.ActionController.CurrentAction;
            if (current.ActionSet is < 0 or > 3 || !_seenActions.Add((current.ActionSet, current.ActionId))) return;
            var actions = player.ActionController.GetActionList(current.ActionSet);
            var name = actions.Actions != 0 && actions.Count <= 4096 && current.ActionId >= 0 && current.ActionId < actions.Count
                ? actions[current.ActionId]?.Name : null;
            Log.Info($"[HunterTools] hunter action at x{_hunterSpeed:0.##}: set {current.ActionSet} id {current.ActionId} {name ?? "?"}");
        }
        catch (Exception error) { Log.Error($"[HunterTools] action name not read: {error.Message}"); _seenActions.Add((-1, -1)); }
    }

    // Unload: no animation update will reach this plugin again, so undo our
    // last write directly if it is still in place.
    private void RestoreHunterSpeed()
    {
        _hunterSpeed = 1;
        try
        {
            var player = CurrentPlayer();
            var layer = player?.AnimationLayer;
            if (layer is not null && layer.Instance == _speedLayer && layer.LockedSpeed is null && MathF.Abs(layer.Speed - _speedWritten) < 1e-5f)
                layer.Speed = _speedBase;
        }
        catch (Exception error) { Log.Error($"[HunterTools] Hunter speed not restored: {error.Message}"); }
        _speedLayer = 0; _speedWritten = float.NaN;
    }

    // Blends between two motions (walk into sprint, run into stop...) last a
    // number of interpolation frames that the layer speed does not shorten:
    // SharpPluginLoader hands them over when a motion starts, so divide them
    // by the same factor for the local hunter.
    public void OnEntityAnimation(Entity entity, ref AnimationId animationId, ref float startFrame, ref float interFrame)
    {
        if (entity.Instance == 0 || entity.Instance != _speedPlayer) return;
        interFrame = ToolRules.ScaleBlend(interFrame, _hunterSpeed);
    }

    public void OnEntityAnimationUpdate(Entity entity, AnimationId currentAnimation, float deltaTime)
    {
        if (entity.Instance == 0 || entity.Instance != _speedPlayer) return;
        float factor = _hunterSpeed;
        if (factor == 1 && _speedLayer == 0) return;
        var layer = entity.AnimationLayer;
        if (layer is null || layer.LockedSpeed is not null) return;

        float current = layer.Speed;
        if (layer.Instance != _speedLayer) { _speedLayer = layer.Instance; _speedWritten = float.NaN; }
        float baseSpeed = MathF.Abs(current - _speedWritten) < 1e-5f ? _speedBase : current;
        _speedBase = baseSpeed;
        if (factor == 1)
        {
            // Back to normal: undo our last write if it is still in place, then let go.
            if (MathF.Abs(current - _speedWritten) < 1e-5f) layer.Speed = baseSpeed;
            _speedLayer = 0; _speedWritten = float.NaN;
            return;
        }
        if (!float.IsFinite(baseSpeed) || baseSpeed < 0 || baseSpeed > 10) return;
        layer.Speed = _speedWritten = baseSpeed * factor;
    }
}
