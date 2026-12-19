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
}
