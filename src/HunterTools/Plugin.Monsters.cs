using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Monster controls on the selected target (Ctrl+N), or the nearest monster:
// - freeze: SharpPluginLoader's Model.Frozen (pauses all of the model's
//   processing, animations included; MonsterSpawner's pause uses it);
// - health: the SDK's Monster.Health. Writing 0 is how MonsterSpawner kills,
//   and its co-op lab traces show each such kill followed by the game's own
//   death and destruction callbacks;
// - slow motion: the SDK's Monster.Speed (1.0 is normal), applied to every
//   monster every frame and restored when switched off.
// All local: in co-op the host's game decides.
public sealed partial class Plugin
{
    private readonly Dictionary<nint, bool> _frozen = new();   // monster -> Frozen before we froze it
    private readonly Dictionary<nint, float> _speeds = new();  // monster -> Speed before slow motion
    private float _slow = 1;

    private Monster? TargetMonster(Player player)
    {
        var monsters = Monsters(player);
        return monsters.FirstOrDefault(m => m.Instance == _target) ?? monsters.FirstOrDefault();
    }

    private void ToggleFreeze(Player player)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster to freeze."); return; }
        _target = monster.Instance;
        if (_frozen.Remove(monster.Instance, out var before)) { monster.Frozen = before; Say($"{MonsterName(monster)} unfrozen."); }
        else { _frozen[monster.Instance] = monster.Frozen; monster.Frozen = true; Say($"{MonsterName(monster)} frozen."); }
    }

    private void SetTargetHealth(Player player, Func<float, float, float> rule, string verb)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster here."); return; }
        _target = monster.Instance;
        float health = SafeHealth(monster), max = monster.MaxHealth;
        var next = rule(health, max);
        if (!float.IsFinite(next) || !(health > 0) || !(max > 0)) { Say("Monster health unavailable."); return; }
        monster.Health = MathF.Min(next, max);
        Say($"{MonsterName(monster)} {verb}: {monster.Health / max * 100:0}% health.");
    }

    private void KillTarget(Player player)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster to kill."); return; }
        if (_frozen.Remove(monster.Instance, out var before)) monster.Frozen = before; // a frozen monster cannot die
        if (_speeds.Remove(monster.Instance, out var speed)) monster.Speed = speed;
        monster.Health = 0;
        Say($"Kill requested: {MonsterName(monster)} (health set to 0).");
    }

    private void CycleSlow() => SetSlow(ToolRules.NextSlow(_slow));

    private void SetSlow(float factor)
    {
        _slow = factor;
        if (_slow == 1) RestoreSpeeds();
        Say(_slow == 1 ? "Monster speed normal." : $"Monster slow motion x{_slow:0.##}.");
    }

    private void UpdateMonsters()
    {
        var present = Monster.GetAllMonsters().Where(m => m.Instance != 0).ToArray();
        var alive = present.Select(m => m.Instance).ToHashSet();
        foreach (var gone in _frozen.Keys.Where(k => !alive.Contains(k)).ToArray()) _frozen.Remove(gone);
        foreach (var gone in _speeds.Keys.Where(k => !alive.Contains(k)).ToArray()) _speeds.Remove(gone);
        if (_slow == 1) return;
        foreach (var monster in present)
        {
            if (!_speeds.TryGetValue(monster.Instance, out var normal))
            {
                normal = monster.Speed;
                if (!ToolRules.PlausibleSpeed(normal)) continue; // not a speed we understand: leave it alone
                _speeds[monster.Instance] = normal;
            }
            monster.Speed = normal * _slow;
        }
    }

    private void RestoreSpeeds()
    {
        foreach (var monster in Monster.GetAllMonsters())
            if (_speeds.TryGetValue(monster.Instance, out var normal)) monster.Speed = normal;
        _speeds.Clear();
    }

    private void RestoreMonsters()
    {
        foreach (var monster in Monster.GetAllMonsters())
            if (_frozen.TryGetValue(monster.Instance, out var before)) monster.Frozen = before;
        _frozen.Clear();
        RestoreSpeeds();
        _slow = 1;
    }

    public void OnMonsterDestroy(Monster monster)
    {
        lock (_gate) { _frozen.Remove(monster.Instance); _speeds.Remove(monster.Instance); if (_target == monster.Instance) _target = 0; }
    }
}
