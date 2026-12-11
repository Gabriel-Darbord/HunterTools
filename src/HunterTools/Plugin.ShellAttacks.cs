using System.Collections.Concurrent;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Resources;
using SharpPluginLoader.Core.Resources.Collision;

namespace HunterTools;

// Shell attack data (0.17.0). The damage scan (Plugin.Damage) reaches attack
// data through the collision components of your hunter, your weapon and the
// monsters, which hold melee hits only: bowgun and bow shots, slinger and
// gunlance shells, and the monsters' projectiles (fireballs...) live in the
// attack data of the shells, which no entity holds while it is idle. So every
// attack resource the game loads (rAttackParam, through SharpPluginLoader's
// resource hook, any thread) is kept here with a reference of our own, and the
// scan adds those of type PlayerShell (your hits) and MonsterShell (hits on
// you). A resource only we still hold (reference count 1: its shells are gone)
// is let go, so it can unload. Kept at most MaxShellAttacks at a time.
public sealed partial class Plugin
{
    private const int MaxShellAttacks = 4096;
    private readonly ConcurrentDictionary<nint, (AttackParamResource Resource, string Path)> _shellAttacks = new();
    private int _shellLogs, _tableLogs;

    public void OnResourceLoad(Resource? resource, MtDti dti, string path, LoadFlags flags)
    {
        if (resource is null || resource.Instance == 0 || _shellAttacks.Count >= MaxShellAttacks) return;
        try
        {
            var name = dti.Name;
            // Research for no recoil (bowgun ammo tables): where the shell table loads. Read only.
            if (name == "rShellTable" && path.Replace('/', '\\').Equals(@"common\equip\shell_table", StringComparison.OrdinalIgnoreCase))
            {
                if (_shellTable?.Instance != resource.Instance) _shellTable = new Resource(resource.Instance);   // our own reference
                if (Interlocked.Increment(ref _tableLogs) <= 4) Log.Info($"[HunterTools] Ammo table loaded: {path}.");
            }
            if (name != "rAttackParam" || _shellAttacks.ContainsKey(resource.Instance)) return;
            _shellAttacks.TryAdd(resource.Instance, (new AttackParamResource(resource.Instance), path));   // our own reference
        }
        catch (Exception error) { if (Interlocked.Increment(ref _shellLogs) <= 5) Log.Error($"[HunterTools] Shell attack data not kept: {error.Message}"); }
    }

    // Game thread, from the damage scan: the shell attack resources still in use,
    // with whose hits they are. Others are let go.
    private IEnumerable<(AttackParamResource Resource, bool Incoming)> ShellAttacks()
    {
        foreach (var (instance, (resource, path)) in _shellAttacks)
        {
            var type = resource.Type;
            // Default (0) may be a resource still loading: kept until its type is known.
            bool known = type is AttackParamType.Player or AttackParamType.Monster or AttackParamType.PlayerShell or AttackParamType.MonsterShell
                or AttackParamType.Palico or AttackParamType.PalicoShell;
            if (resource.RefCount <= 1 || known && type is not (AttackParamType.PlayerShell or AttackParamType.MonsterShell))
            {
                if (_shellAttacks.TryRemove(instance, out var gone)) { gone.Resource.Release(); GC.SuppressFinalize(gone.Resource); }
                continue;
            }
            if (type is AttackParamType.PlayerShell or AttackParamType.MonsterShell)
            {
                if (Interlocked.Increment(ref _shellLogs) <= 12) Log.Info($"[HunterTools] Shell attack data: {path} ({type}, {resource.AttackParams.Length} hits).");
                yield return (resource, type == AttackParamType.MonsterShell);
            }
        }
    }
}
