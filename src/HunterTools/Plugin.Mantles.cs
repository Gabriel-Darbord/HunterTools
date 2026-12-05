using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Mantles and boosters (specialized tools). Layout from HunterPie-legacy
// (Apache-2.0; Player.cs GetPrimaryMantle/GetMantleTimers, Memory/Address.cs,
// address map MonsterHunterWorld.421631.map), expressed from the player object
// (the map's chains start at the pointer whose +0x50 is the player, the same
// base HunterTools' stamina uses at player+0x7630):
//   gear      = *(*(*(player+0xC0)+0x8)+0x78) + 0x2E8   equipped tool ids at +0x34, +0x38
//   equipment = *(*(*(player+0x80)+0x80)+0x18) + 0x460  per-id float tables, index = id*4:
//               cooldown left +0x99C, cooldown full +0x9EC, time left +0xA8C, time full +0xADC
// Tool ids are 0..21 (HunterPie's SpecializedToolType). Every value is read with
// ReadProcessMemory and checked first; a write happens only when the id is
// valid and the times are plausible (full 1 s..1 h, left between 0 and full).
// "No cooldown" sets the time left on cooldown to 0; "Never run out" keeps an
// active tool's time left at full. Neither is tried in game yet.
public sealed partial class Plugin
{
    private const int MaxToolId = 21;
    private bool _noToolCooldown, _endlessTools;
    private string _toolStatus = "";
    private int _toolErrors;

    private void ToggleToolCooldown() { _noToolCooldown = !_noToolCooldown; _toolErrors = 0; Say(_noToolCooldown ? "Mantle cooldowns off." : "Mantle cooldowns normal."); }
    private void ToggleEndlessTools() { _endlessTools = !_endlessTools; _toolErrors = 0; Say(_endlessTools ? "Mantles never run out." : "Mantle durations normal."); }

    private static bool TryChain(nint start, ReadOnlySpan<int> offsets, int last, out nint address)
    {
        address = start;
        foreach (var offset in offsets)
            if (!TryReadPointer(address + offset, out address)) return false;
        address += last;
        return true;
    }

    private static bool TryReadFloat(nint address, out float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        value = TryReadBytes(address, bytes) ? BitConverter.ToSingle(bytes) : float.NaN;
        return float.IsFinite(value);
    }

    private void UpdateTools(Player? player)
    {
        if (player is null || (!_noToolCooldown && !_endlessTools)) { _toolStatus = ""; return; }
        if (!TryChain(player.Instance, [0xC0, 0x8, 0x78], 0x2E8, out var gear) ||
            !TryChain(player.Instance, [0x80, 0x80, 0x18], 0x460, out var equipment))
        { ToolProblem("tool data not found"); return; }

        Span<byte> ids = stackalloc byte[8];
        if (!TryReadBytes(gear + 0x34, ids)) { ToolProblem("equipped tools not readable"); return; }
        var parts = new List<string>();
        foreach (var id in new[] { BitConverter.ToInt32(ids), BitConverter.ToInt32(ids[4..]) })
        {
            if (id < 0 || id > MaxToolId) continue;   // empty slot (-1) or unknown
            nint at = equipment + id * 4;
            if (!TryReadFloat(at + 0x99C, out var cooldown) || !TryReadFloat(at + 0x9EC, out var cooldownFull) ||
                !TryReadFloat(at + 0xA8C, out var time) || !TryReadFloat(at + 0xADC, out var timeFull) ||
                !ToolRules.PlausibleToolTime(cooldown, cooldownFull) || !ToolRules.PlausibleToolTime(time, timeFull))
            { ToolProblem($"tool {id}: values not as expected"); return; }
            if (_noToolCooldown && cooldown > 0) MemoryUtil.GetRef<float>(at + 0x99C) = 0;
            if (_endlessTools && time > 0 && time < timeFull) MemoryUtil.GetRef<float>(at + 0xA8C) = timeFull;
            parts.Add(time > 0 ? $"{ToolName(id)} active" : cooldown > 0 ? $"{ToolName(id)} {cooldown:0}s" : $"{ToolName(id)} ready");
        }
        _toolStatus = parts.Count == 0 ? "no tool equipped" : string.Join(", ", parts);
    }

    private void ToolProblem(string reason)
    {
        _toolStatus = reason;
        if (++_toolErrors < 120) return;   // two seconds of failures: give up instead of retrying forever
        _noToolCooldown = _endlessTools = false;
        Say($"Mantle options off: {reason}.");
        Log.Error($"[HunterTools] Mantle options turned off: {reason}");
    }

    private static string ToolName(int id) => id switch
    {
        0 => "Ghillie", 1 => "Temporal", 2 => "Health Booster", 3 => "Rocksteady", 4 => "Challenger", 5 => "Vitality",
        6 => "Fireproof", 7 => "Waterproof", 8 => "Iceproof", 9 => "Thunderproof", 10 => "Dragonproof", 11 => "Cleanser",
        12 => "Glider", 13 => "Evasion", 14 => "Impact", 15 => "Apothecary", 16 => "Immunity", 17 => "Affinity Booster",
        18 => "Bandit", 19 => "Assassin's Hood", 20 => "Mending", 21 => "Corrupted", _ => $"tool {id}",
    };
}
