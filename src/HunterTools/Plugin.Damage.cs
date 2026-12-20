using System.Diagnostics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Components;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;
using SharpPluginLoader.Core.Resources;
using SharpPluginLoader.Core.Resources.Collision;

namespace HunterTools;

// Damage tweaks (0.7.0): multipliers on the attack data of every hit, yours and
// the monsters'. Each hit the game can deal is an AttackParam in an attack
// resource (.atk) reached from an entity's collision component; the resource
// says whose hits it holds (AttackParamType Player/PlayerShell or
// Monster/MonsterShell). SharpPluginLoader 2.0.0 names the fields:
//   +0x20 Attack (the move's damage value), +0x24 FixedAttack, +0x28 PartBreakRate,
//   +0x38 ElementType, +0x44 AttackAttrDamage (element value of the hit),
//   +0x50..+0x74 status buildup (poison, deadly poison, paralysis, sleep, blast,
//   blastblight, stun, exhaust, bleed, effluvia).
// Reached through SPL's own layout: entity+0x6A8 collision component (Entity.
// CollisionComponent, also on weapons: Weapon.ObjCollisionComponent), its
// resources at +0xD0 (ObjCollision), attack resource at +0xB8.
// Resources are shared by every entity using them (all monsters of a species),
// so the original values are kept per AttackParam and every write is
// original x factor. A value that no longer equals our last write was changed
// by the game (reloaded): it becomes the new original. Only params reached
// from a live entity in this scan are touched; factors back to 1 restore them.
public sealed partial class Plugin
{
    private static readonly int[] DamageFields =
        [0x20, 0x24, 0x28, 0x44, 0x50, 0x54, 0x58, 0x5C, 0x60, 0x64, 0x68, 0x6C, 0x70, 0x74];
    private const int ElementField = 0x38, KnockbackField = 0xA0;
    // No knockback (0.15.0): monster hits do not move or knock down your hunter (ToolRules.NoKnockback).
    private volatile bool _noKnockback;
    // No afflictions (0.21.0): monster hits carry no ailment buildup (status and stun fields), and
    // ailment reactions that start anyway become idle (Plugin.Knockback, ToolRules.CancelsAffliction).
    private volatile bool _noAffliction;
    private enum Stat { Raw, Element, Status, Stun, PartBreak }

    private static Stat FieldStat(int offset) => offset switch
    {
        0x20 or 0x24 => Stat.Raw, 0x28 => Stat.PartBreak, 0x44 => Stat.Element,
        0x68 or 0x6C => Stat.Stun, _ => Stat.Status,
    };

    // [0..4] your hits, [5..9] monsters' hits on you; index = (int)Stat (+5).
    private readonly float[] _damageFactors = [1, 1, 1, 1, 1, 1, 1, 1, 1, 1];
    private volatile int _elementOverride = -1;  // -1: the move's own element
    // All damage (0.13.0): final health lost by monsters / by your hunter, through HealthGuard.
    private volatile float _dealtAll = 1, _takenAll = 1;
    private volatile bool _damageDirty;
    private volatile string _damageStatus = "";
    private long _damageNextScan;

    private sealed class ParamState
    {
        public float[] Original = new float[DamageFields.Length], Written = new float[DamageFields.Length];
        public uint ElementOriginal, ElementWritten, KnockOriginal, KnockWritten;
    }
    private readonly Dictionary<nint, ParamState> _params = new();

    private bool DamageChanged
    {
        get { for (int i = 0; i < _damageFactors.Length; i++) if (_damageFactors[i] != 1) return true; return _elementOverride >= 0 || _dealtAll != 1 || _takenAll != 1 || _noKnockback || _noAffliction || _hunterAilmentField >= 0; }
    }

    private void SetDamageFactor(bool incoming, Stat stat, float factor)
    {
        Volatile.Write(ref _damageFactors[(int)stat + (incoming ? 5 : 0)], ToolRules.DamageFactor(factor));
        _damageDirty = true;
    }

    private void ResetDamage()
    {
        for (int i = 0; i < _damageFactors.Length; i++) Volatile.Write(ref _damageFactors[i], 1);
        _elementOverride = -1;
        _hunterAilmentField = -1;
        _dealtAll = _takenAll = 1;
        _damageDirty = true;
    }

    private static IEnumerable<ObjCollision> Collisions(nint component)
    {
        if (component == 0) yield break;
        foreach (var collision in new CollisionComponent(component).Collisions) yield return collision;
    }

    private IEnumerable<(nint Component, bool Incoming)> DamageSources(Player? player)
    {
        if (player is not null)
        {
            yield return (MemoryUtil.Read<nint>(player.Instance + 0x6A8), false);
            if (player.CurrentWeapon is { Instance: not 0 } weapon) yield return (MemoryUtil.Read<nint>(weapon.Instance + 0x6A8), false);
        }
        foreach (var monster in Monster.GetAllMonsters())
            if (monster.Instance != 0) yield return (MemoryUtil.Read<nint>(monster.Instance + 0x6A8), true);
        foreach (var small in SmallMonsterCollisions()) yield return (small, true);   // 0.21.0 (Plugin.SmallMonsters)
    }

    // Game thread: once a second, or at once after a slider moved.
    private void UpdateDamage(Player? player)
    {
        var now = Stopwatch.GetTimestamp();
        bool dirty = _damageDirty;
        if (!dirty && now < _damageNextScan) return;
        _damageNextScan = now + Stopwatch.Frequency;
        _damageDirty = false;
        if (!DamageChanged && _params.Count == 0) { _damageStatus = ""; return; }

        int yours = 0, theirs = 0, shells = 0;
        var seen = new HashSet<nint>();
        void Scan(AttackParamResource? resource, bool incoming, bool shell)
        {
            if (resource is null || resource.Instance == 0) return;
            var type = resource.Type;
            bool monsterHits = type is AttackParamType.Monster or AttackParamType.MonsterShell;
            bool hunterHits = type is AttackParamType.Player or AttackParamType.PlayerShell;
            if (!(incoming ? monsterHits : hunterHits)) return;
            var list = resource.AttackParams;
            uint length = list.Length;
            if (length > 4096) return;
            for (int i = 0; i < length; i++)
            {
                var param = list[i];
                if (param is null || param.Instance == 0 || !seen.Add(param.Instance)) continue;
                if (!ApplyDamage(param.Instance, incoming)) continue;
                if (incoming) theirs++; else yours++;
                if (shell) shells++;
            }
        }
        foreach (var (component, incoming) in DamageSources(player))
            foreach (var collision in Collisions(component))
                Scan(collision.AttackParam, incoming, false);
        foreach (var (resource, incoming) in ShellAttacks(player)) Scan(resource, incoming, true);
        if (dirty && DamageChanged) Log.Info($"[HunterTools] Damage scan: {yours} of your hits, {theirs} monster hits adjusted, {shells} of them shots and projectiles (attack data of your hunter, your weapon, {Monster.GetAllMonsters().Count()} large and {_smallMonsters} small monsters, and {_shellAttackFiles} shell attack files).");
        // Params no longer reachable: forget them (their resource may be gone).
        foreach (var gone in _params.Keys.Where(k => !seen.Contains(k)).ToArray()) _params.Remove(gone);
        _damageStatus = DamageChanged ? $"{yours} of your hits, {theirs} monster hits adjusted" : "";
    }

    private bool ApplyDamage(nint param, bool incoming)
    {
        bool changed = DamageChanged;
        var state = _params.GetValueOrDefault(param);
        if (state is null)
        {
            if (!changed) return false;
            state = new ParamState();
            for (int f = 0; f < DamageFields.Length; f++)
                state.Original[f] = state.Written[f] = float.NaN;
            state.ElementOriginal = state.ElementWritten = state.KnockOriginal = state.KnockWritten = uint.MaxValue;
            _params[param] = state;
        }
        bool any = false;
        for (int f = 0; f < DamageFields.Length; f++)
        {
            ref float value = ref MemoryUtil.GetRef<float>(param + DamageFields[f]);
            if (value != state.Written[f]) state.Original[f] = value;   // new, or changed by the game
            float factor = Volatile.Read(ref _damageFactors[(int)FieldStat(DamageFields[f]) + (incoming ? 5 : 0)]);
            float wanted = ToolRules.ScaleDamage(state.Original[f], factor);
            if (incoming && _noAffliction && FieldStat(DamageFields[f]) is Stat.Status or Stat.Stun) { wanted = 0; factor = 0; }
            if (incoming && DamageFields[f] == _hunterAilmentField) { wanted = MathF.Max(wanted, HunterAilmentBuildup); factor = 0; }   // any value != 1: counts as changed
            value = state.Written[f] = wanted;
            any |= factor != 1;
        }
        ref uint element = ref MemoryUtil.GetRef<uint>(param + ElementField);
        if (element != state.ElementWritten) state.ElementOriginal = element;
        // 0.21.3: fireblight came through No afflictions (user, 2026-12-20): blights
        // come from the hit's element, not from the status fields. With No
        // afflictions, monster hits have no element (0 = none in SPL's ElementType),
        // so no fire, water, thunder, ice or dragon blight; their raw damage stays.
        int forced = incoming ? (_noAffliction ? 0 : -1) : _elementOverride;
        element = state.ElementWritten = forced is >= 0 and <= 5 ? (uint)forced : state.ElementOriginal;
        any |= forced >= 0;
        ref uint knock = ref MemoryUtil.GetRef<uint>(param + KnockbackField);
        if (knock != state.KnockWritten) state.KnockOriginal = knock;
        bool noKnock = incoming && _noKnockback;
        knock = state.KnockWritten = noKnock ? ToolRules.NoKnockback(state.KnockOriginal) : state.KnockOriginal;
        any |= noKnock;
        if (!changed) _params.Remove(param);   // restored: stop tracking
        return any;
    }

    // Monster hits give me (0.18.2): every monster hit and projectile carries a
    // large buildup of one ailment (the status fields above), so the next hit
    // that lands gives it to your hunter through the game's own rules.
    private static readonly int[] HunterAilmentFields = [0x50, 0x58, 0x5C, 0x68, 0x60, 0x70];
    private static readonly string[] HunterAilmentChoices = ["nothing extra", "poison", "paralysis", "sleep", "stun", "blast", "bleeding"];
    private const float HunterAilmentBuildup = 1000;
    private volatile int _hunterAilmentField = -1;

    private void SetHunterAilment(int field)
    {
        _hunterAilmentField = field;
        if (field >= 0 && _noAffliction) { _noAffliction = false; Rec("no-affliction off"); }   // asking for an ailment ends No afflictions
        _damageDirty = true;
        int at = Array.IndexOf(HunterAilmentFields, field);
        Rec("hits-give " + HunterAilmentChoices[at + 1]);
        Say(at < 0 ? "Monster hits: their own ailments." : $"Monster hits now give you {HunterAilmentChoices[at + 1]} (the next one that lands).");
    }

    private string DamageSummary()
    {
        var parts = new List<string>();
        if (Array.IndexOf(HunterAilmentFields, _hunterAilmentField) is var given and >= 0) parts.Add($"hits give {HunterAilmentChoices[given + 1]}");
        if (_noKnockback) parts.Add("no knockback");
        if (_noAffliction) parts.Add("no afflictions");
        if (_dealtAll != 1) parts.Add($"all dealt x{_dealtAll:0.##}");
        if (_takenAll != 1) parts.Add($"all taken x{_takenAll:0.##}");
        string[] names = ["raw", "element", "status", "stun", "breaks"];
        for (int i = 0; i < 5; i++)
        {
            float mine = Volatile.Read(ref _damageFactors[i]), theirs = Volatile.Read(ref _damageFactors[i + 5]);
            if (mine != 1) parts.Add($"{names[i]} x{mine:0.##}");
            if (i < 4 && theirs != 1) parts.Add($"taken {names[i]} x{theirs:0.##}");
        }
        if (_elementOverride >= 0) parts.Add($"element {ElementChoices[_elementOverride + 1]}");
        return string.Join(", ", parts);
    }

    private void ToggleNoKnockback()
    {
        _noKnockback = !_noKnockback;
        _damageDirty = true;
        Say(_noKnockback ? "No knockback: monster hits no longer flinch, trip, launch or push you (grabs still hold)." : "Knockback normal.");
        Rec("no-knockback " + OnOff(_noKnockback));
    }

    private void ToggleNoAffliction()
    {
        _noAffliction = !_noAffliction;
        if (_noAffliction && _hunterAilmentField >= 0) { _hunterAilmentField = -1; Rec("hits-give nothing extra"); }
        _damageDirty = true;
        Say(_noAffliction ? "No afflictions: monster hits give no poison, paralysis, sleep, stun, blast, bleeding, effluvia or blights (their element is removed)." : "Afflictions normal.");
        Rec("no-affliction " + OnOff(_noAffliction));
    }

    private void RestoreDamage(Player? player)
    {
        _noKnockback = _noAffliction = false;
        ResetDamage();
        try { _damageNextScan = 0; UpdateDamage(player); }
        catch (Exception error) { Log.Error($"[HunterTools] Damage values not restored: {error.Message}"); }
        _params.Clear();
    }
}
