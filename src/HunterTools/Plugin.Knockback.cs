using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Actions;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// No knockback, second layer (0.17.0). 0.15.0 only rewrote the knockback type
// of the monsters' attack data (Plugin.Damage), which misses fireballs and other
// shells, wind, tremors and roars: the user was still knocked down by Pink
// Rathian. Now every hit reaction the game starts on the local hunter goes
// through SharpPluginLoader's player action hook (ActionController::DoAction)
// and the reactions ToolRules.CancelsReaction names become idle: the weapon's
// idle (action set 3, id 0, checked by its name) with the weapon drawn, the
// common idle (set 1, id 0) otherwise. Damage itself is untouched.
public sealed partial class Plugin
{
    private int _reactionsCancelled, _reactionLogs;

    // No afflictions (0.21.0) uses the same hook for the ailment reactions (ToolRules.CancelsAffliction).
    public void OnPlayerAction(Player player, ref ActionInfo action)
    {
        StayKneeling(player, ref action);
        if (!_noKnockback && !_noAffliction) return;
        try
        {
            var name = ActionName(player, action.ActionSet, action.ActionId);
            bool knock = _noKnockback && ToolRules.CancelsReaction(name), ailment = _noAffliction && ToolRules.CancelsAffliction(name);
            if (!knock && !ailment) return;
            bool drawn = player.ActionController.CurrentAction.ActionSet == 3 && ActionName(player, 3, 0)?.EndsWith("::IDLE", StringComparison.Ordinal) == true;
            if (!drawn && ActionName(player, 1, 0) != "Common::IDLE") return;
            if (_reactionLogs++ < 40) Log.Info($"[HunterTools] {(ailment ? "No afflictions" : "No knockback")}: {name} replaced by {(drawn ? "the weapon idle" : "idle")}.");
            action.ActionSet = drawn ? 3 : 1;
            action.ActionId = 0;
            _reactionsCancelled++;
        }
        catch (Exception error) { if (_reactionLogs++ < 40) Log.Error($"[HunterTools] No knockback: {error.Message}"); }
    }

    // 0.21.1 (ToolRules.StandsUpFromSnipe): with auto fire on and the left button
    // held, the stand-up after a snipe becomes Wyvernsnipe's kneel (SIT_AIM_IDLE,
    // found by name in the weapon's action set). Only the game's own DoAction call
    // is redirected to another idle, as No knockback does.
    private int _kneelsKept, _kneelLogs;
    private void StayKneeling(Player player, ref ActionInfo action)
    {
        if (!_autoFire || !Down(VkLeftButton) || player.Instance != _speedPlayer) return;
        try
        {
            var current = player.ActionController.CurrentAction;   // still the action being left
            var (set, id) = (current.ActionSet, current.ActionId);
            if (set != 3) return;
            var previous = ActionName(player, set, id);
            var next = ActionName(player, action.ActionSet, action.ActionId);
            if (!ToolRules.StandsUpFromSnipe(previous, next)) return;
            int kneel = SitAimIdle(player);
            if (kneel < 0) return;
            if (_kneelLogs++ < 20) Log.Info($"[HunterTools] Stay kneeling: {next} after {previous} replaced by WP_12::SIT_AIM_IDLE.");
            action.ActionSet = 3;
            action.ActionId = kneel;
            _kneelsKept++;
        }
        catch (Exception error) { if (_kneelLogs++ < 20) Log.Error($"[HunterTools] Stay kneeling: {error.Message}"); }
    }

    private int _sitAimIdle = -2;
    private int SitAimIdle(Player player)
    {
        if (_sitAimIdle != -2) return _sitAimIdle;
        _sitAimIdle = -1;
        var actions = player.ActionController.GetActionList(3);
        if (actions.Actions == 0 || actions.Count > 4096) return -1;
        for (int i = 0; i < actions.Count; i++)
            if (actions[i]?.Name == "WP_12::SIT_AIM_IDLE") { _sitAimIdle = i; break; }
        if (_sitAimIdle < 0) Log.Info("[HunterTools] Stay kneeling: WP_12::SIT_AIM_IDLE not found, off.");
        return _sitAimIdle;
    }
}
