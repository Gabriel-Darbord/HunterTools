using System.Diagnostics;
using System.Numerics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;
using SharpPluginLoader.Core.Resources;

namespace HunterTools;

// Monster weapons (experimental, 0.6.0): the target monster fires the shells
// (projectiles and blasts: gunlance shells and Wyvern's Fire, bowgun ammo, bow
// arrows, phial bursts...) of the weapon your hunter holds.
//
// Only SharpPluginLoader 2.0.0's own API and layout, no address of ours:
//   - the weapon's shell list (rShellParamList, a .shll file) is found the way
//     SPL's Player.CreateShell finds it: melee weapons at CurrentWeapon+0x1D90,
//     bow and bowguns in the hunter's own shll array (entity+0x56E8, slot 0);
//   - "monster" owner: the list is put in a free slot of the monster's shll
//     array (8 slots at entity+0x56E8) with Entity.RegisterShll, which adds a
//     reference, and fired with Entity.CreateShell, the call monsters use for
//     their own fireballs: the shell belongs to the monster;
//   - "hunter" owner: Player.CreateShell fires it as yours, from the monster.
// The list's type is checked (DTI rShellParamList), the shell index against its
// count, and the shell itself through ShellParamList.GetShell before any call.
// Whether a hunter shell owned by a monster can hurt you, and whether the game
// accepts it at all, is the experiment: not tried in game yet. Solo only.
public sealed partial class Plugin
{
    private const int ShllSlots = 8, ShllArrayOffset = 0x56E8, MaxShells = 1024;
    private enum WeaponOwner { Monster, Hunter }
    private enum WeaponAim { AtHunter, Ahead }

    private volatile int _weaponShell;
    private volatile WeaponOwner _weaponOwner = WeaponOwner.Monster;
    private volatile WeaponAim _weaponAim = WeaponAim.AtHunter;
    private volatile float _weaponHeight = 200, _weaponAhead = 300, _weaponInterval = 2;
    private volatile bool _weaponAuto;
    private volatile string _weaponStatus = "";
    private volatile int _weaponShellCount;
    private long _weaponNext;
    // monster -> (slot, shell list) we registered there
    private readonly Dictionary<nint, (int Slot, nint Shll)> _lent = new();

    private static string WeaponName(WeaponType type) => type switch
    {
        WeaponType.GreatSword => "Great Sword", WeaponType.SwordAndShield => "Sword and Shield",
        WeaponType.DualBlades => "Dual Blades", WeaponType.LongSword => "Long Sword",
        WeaponType.HuntingHorn => "Hunting Horn", WeaponType.GunLance => "Gunlance",
        WeaponType.SwitchAxe => "Switch Axe", WeaponType.ChargeBlade => "Charge Blade",
        WeaponType.InsectGlaive => "Insect Glaive", WeaponType.HeavyBowgun => "Heavy Bowgun",
        WeaponType.LightBowgun => "Light Bowgun", _ => type.ToString(),
    };

    // The shell list of the weapon in hand, checked, or null with a reason.
    private static ShellParamList? WeaponShells(Player player, out string reason)
    {
        var type = player.CurrentWeaponType;
        if (type == WeaponType.None || (int)type > (int)WeaponType.LightBowgun) { reason = "no weapon"; return null; }
        ShellParamList? list;
        if (type < WeaponType.Bow)
        {
            var weapon = player.CurrentWeapon;
            list = weapon is null ? null : weapon.GetObject<ShellParamList>(0x1D90);
        }
        else list = player.GetObject<ShellParamList>(ShllArrayOffset);
        if (list is null || list.Instance == 0) { reason = $"{WeaponName(type)}: no shell list"; return null; }
        if (!list.Is("rShellParamList")) { reason = $"{WeaponName(type)}: not a shell list"; return null; }
        var count = list.ShellCount;
        if (count <= 0 || count > MaxShells) { reason = $"{WeaponName(type)}: {count} shells"; return null; }
        reason = "";
        return list;
    }

    private static nint ShllSlot(Entity entity, int slot) => MemoryUtil.Read<nint>(entity.Instance + ShllArrayOffset + slot * 8);

    // Slot of the monster's shll array holding this list, registering it in a free slot if needed.
    private int LendShells(Monster monster, ShellParamList list)
    {
        if (_lent.TryGetValue(monster.Instance, out var lent) && ShllSlot(monster, lent.Slot) == lent.Shll)
        {
            if (lent.Shll == list.Instance) return lent.Slot;
            // Weapon changed: swap our list in the same slot (force releases the old one).
            if (!monster.RegisterShll(list, lent.Slot, true)) return -1;
            _lent[monster.Instance] = (lent.Slot, list.Instance);
            return lent.Slot;
        }
        for (int slot = 0; slot < ShllSlots; slot++)
            if (ShllSlot(monster, slot) == list.Instance) { _lent[monster.Instance] = (slot, list.Instance); return slot; }
        for (int slot = 0; slot < ShllSlots; slot++)
            if (ShllSlot(monster, slot) == 0)
            {
                if (!monster.RegisterShll(list, slot)) return -1;
                _lent[monster.Instance] = (slot, list.Instance);
                return slot;
            }
        return -1;
    }

    // Takes our lists back out of the monsters still alive (unload).
    private void ReturnShells()
    {
        var alive = Monster.GetAllMonsters().Where(m => m.Instance != 0).ToDictionary(m => m.Instance);
        foreach (var (instance, lent) in _lent)
        {
            if (!alive.TryGetValue(instance, out var monster) || ShllSlot(monster, lent.Slot) != lent.Shll) continue;
            MemoryUtil.GetRef<nint>(monster.Instance + ShllArrayOffset + lent.Slot * 8) = 0;
            new ShellParamList(lent.Shll).Release();
        }
        _lent.Clear();
    }

    private void FireMonsterWeapon(Player player)
    {
        var monster = TargetMonster(player);
        if (monster is null || SafeHealth(monster) <= 0) { WeaponProblem("no living monster"); return; }
        var list = WeaponShells(player, out var reason);
        if (list is null) { WeaponProblem(reason); return; }
        int count = list.ShellCount, index = _weaponShell;
        _weaponShellCount = count;
        if (index < 0 || index >= count) { WeaponProblem($"shell {index} of {count}"); return; }
        var shell = list.GetShell((uint)index);
        if (shell is null || shell.Instance == 0) { WeaponProblem($"shell {index} is empty"); return; }

        var forward = monster.Forward;
        if (!FlightRules.Finite(forward) || forward.LengthSquared() < .01f) forward = Vector3.UnitZ;
        forward = Vector3.Normalize(forward);
        var origin = monster.Position + Vector3.UnitY * _weaponHeight + forward * _weaponAhead;
        var target = _weaponAim == WeaponAim.AtHunter ? player.Position + Vector3.UnitY * 100 : origin + forward * 5000;
        if (!FlightRules.Finite(origin) || !FlightRules.Finite(target)) { WeaponProblem("position unavailable"); return; }

        var name = $"{WeaponName(player.CurrentWeaponType)} shell {index}";
        if (_weaponOwner == WeaponOwner.Hunter)
        {
            player.CreateShell(shell, target, origin);
            _weaponStatus = $"{MonsterName(monster)} fired your {name}";
        }
        else
        {
            int slot = LendShells(monster, list);
            if (slot < 0) { WeaponProblem($"{MonsterName(monster)} has no free shell slot"); return; }
            monster.CreateShell(slot, index, target, origin);
            _weaponStatus = $"{MonsterName(monster)} fired {name} (its slot {slot})";
        }
        Log.Info($"[HunterTools] Monster weapon: {_weaponStatus}, owner {_weaponOwner}, list {list.FilePath}");
    }

    private void WeaponProblem(string reason)
    {
        _weaponStatus = reason;
        if (_weaponAuto) { _weaponAuto = false; Say($"Monster weapon auto-fire off: {reason}."); }
        else Say($"Monster weapon: {reason}.");
    }

    private void ToggleWeaponAuto()
    {
        _weaponAuto = !_weaponAuto;
        _weaponNext = 0;
        Say(_weaponAuto ? $"Monster weapon auto-fire every {_weaponInterval:0.#} s." : "Monster weapon auto-fire off.");
    }

    private void UpdateMonsterWeapons(Player player)
    {
        if (WeaponShells(player, out _) is { } list) _weaponShellCount = list.ShellCount;
        if (!_weaponAuto) return;
        var now = Stopwatch.GetTimestamp();
        if (now < _weaponNext) return;
        _weaponNext = now + (long)(Math.Clamp(_weaponInterval, .2f, 30) * Stopwatch.Frequency);
        FireWeaponSafely(player);
    }

    private void FireWeaponSafely(Player player)
    {
        try { FireMonsterWeapon(player); }
        catch (Exception error) { WeaponProblem(error.Message); Log.Error($"[HunterTools] Monster weapon failed: {error}"); }
    }
}
