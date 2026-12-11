using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Resources;
using SharpPluginLoader.Core.Resources.Collision;

namespace HunterTools;

// Shell attack data (0.17.0). The damage scan (Plugin.Damage) reaches attack
// data through the collision components of your hunter, your weapon and the
// monsters, which hold melee hits only: bowgun and bow shots, slinger and
// gunlance shells, and the monsters' projectiles live in the attack data of
// the shells. Read in the running game on 2026-12-11: each shell of a shell
// list (rShellParamList: count +0xB0, entries of 0x10 from +0xA8, shell at +8)
// points at +0x198 to its collision resource (rObjCollision, the hunter's:
// hm\common\shell\collision\object, attack data of type PlayerShell, 97 hits),
// whose attack data is at +0xB8 as for entities. The lists: the 8 slots of each
// entity's shll array (entity+0x56E8) and a melee weapon's list (+0x1D90). A
// pointer is used only if its object has the vtable of a collision resource
// the entity's own collision component holds (checked each scan, no address
// written down), and the attack data's type must be a shell type.
// (Catching rAttackParam loads through SharpPluginLoader's resource hook, tried
// first, saw none: shells load theirs another way.)
public sealed partial class Plugin
{
    private const int ShellCollision = 0x198, MaxShellsPerList = 1024;
    private int _shellLogs, _tableLogs;
    private int _shellAttackFiles;

    public void OnResourceLoad(Resource? resource, MtDti dti, string path, LoadFlags flags)
    {
        if (resource is null || resource.Instance == 0) return;
        try
        {
            var name = dti.Name;
            // Research for no recoil (bowgun ammo tables): where the shell table loads. Read only.
            if (name == "rShellTable" && path.Replace('/', '\\').Equals(@"common\equip\shell_table", StringComparison.OrdinalIgnoreCase))
            {
                if (_shellTable?.Instance != resource.Instance) _shellTable = new Resource(resource.Instance);   // our own reference
                if (Interlocked.Increment(ref _tableLogs) <= 4) Log.Info($"[HunterTools] Ammo table loaded: {path}.");
            }
        }
        catch (Exception error) { if (Interlocked.Increment(ref _shellLogs) <= 5) Log.Error($"[HunterTools] Ammo table not kept: {error.Message}"); }
    }

    // Game thread, from the damage scan: attack data of the shells of your hunter
    // (incoming false) and of the monsters (incoming true).
    private IEnumerable<(AttackParamResource Resource, bool Incoming)> ShellAttacks(Player? player)
    {
        var seen = new HashSet<nint>();
        var found = new List<(AttackParamResource, bool)>();
        void FromEntity(nint entity, bool incoming, nint extraList)
        {
            if (entity == 0 || !TryReadPointer(entity + 0x6A8, out var component) || component == 0) return;
            var vtables = new HashSet<nint>();
            for (int i = 0; i < 8; i++)
                if (TryReadPointer(component + 0xD0 + i * 8, out var res) && res != 0 && TryReadPointer(res, out var vt) && vt != 0) vtables.Add(vt);
            if (vtables.Count == 0) return;
            var lists = new List<nint>();
            for (int i = 0; i < 8; i++) if (TryReadPointer(entity + 0x56E8 + i * 8, out var list) && list != 0) lists.Add(list);
            if (extraList != 0) lists.Add(extraList);
            foreach (var list in lists)
            {
                Span<byte> head = stackalloc byte[0x10];
                if (!TryReadBytes(list + 0xA8, head)) continue;
                var begin = (nint)BitConverter.ToInt64(head);
                int count = BitConverter.ToInt32(head[8..]);
                if (begin == 0 || count is <= 0 or > MaxShellsPerList) continue;
                var entries = new byte[count * 0x10];
                if (!TryReadBytes(begin, entries)) continue;
                for (int s = 0; s < count; s++)
                {
                    var shell = (nint)BitConverter.ToInt64(entries, s * 0x10 + 8);
                    if (shell == 0 || !TryReadPointer(shell + ShellCollision, out var collision) || collision == 0 || !seen.Add(collision)) continue;
                    if (!TryReadPointer(collision, out var vt) || !vtables.Contains(vt)) continue;
                    if (!TryReadPointer(collision + 0xB8, out var attack) || attack == 0) continue;
                    var resource = new AttackParamResource { Instance = attack };   // weak: no reference taken
                    var type = resource.Type;
                    if (type is not (AttackParamType.PlayerShell or AttackParamType.MonsterShell)) continue;
                    if (Interlocked.Increment(ref _shellLogs) <= 8) Log.Info($"[HunterTools] Shell attack data: {resource.FilePath} ({type}, {resource.AttackParams.Length} hits).");
                    found.Add((resource, type == AttackParamType.MonsterShell));
                }
            }
        }
        if (player is not null)
        {
            nint weaponList = 0;
            if (player.CurrentWeapon is { Instance: not 0 } weapon) TryReadPointer(weapon.Instance + 0x1D90, out weaponList);
            FromEntity(player.Instance, false, weaponList);
        }
        foreach (var monster in Monster.GetAllMonsters()) FromEntity(monster.Instance, true, 0);
        _shellAttackFiles = found.Count;
        return found;
    }
}
