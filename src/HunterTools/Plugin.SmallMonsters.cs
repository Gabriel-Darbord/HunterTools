using System.Text.RegularExpressions;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Small monsters (0.21.0). SharpPluginLoader's monster list holds only large
// monsters, so the damage tweaks, No afflictions and Monster hits give me missed
// vespoids, jagras and the like (the user was paralysed by a vespoid with
// godmode on). They are found here among the game's units: sMhUnit keeps 32 move
// lines (+0x38, 0xF8 apart, each checked to be a "sUnit::MoveLine" by its type
// name), each a linked list of units (first +0x48, next +0x30). A small monster
// is a unit of class uEms<number>; its collision component at +0x6A8 is used
// only when its type name is "cpObjCollision", as on large monsters (both read
// live on 2026-12-19).
public sealed partial class Plugin
{
    private const int UnitLines = 32, UnitLinesOffset = 0x38, UnitLineSize = 0xF8, UnitLineTop = 0x48, UnitNext = 0x30, MaxUnitsPerLine = 6000;
    private static readonly Regex SmallMonsterClass = new(@"^uEms\d{3}(_\d\d)?$", RegexOptions.CultureInvariant);
    private readonly Dictionary<nint, string> _unitClasses = new();   // vtable -> class name
    private bool _unitLinesChecked, _unitLinesOk;
    private int _smallMonsters;

    private string UnitClass(nint unit)
    {
        nint vtable = MemoryUtil.Read<nint>(unit);
        if (vtable == 0) return "";
        if (_unitClasses.TryGetValue(vtable, out var name)) return name;
        name = new MtObject(unit).GetDti()?.Name ?? "";
        _unitClasses[vtable] = name;
        return name;
    }

    // The game's unit move lines, checked once by type name; 0 when not as expected (game thread).
    private nint UnitLineArray()
    {
        var system = SingletonManager.GetSingleton("sMhUnit");
        if (system is null || system.Instance == 0) return 0;
        nint lines = system.Instance + UnitLinesOffset;
        if (!_unitLinesChecked)
        {
            _unitLinesChecked = true;
            var type = new MtObject(lines).GetDti()?.Name;
            _unitLinesOk = type == "sUnit::MoveLine";
            if (!_unitLinesOk) Log.Error($"[HunterTools] Unit lines not as expected ({type ?? "no type"}): small monsters and bullet counting off.");
        }
        return _unitLinesOk ? lines : 0;
    }

    // Collision components of the small monsters alive now (game thread).
    private IEnumerable<nint> SmallMonsterCollisions()
    {
        nint lines = UnitLineArray();
        if (lines == 0) yield break;

        int found = 0;
        for (int line = 0; line < UnitLines; line++)
        {
            nint unit = MemoryUtil.Read<nint>(lines + line * UnitLineSize + UnitLineTop);
            for (int count = 0; unit != 0 && count < MaxUnitsPerLine; count++, unit = MemoryUtil.Read<nint>(unit + UnitNext))
            {
                if (!SmallMonsterClass.IsMatch(UnitClass(unit))) continue;
                nint collision = MemoryUtil.Read<nint>(unit + 0x6A8);
                if (collision == 0 || UnitClass(collision) != "cpObjCollision") continue;
                found++;
                yield return collision;
            }
        }
        _smallMonsters = found;
    }
}
