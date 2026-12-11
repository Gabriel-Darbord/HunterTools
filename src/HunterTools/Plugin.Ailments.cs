using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Ailments and monster perks (0.18.1).
//
// Monster ailments, read in the running game on 2026-12-11 (game build 421810;
// layout first described by HunterPie legacy, MIT, HunterPie.Core Monster.cs and
// sMonsterAilment.cs): monster+0x1BC40 is an array of 25 pointers (then a non-
// ailment pointer); each ailment's data is at pointer+0x148: owner monster +0,
// active +8 (int), id +0x10 (= index: 1 poison, 2 paralysis, 3 sleep, 7 stun...),
// max duration +0x14, buildup +0x30, threshold +0x40, time left +0x70, count +0x78
// (the user's Pink Rathian showed paralysis 516 threshold, count 1; stun count 6).
// Stamina: monster+0x1C0F0, max +0x1C0F4 (500/500 for large monsters, 10000 for
// small ones). Every ailment is used only if its owner is the monster and its id
// is its index, so a wrong layout changes nothing.
//
// Inflicting: the ailment is marked active with its full duration and the
// monster is sent to its own reaction (DAMAGE_PARALYSE / _PARALYZE, DAMAGE_SLEEP,
// DAMAGE_STUN, DAMAGE_FLASH or DAMAGE_FLASH_FLY_G for Flash (blinded), found by name) with SharpPluginLoader's Monster.ForceAction.
// Poison: active with full duration only. Tired: stamina set to 0. The buildup,
// threshold and count are left alone (no tolerance gained). One and five seconds
// later the monster's action and the ailment's time left are logged, to see how
// the game took it.
//
// Hunter: the hunter is sent to Common::DAMAGE_PARALYSE_L, DAMAGE_SLEEP_DOWN,
// DAMAGE_STUN or DAMAGE_FLASH_STUN (blinded) (names from the hunter's action list) with ActionController.DoAction.
//
// Monster perks: infinite stamina keeps every monster's stamina at its maximum;
// no knockback replaces the flinches, topples and knock-downs
// (ToolRules.MonsterReactionCancelled) by the monster's idle in SharpPluginLoader's
// monster action hook. Ailments, traps, capture, clutch claw and mounting are kept.
public sealed partial class Plugin
{
    private const int AilmentList = 0x1BC40, AilmentData = 0x148, AilmentCount = 25;
    private const int MonsterStamina = 0x1C0F0;
    private volatile bool _monsterStamina, _monsterNoKnockback;
    private readonly Dictionary<(nint Monster, string Name), int> _monsterActions = new();
    private readonly List<(nint Monster, string What, int Ailment, long At, int Step)> _ailmentChecks = new();
    private int _monsterReactionLogs;

    public enum MonsterAilment { Paralysis = 2, Sleep = 3, Stun = 7, Flash = 9, Poison = 1, Tired = 6 }
    public enum HunterAilment { Paralysis, Sleep, Stun, Flash }

    private static bool TryAilment(nint monster, int id, out nint data)
    {
        data = 0;
        if (id is <= 0 or >= AilmentCount || !TryReadPointer(monster + AilmentList + id * 8, out var pointer) || pointer <= 1) return false;
        Span<byte> head = stackalloc byte[0x14];
        if (!TryReadBytes(pointer + AilmentData, head)) return false;
        if ((nint)BitConverter.ToInt64(head) != monster || BitConverter.ToInt32(head[0x10..]) != id) return false;
        data = pointer + AilmentData;
        return true;
    }

    // Id of the monster's action with this exact name (set 1, "ACTION::..."), cached per monster.
    private int MonsterActionId(Monster monster, params string[] names)
    {
        foreach (var name in names)
        {
            if (_monsterActions.TryGetValue((monster.Instance, name), out var cached)) { if (cached >= 0) return cached; continue; }
            int found = -1;
            try
            {
                var list = monster.ActionController.GetActionList(1);
                if (list.Actions != 0 && list.Count is > 0 and <= 4096)
                    for (int i = 0; i < list.Count; i++) if (list[i]?.Name == name) { found = i; break; }
            }
            catch (Exception error) { Log.Error($"[HunterTools] monster actions not read: {error.Message}"); }
            if (_monsterActions.Count < 4000) _monsterActions[(monster.Instance, name)] = found;
            if (found >= 0) return found;
        }
        return -1;
    }

    private string? MonsterActionName(Monster monster, int id)
    {
        try
        {
            var list = monster.ActionController.GetActionList(1);
            return list.Actions != 0 && list.Count <= 4096 && id >= 0 && id < list.Count ? list[id]?.Name : null;
        }
        catch { return null; }
    }

    // Game thread (menu request).
    private void InflictOnTarget(Player player, MonsterAilment kind)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster here."); return; }
        _target = monster.Instance;
        var name = MonsterName(monster);
        if (kind == MonsterAilment.Tired)
        {
            if (!TryReadFloat(monster.Instance + MonsterStamina + 4, out var max) || max <= 0) { Say($"{name}: stamina unavailable."); return; }
            MemoryUtil.GetRef<float>(monster.Instance + MonsterStamina) = 0;
            _ailmentChecks.Add((monster.Instance, "tired", (int)MonsterAilment.Tired, Environment.TickCount64, 0));
            Say($"{name}: stamina 0, tired.");
            return;
        }
        int id = (int)kind;
        if (!TryAilment(monster.Instance, id, out var data)) { Say($"{name}: {kind} unavailable (ailment data not recognised)."); Log.Info($"[HunterTools] {kind} on {name}: ailment {id} not recognised at +0x1BC40."); return; }
        if (!TryReadFloat(data + 0x14, out var duration) || duration <= 0) duration = kind == MonsterAilment.Poison ? 20 : 10;
        MemoryUtil.GetRef<int>(data + 8) = 1;
        MemoryUtil.GetRef<float>(data + 0x70) = duration;
        int action = kind switch
        {
            MonsterAilment.Paralysis => MonsterActionId(monster, "ACTION::DAMAGE_PARALYSE", "ACTION::DAMAGE_PARALYZE"),
            MonsterAilment.Sleep => MonsterActionId(monster, "ACTION::DAMAGE_SLEEP", "ACTION::SLEEP"),
            MonsterAilment.Stun => MonsterActionId(monster, "ACTION::DAMAGE_STUN"),
            MonsterAilment.Flash => MonsterActionId(monster, "ACTION::DAMAGE_FLASH", "ACTION::DAMAGE_FLASH_FLY_G"),
            _ => -1,
        };
        if (action >= 0) monster.ForceAction(action);
        _ailmentChecks.Add((monster.Instance, kind.ToString(), id, Environment.TickCount64, 0));
        Say($"{name}: {kind.ToString().ToLowerInvariant()}, {duration:0} s" + (kind != MonsterAilment.Poison && action < 0 ? " (no reaction found)" : "") + ".");
        Log.Info($"[HunterTools] {kind} on {name}: ailment active for {duration:0} s, reaction {(action >= 0 ? $"{action} {MonsterActionName(monster, action)}" : "none")}.");
    }

    private void InflictOnHunter(Player player, HunterAilment kind)
    {
        var wanted = kind switch
        {
            HunterAilment.Paralysis => "Common::DAMAGE_PARALYSE_L",
            HunterAilment.Sleep => "Common::DAMAGE_SLEEP_DOWN",
            HunterAilment.Flash => "Common::DAMAGE_FLASH_STUN",
            _ => "Common::DAMAGE_STUN",
        };
        var list = player.ActionController.GetActionList(1);
        int id = -1;
        if (list.Actions != 0 && list.Count is > 0 and <= 4096)
            for (int i = 0; i < list.Count; i++) if (list[i]?.Name == wanted) { id = i; break; }
        if (id < 0) { Say($"{kind} unavailable: {wanted} not found."); return; }
        player.ActionController.DoAction(1, id);
        _ailmentChecks.Add((player.Instance, "hunter " + kind, -1, Environment.TickCount64, 0));
        Say($"You: {kind.ToString().ToLowerInvariant()}.");
        Log.Info($"[HunterTools] {kind} on the hunter: action 1/{id} {wanted}.");
    }

    // Game thread, every frame.
    private void UpdateAilments(Player? player)
    {
        if (_monsterStamina)
            foreach (var monster in Monster.GetAllMonsters())
            {
                if (monster.Instance == 0 || !TryReadFloat(monster.Instance + MonsterStamina + 4, out var max) || max is <= 0 or > 100000) continue;
                if (TryReadFloat(monster.Instance + MonsterStamina, out var now) && now < max) MemoryUtil.GetRef<float>(monster.Instance + MonsterStamina) = max;
            }
        if (_ailmentChecks.Count == 0) return;
        long time = Environment.TickCount64;
        for (int i = _ailmentChecks.Count - 1; i >= 0; i--)
        {
            var check = _ailmentChecks[i];
            long due = check.At + (check.Step == 0 ? 1000 : 5000);
            if (time < due) continue;
            if (check.Step == 0) _ailmentChecks[i] = check with { Step = 1 }; else _ailmentChecks.RemoveAt(i);
            string state;
            if (check.Ailment < 0)
            {
                if (player is null || player.Instance != check.Monster) continue;
                var current = player.ActionController.CurrentAction;
                state = $"action {current.ActionSet}/{current.ActionId} {ActionName(player, current.ActionSet, current.ActionId) ?? "?"}";
            }
            else
            {
                var monster = Monster.GetAllMonsters().FirstOrDefault(m => m.Instance == check.Monster);
                if (monster is null) continue;
                var current = monster.ActionController.CurrentAction;
                state = $"action {current.ActionId} {MonsterActionName(monster, current.ActionId) ?? "?"}";
                if (check.What == "tired") state += TryReadFloat(monster.Instance + MonsterStamina, out var stamina) ? $", stamina {stamina:0}" : "";
                else if (TryAilment(monster.Instance, check.Ailment, out var data))
                {
                    Span<byte> b = stackalloc byte[4];
                    int active = TryReadBytes(data + 8, b) ? BitConverter.ToInt32(b) : -1;
                    state += $", active {active}" + (TryReadFloat(data + 0x70, out var left) ? $", {left:0.0} s left" : "");
                }
            }
            Log.Info($"[HunterTools] {check.What} after {(check.Step == 0 ? 1 : 5)} s: {state}.");
        }
    }

    // SharpPluginLoader's monster action hook (game thread).
    public void OnMonsterAction(Monster monster, ref int actionId)
    {
        if (!_monsterNoKnockback) return;
        try
        {
            var name = MonsterActionName(monster, actionId);
            if (!ToolRules.MonsterReactionCancelled(name)) return;
            int idle = MonsterActionId(monster, "ACTION::IDLE");
            if (idle < 0) return;
            if (_monsterReactionLogs++ < 40) Log.Info($"[HunterTools] Monster no knockback: {MonsterName(monster)} {name} replaced by idle.");
            actionId = idle;
        }
        catch (Exception error) { if (_monsterReactionLogs++ < 40) Log.Error($"[HunterTools] Monster no knockback: {error.Message}"); }
    }

    private void ToggleMonsterStamina() { _monsterStamina = !_monsterStamina; Say(_monsterStamina ? "Monsters: infinite stamina, never tired." : "Monsters: normal stamina."); }
    private void ToggleMonsterNoKnockback() { _monsterNoKnockback = !_monsterNoKnockback; Say(_monsterNoKnockback ? "Monsters: no flinch, topple or knock-down." : "Monsters: normal reactions."); }
}
