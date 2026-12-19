using System.Diagnostics;
using ImGuiNET;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Monster parts (0.21.0): weaken parts so the next hit breaks, flinches or cuts
// them, and show the target's wounds. Layout from HunterPie legacy
// (MIT, (c) 2020 Haato; read, not copied), checked live on 2026-12-19 on a
// Beotodus whose head the user wounded and then broke:
//   monster+0x1D058 -> parts block; block+0 points back to the monster.
//   Flinch parts: block+0x40, 0x1F8 apart. Break parts ("removable" in HunterPie:
//   breaks and the tail cut): from block+0x1FC8, 0x78 apart, with an 8-byte gap
//   now and then. Each starts with its class's vtable (one for all flinch parts,
//   another for all break parts, both inside the game's image); max health +0xC,
//   health +0x10, times emptied +0x18. The game holds an emptied part at 1 health
//   until the hit that breaks it, flinches the monster or cuts it; then the part
//   refills and its count goes up (a break may need the part emptied twice).
//   Wounds (read only): 10 slots at monster+0x1C458, 0x40 apart: timer +0x8
//   counting up to +0xC (174 s seen), wound id +0x30 (-1 = free). Writing an id
//   and a timer into a free slot (what a clutch-claw wound changed there) opened
//   nothing on a Banbaro (2026-12-19): its timer never ran and the part stayed as
//   it was, so the wound itself starts elsewhere. Opening wounds is left for later.
public sealed partial class Plugin
{
    private const int PartsPointer = 0x1D058, FlinchParts = 0x40, FlinchPartSize = 0x1F8, BreakParts = 0x1FC8, BreakPartSize = 0x78;
    private const int PartMax = 0xC, PartHealth = 0x10, PartCount = 0x18, MaxFlinchParts = 16, MaxBreakParts = 32;
    private const int WoundSlots = 0x1C458, WoundSlotSize = 0x40, WoundSlotCount = 10, WoundTimer = 0x8, WoundLength = 0xC, WoundId = 0x30;

    private readonly record struct PartRow(int Index, bool Break, float Health, float Max, int Count);
    private volatile PartRow[] _partRows = [];
    private volatile string _woundText = "";
    private volatile bool _keepPartsWeak;
    private (nint Start, nint End) _image;

    private bool InImage(nint address)
    {
        if (_image.Start == 0)
        {
            var module = Process.GetCurrentProcess().MainModule!;
            _image = (module.BaseAddress, module.BaseAddress + module.ModuleMemorySize);
        }
        return address >= _image.Start && address < _image.End;
    }

    // Every part of the monster, checked as described above; empty when anything is off.
    private List<(nint Address, bool Break)> MonsterParts(Monster monster)
    {
        var parts = new List<(nint, bool)>();
        if (!TryReadPointer(monster.Instance + PartsPointer, out var block) || !TryReadPointer(block, out var owner) || owner != monster.Instance) return parts;
        if (!TryReadPointer(block + FlinchParts, out var flinchClass) || !InImage(flinchClass)) return parts;
        for (int i = 0; i < MaxFlinchParts; i++)
        {
            nint part = block + FlinchParts + i * FlinchPartSize;
            if (!TryReadPointer(part, out var vtable) || vtable != flinchClass) break;
            if (TryReadFloat(part + PartMax, out var max) && max is > 0 and < 1e7f) parts.Add((part, false));
        }
        nint breakClass = 0, at = block + BreakParts;
        Span<byte> bytes = stackalloc byte[8];
        for (int found = 0, steps = 0; found < MaxBreakParts && steps < 64; steps++)
        {
            if (!TryReadBytes(at, bytes)) break;
            nint vtable = (nint)BitConverter.ToInt64(bytes);
            if (vtable <= 0xA0) { at += 8; continue; }               // the gap between blocks
            if (breakClass == 0)
            {
                if (vtable == flinchClass || !InImage(vtable)) break;
                breakClass = vtable;
            }
            if (vtable != breakClass) break;
            if (TryReadFloat(at + PartMax, out var max) && max is > 0 and < 1e7f) parts.Add((at, true));
            at += BreakPartSize;
            found++;
        }
        return parts;
    }

    private static bool WoundSlotsLookRight(Monster monster)
    {
        for (int i = 0; i < WoundSlotCount; i++)
        {
            nint slot = monster.Instance + WoundSlots + i * WoundSlotSize;
            if (!TryReadFloat(slot + WoundLength, out var length) || length is <= 0 or > 3600) return false;
            int id = MemoryUtil.Read<int>(slot + WoundId);
            if (id is < -1 or > 63) return false;
        }
        return true;
    }

    private void WeakenParts(Player player, int index, bool breakPart)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster here."); return; }
        var parts = MonsterParts(monster);
        if (parts.Count == 0) { Say("This monster's parts were not found."); return; }
        int done = 0, flinchIndex = 0, breakIndex = 0;
        foreach (var (part, isBreak) in parts)
        {
            int at = isBreak ? breakIndex++ : flinchIndex++;
            if (index >= 0 && (at != index || isBreak != breakPart)) continue;
            if (MemoryUtil.Read<float>(part + PartHealth) > 1) MemoryUtil.GetRef<float>(part + PartHealth) = 1;
            done++;
        }
        var what = index < 0 ? "every part" : $"{(breakPart ? "break part" : "part")} {index + 1}";
        Say($"{MonsterName(monster)}: {what} weakened, the next hit there breaks, flinches or cuts it.");
        Log.Info($"[HunterTools] Weakened {done} parts of {MonsterName(monster)} ({what}).");
        Rec(index < 0 ? "weaken-parts all" : $"weaken-parts {(breakPart ? "break" : "flinch")} {index + 1}");
    }

    private void ToggleKeepPartsWeak()
    {
        _keepPartsWeak = !_keepPartsWeak;
        Say(_keepPartsWeak ? "The target's parts stay weak: every hit on a part breaks, flinches or cuts it." : "Parts normal.");
        Rec("keep-parts-weak " + OnOff(_keepPartsWeak));
    }

    // Game thread, every frame: the target's parts and wounds for the menu, and Keep them weak.
    private void UpdateParts(Player? player)
    {
        var monster = player is null ? null : TargetMonster(player);
        if (monster is null || monster.Instance == 0) { _partRows = []; _woundText = ""; return; }

        var rows = new List<PartRow>();
        int flinchIndex = 0, breakIndex = 0;
        foreach (var (part, isBreak) in MonsterParts(monster))
        {
            if (_keepPartsWeak && MemoryUtil.Read<float>(part + PartHealth) > 1) MemoryUtil.GetRef<float>(part + PartHealth) = 1;
            rows.Add(new PartRow(isBreak ? breakIndex++ : flinchIndex++, isBreak, MemoryUtil.Read<float>(part + PartHealth),
                MemoryUtil.Read<float>(part + PartMax), MemoryUtil.Read<int>(part + PartCount)));
        }
        _partRows = rows.ToArray();

        if (!WoundSlotsLookRight(monster)) { _woundText = "not found"; return; }
        var wounds = new List<string>();
        for (int i = 0; i < WoundSlotCount; i++)
        {
            nint slot = monster.Instance + WoundSlots + i * WoundSlotSize;
            int id = MemoryUtil.Read<int>(slot + WoundId);
            if (id < 0) continue;
            float left = MemoryUtil.Read<float>(slot + WoundLength) - MemoryUtil.Read<float>(slot + WoundTimer);
            wounds.Add($"#{id} {Math.Max(0, left):0} s");
        }
        _woundText = wounds.Count == 0 ? "none" : string.Join(", ", wounds);
    }

    // F9 menu, under the target (render thread: reads the published rows, queues requests).
    private void PartsMenu()
    {
        if (!ImGui.TreeNode("Parts and wounds##parts")) return;
        var rows = _partRows;
        if (rows.Length == 0) ImGui.TextColored(Dim, "Parts not found on this monster.");
        else
        {
            if (ImGui.Button("Weaken all parts")) _requests.Enqueue(player => WeakenParts(player, -1, false));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every part drops to 1 health: the next hit on a part breaks it, flinches the monster or cuts it.\nSome breaks need a part emptied twice. Tails are cut only by cutting damage.");
            ImGui.SameLine();
            bool weak = _keepPartsWeak;
            if (ImGui.Checkbox("Keep them weak##parts", ref weak)) _requests.Enqueue(_ => ToggleKeepPartsWeak());
            if (ImGui.BeginTable("parts", 3, ImGuiTableFlags.SizingFixedFit))
            {
                foreach (var row in rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextColored(row.Break ? Accent : Dim, $"{(row.Break ? "Break part" : "Part")} {row.Index + 1}");
                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextColored(ValueColor, $"{row.Health:0}/{row.Max:0}, emptied {row.Count}x");
                    ImGui.TableSetColumnIndex(2);
                    var (index, isBreak) = (row.Index, row.Break);
                    if (ImGui.SmallButton($"Weaken##part-{(isBreak ? "b" : "f")}{index}")) _requests.Enqueue(player => WeakenParts(player, index, isBreak));
                }
                ImGui.EndTable();
            }
        }
        ImGui.TextColored(Dim, $"Wounds: {(_woundText.Length > 0 ? _woundText : "none")}");
        ImGui.TreePop();
    }
}
