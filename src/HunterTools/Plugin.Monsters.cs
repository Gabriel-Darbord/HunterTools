using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Monster controls on the selected target (Ctrl+N), or the nearest monster:
// - freeze: SharpPluginLoader's Model.Frozen (pauses all of the model's
//   processing, animations included; MonsterSpawner's pause uses it);
// - health: the SDK's Monster.Health. Writing 0 is how MonsterSpawner kills,
//   and its co-op lab traces show each such kill followed by the game's own
//   death and destruction callbacks;
// - speed (slow or fast): the SDK's Monster.Speed (1.0 is normal), applied to every
//   monster every frame and restored when switched off.
// All local: in co-op the host's game decides.
public sealed partial class Plugin
{
    private readonly Dictionary<nint, bool> _frozen = new();   // monster -> Frozen before we froze it
    private readonly Dictionary<nint, float> _speeds = new();  // monster -> Speed before we changed it
    private float _monsterSpeed = 1;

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
        RecTarget(monster);
        Rec("freeze " + OnOff(_frozen.ContainsKey(monster.Instance)));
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
        RecTarget(monster);
        Rec(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"health-percent {monster.Health / max * 100:0.#}"));
    }

    // Current and maximum health set to the numbers typed in the F9 menu.
    private void SetTargetHealthNumbers(Player player, float now, float max)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster here."); return; }
        if (!ToolRules.ValidHealthNumbers(now, max)) { Say($"Health numbers refused: current 1 to maximum, maximum 1 to {ToolRules.MaxHealthNumber:0}."); return; }
        if (!(monster.MaxHealth > 0)) { Say("Monster health unavailable."); return; }
        _target = monster.Instance;
        monster.MaxHealth = max;
        monster.Health = now;
        Say($"{MonsterName(monster)}: {now:0} / {max:0} health.");
        RecTarget(monster);
        Rec(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"health-numbers {now:0} {max:0}"));
    }

    private void KillTarget(Player player)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster to kill."); return; }
        if (_frozen.Remove(monster.Instance, out var before)) monster.Frozen = before; // a frozen monster cannot die
        if (_speeds.Remove(monster.Instance, out var speed)) monster.Speed = speed;
        monster.Health = 0;
        Say($"Kill requested: {MonsterName(monster)} (health set to 0).");
        RecTarget(monster);
        Rec("kill");
    }

    // Bullet time: every monster at x0.25 while you stay at your own speed;
    // switching it off returns to the monster speed set before.
    private float? _bulletTimeBefore;
    private bool BulletTime => _bulletTimeBefore is not null;

    private void ToggleBulletTime()
    {
        if (_bulletTimeBefore is { } before) { _bulletTimeBefore = null; SetMonsterSpeed(before); Say("Bullet time off."); }
        else { _bulletTimeBefore = _monsterSpeed; SetMonsterSpeed(.25f); Say("Bullet time: monsters x0.25."); }
        Rec("bullet-time " + OnOff(BulletTime));
    }

    private void ToggleFreezeAll(Player player)
    {
        var monsters = Monsters(player);
        if (monsters.Length == 0) { Say("No monster here."); return; }
        if (monsters.All(m => _frozen.ContainsKey(m.Instance)))
        {
            foreach (var m in monsters) if (_frozen.Remove(m.Instance, out var before)) m.Frozen = before;
            Say($"{monsters.Length} monsters unfrozen.");
            Rec("freeze-all off");
            return;
        }
        foreach (var m in monsters)
            if (!_frozen.ContainsKey(m.Instance)) { _frozen[m.Instance] = m.Frozen; m.Frozen = true; }
        Say($"{monsters.Length} monsters frozen.");
        Rec("freeze-all on");
    }

    private void KillAll(Player player)
    {
        var monsters = Monsters(player);
        if (monsters.Length == 0) { Say("No monster to kill."); return; }
        foreach (var m in monsters)
        {
            if (_frozen.Remove(m.Instance, out var before)) m.Frozen = before; // a frozen monster cannot die
            if (_speeds.Remove(m.Instance, out var speed)) m.Speed = speed;
            m.Health = 0;
        }
        Say($"Kill requested for {monsters.Length} monsters (health set to 0).");
        Rec("kill-all");
    }

    private void StepMonsterSpeed(int direction)
    {
        SetMonsterSpeed(ToolRules.StepSpeed(_monsterSpeed, direction));
        Rec(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"monster-speed {_monsterSpeed:0.###}"), true);
    }

    private void SetMonsterSpeed(float factor, bool say = true)
    {
        _monsterSpeed = factor;
        if (_monsterSpeed == 1) RestoreSpeeds();
        if (say) Say(_monsterSpeed == 1 ? "Monster speed normal." : $"Monster speed x{_monsterSpeed:0.##} ({(_monsterSpeed < 1 ? "slow" : "fast")}).");
    }

    private void UpdateMonsters()
    {
        var present = Monster.GetAllMonsters().Where(m => m.Instance != 0).ToArray();
        var alive = present.Select(m => m.Instance).ToHashSet();
        foreach (var gone in _frozen.Keys.Where(k => !alive.Contains(k)).ToArray()) _frozen.Remove(gone);
        foreach (var gone in _speeds.Keys.Where(k => !alive.Contains(k)).ToArray()) _speeds.Remove(gone);
        if (_monsterSpeed == 1) return;
        foreach (var monster in present)
        {
            if (!_speeds.TryGetValue(monster.Instance, out var normal))
            {
                normal = monster.Speed;
                if (!ToolRules.PlausibleSpeed(normal)) continue; // not a speed we understand: leave it alone
                _speeds[monster.Instance] = normal;
            }
            monster.Speed = normal * _monsterSpeed;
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
        _monsterSpeed = 1;
    }

    public void OnMonsterDestroy(Monster monster)
    {
        lock (_gate) { _frozen.Remove(monster.Instance); _speeds.Remove(monster.Instance); _lent.Remove(monster.Instance); if (_target == monster.Instance) _target = 0; }
    }
}
