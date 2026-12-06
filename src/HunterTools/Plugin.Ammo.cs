using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Bottomless bowgun clip (0.10.0): the loaded clip of every ammo type stays
// full, so a bowgun never reloads and never empties. Layout from
// HunterPie-legacy (MIT, map 421631, as for the mantles): the weapon mechanics
// block at *(*(*(*(*(player+0x98)+0x10)+0x70)+0x18)+0x550)+0x236C holds, from
// +0x34, 40 ammo entries of 0x18 bytes (+0x8 loaded, +0xC total, +0x10 clip
// size), and at +0x454 the equipped ammo (+0x8 its entry index). Every value
// is read safely and checked (clip sizes 0 to 99, loaded within the clip,
// equipped index within the list, its clip not empty) before any write; after
// two seconds of unexpected values the option turns itself off.
// Only the clip: the pouch count (the "total") is not changed, so if the game
// takes rounds out of the pouch per shot rather than per reload, the pouch can
// still run out. Light and heavy bowguns only.
public sealed partial class Plugin
{
    private const int AmmoEntries = 40, AmmoEntrySize = 0x18, AmmoList = 0x34, EquippedAmmo = 0x454;
    private volatile bool _bottomlessClip;
    private volatile string _ammoStatus = "";
    private int _ammoErrors;

    private void ToggleBottomlessClip()
    {
        _bottomlessClip = !_bottomlessClip;
        _ammoErrors = 0;
        Say(_bottomlessClip ? "Bowgun clip bottomless: no reload." : "Bowgun clip normal.");
    }

    // Game thread.
    private void UpdateAmmo(Player? player)
    {
        if (!_bottomlessClip || player is null) { _ammoStatus = ""; return; }
        if (player.CurrentWeaponType is not (WeaponType.LightBowgun or WeaponType.HeavyBowgun)) { _ammoStatus = "no bowgun"; _ammoErrors = 0; return; }
        if (!TryChain(player.Instance, [0x98, 0x10, 0x70, 0x18, 0x550], 0x236C, out var mechanics)) { AmmoProblem("bowgun data not found"); return; }

        Span<byte> list = stackalloc byte[AmmoEntries * AmmoEntrySize];
        Span<byte> equipped = stackalloc byte[12];
        if (!TryReadBytes(mechanics + AmmoList, list) || !TryReadBytes(mechanics + EquippedAmmo, equipped)) { AmmoProblem("bowgun data not readable"); return; }
        int index = BitConverter.ToInt32(equipped[8..]);
        if (index is < 0 or >= AmmoEntries) { AmmoProblem($"equipped ammo {index} unexpected"); return; }

        int refilled = 0;
        for (int i = 0; i < AmmoEntries; i++)
        {
            var entry = list.Slice(i * AmmoEntrySize, AmmoEntrySize);
            int loaded = BitConverter.ToInt32(entry[8..]), clip = BitConverter.ToInt32(entry[0x10..]);
            if (!ToolRules.PlausibleClip(loaded, clip)) { AmmoProblem($"ammo {i}: {loaded}/{clip} unexpected"); return; }
            if (i == index && clip == 0) { AmmoProblem("equipped ammo has no clip"); return; }
        }
        for (int i = 0; i < AmmoEntries; i++)
        {
            var entry = list.Slice(i * AmmoEntrySize, AmmoEntrySize);
            int loaded = BitConverter.ToInt32(entry[8..]), clip = BitConverter.ToInt32(entry[0x10..]);
            if (clip > 0 && loaded < clip) { MemoryUtil.GetRef<int>(mechanics + AmmoList + i * AmmoEntrySize + 8) = clip; refilled++; }
        }
        var current = list.Slice(index * AmmoEntrySize, AmmoEntrySize);
        _ammoStatus = $"clip {BitConverter.ToInt32(current[0x10..])}, pouch {BitConverter.ToInt32(current[0xC..])}";
        _ammoErrors = 0;
    }

    private void AmmoProblem(string reason)
    {
        _ammoStatus = reason;
        if (++_ammoErrors < 120) return;   // two seconds of failures: give up instead of retrying forever
        _bottomlessClip = false;
        Say($"Bottomless clip off: {reason}.");
        Log.Error($"[HunterTools] Bottomless clip turned off: {reason}");
    }
}
