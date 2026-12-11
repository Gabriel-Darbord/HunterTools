using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Memory;
using SharpPluginLoader.Core.Resources;

namespace HunterTools;

// No recoil and Fast reload (0.17.0): the game's bowgun ammo table
// (common\equip\shell_table, rShellTable), read in the running game on
// 2026-12-11: an MtArray at +0xB0 (count +0xB8, element pointers +0xC8) of 198
// tables, one per bowgun ammo sheet; each table holds, after its vtable, three
// arrays of 39 bytes, one byte per ammo type: clip size (+0x8, matched the
// equipped bowgun's clip sizes exactly), recoil id (+0x2F) and reload id
// (+0x56). What the ids mean comes from MHW-Editor's shell table lookups
// (Synthlight/MHW-Editor, Structs/Weapons/ShellTable.cs): ToolRules.RecoilKind and
// ToolRules.ReloadRank. Only ids the game already uses for the same ammo type
// on some bowgun are ever written: for each ammo type, the lowest recoil
// of the same kind (normal, cluster, rapid fire) and the fastest reload seen
// in the table. Auto-reload, Wyvern and sticky rapid fire keep their ids, and
// an ammo type with an unknown id anywhere in the table is not touched. The
// original bytes are kept and written back when the option is turned off.
public sealed partial class Plugin
{
    // The last five ammo types (Iceborne's special ammo) hold other numbers in the
    // clip array (up to 30, seen in game on 2026-12-11): never checked or changed.
    private const int EditedAmmoTypes = 34;
    private const int ShellTableList = 0xB0, AmmoTypes = 39, ClipArray = 0x8, RecoilArray = 0x2F, ReloadArray = 0x56, MaxShellTables = 1024;
    private volatile Resource? _shellTable;
    private volatile bool _noRecoil, _fastReload;
    private bool _tableApplied, _tableAppliedRecoil, _tableAppliedReload;
    private nint _tableAppliedTo;
    private readonly Dictionary<nint, byte[]> _tableOriginals = new();
    private volatile string _tableStatus = "";

    private void ToggleNoRecoil() { _noRecoil = !_noRecoil; Say(_noRecoil ? "No recoil: every ammo at its lowest recoil (re-equip the bowgun if a shot still kicks)." : "Recoil normal."); }
    private void ToggleFastReload() { _fastReload = !_fastReload; Say(_fastReload ? "Fast reload: every ammo at its fastest reload." : "Reload normal."); }

    // Game thread.
    private void UpdateShellTable()
    {
        var table = _shellTable;
        bool want = _noRecoil || _fastReload;
        if (_tableApplied && (table is null || table.Instance != _tableAppliedTo || _tableAppliedRecoil != _noRecoil || _tableAppliedReload != _fastReload))
            RestoreShellTable();
        if (!want || _tableApplied) return;
        if (table is null || table.Instance == 0) { _tableStatus = "ammo table not loaded yet"; return; }
        if (!TryReadTables(table.Instance, out var entries, out var problem))
        {
            _tableStatus = problem;
            _noRecoil = _fastReload = false;
            Say($"No recoil / fast reload off: {problem}.");
            Log.Error($"[HunterTools] Ammo table refused: {problem}");
            return;
        }
        var originals = entries.Select(e => e.Bytes).ToArray();
        int changed = 0;
        for (int slot = 0; slot < EditedAmmoTypes; slot++)
        {
            var recoils = originals.Where(b => b[ClipArray + slot] > 0).Select(b => b[RecoilArray + slot]).ToArray();
            var reloads = originals.Where(b => b[ClipArray + slot] > 0).Select(b => b[ReloadArray + slot]).ToArray();
            bool reloadKnown = reloads.Length > 0 && reloads.All(r => ToolRules.ReloadRank(r) is not null);
            bool recoilKnown = recoils.Length > 0 && recoils.All(r => ToolRules.KnownRecoil(r));
            for (int i = 0; i < entries.Length; i++)
            {
                var (address, bytes) = entries[i];
                if (bytes[ClipArray + slot] == 0) continue;
                byte recoil = bytes[RecoilArray + slot], reload = bytes[ReloadArray + slot];
                byte newRecoil = _noRecoil && recoilKnown ? ToolRules.LowestRecoil(recoil, recoils) : recoil;
                byte newReload = _fastReload && reloadKnown ? ToolRules.FastestReload(reload, reloads) : reload;
                if (newRecoil == recoil && newReload == reload) continue;
                _tableOriginals.TryAdd(address, bytes);
                if (newRecoil != recoil) MemoryUtil.GetRef<byte>(address + RecoilArray + slot) = newRecoil;
                if (newReload != reload) MemoryUtil.GetRef<byte>(address + ReloadArray + slot) = newReload;
                changed++;
            }
        }
        _tableApplied = true; _tableAppliedTo = table.Instance; _tableAppliedRecoil = _noRecoil; _tableAppliedReload = _fastReload;
        _tableStatus = $"{changed} ammo entries changed in {entries.Length} ammo sheets";
        Log.Info($"[HunterTools] Ammo table: {_tableStatus} ({(_noRecoil ? "lowest recoil" : "")}{(_noRecoil && _fastReload ? ", " : "")}{(_fastReload ? "fastest reload" : "")}).");
    }

    private void RestoreShellTable()
    {
        foreach (var (address, bytes) in _tableOriginals)
            for (int slot = 0; slot < AmmoTypes; slot++)
            {
                MemoryUtil.GetRef<byte>(address + RecoilArray + slot) = bytes[RecoilArray + slot];
                MemoryUtil.GetRef<byte>(address + ReloadArray + slot) = bytes[ReloadArray + slot];
            }
        _tableOriginals.Clear();
        _tableApplied = false; _tableAppliedTo = 0; _tableStatus = "";
    }

    // Checked read of every ammo sheet; nothing is written unless all look as expected.
    private static bool TryReadTables(nint table, out (nint Address, byte[] Bytes)[] entries, out string problem)
    {
        entries = []; problem = "";
        Span<byte> header = stackalloc byte[0x20];
        if (!TryReadBytes(table + ShellTableList, header)) { problem = "ammo table not readable"; return false; }
        uint count = BitConverter.ToUInt32(header[0x8..]);
        var data = (nint)BitConverter.ToInt64(header[0x18..]);
        if (count is 0 or > MaxShellTables || data == 0) { problem = $"ammo table holds {count} sheets"; return false; }
        var pointers = new byte[count * 8];
        if (!TryReadBytes(data, pointers)) { problem = "ammo sheets not readable"; return false; }
        var list = new List<(nint, byte[])>();
        nint vtable = 0;
        for (int i = 0; i < count; i++)
        {
            var address = (nint)BitConverter.ToInt64(pointers, i * 8);
            var bytes = new byte[ReloadArray + AmmoTypes];
            if (address == 0 || !TryReadBytes(address, bytes)) { problem = $"ammo sheet {i} not readable"; return false; }
            var v = (nint)BitConverter.ToInt64(bytes, 0);
            if (vtable == 0) vtable = v;
            if (v != vtable) { problem = $"ammo sheet {i} of another type"; return false; }
            for (int slot = 0; slot < EditedAmmoTypes; slot++)
                if (bytes[ClipArray + slot] > 15) { problem = $"ammo sheet {i}: clip {bytes[ClipArray + slot]} unexpected"; return false; }
            list.Add((address, bytes));
        }
        entries = list.ToArray();
        return true;
    }
}
