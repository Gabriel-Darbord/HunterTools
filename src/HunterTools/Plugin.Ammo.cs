using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Infinite ammo (0.10.0): the loaded clip of every ammo type stays full, so a
// bowgun never reloads and never empties; since 0.10.1 special ammo too. Layout from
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
// Special ammo (0.10.1, same HunterPie layout): light bowgun Wyvernblast count
// +0x4DC (int) and its regeneration timer +0x4E0 (counts up to 60 s): the timer
// is held just below 60 so a mine comes back at once, up to the game's own
// maximum. Heavy bowgun type at -0x18 (1 Wyvernheart, 2 Wyvernsnipe):
// Wyvernheart rounds left at -0x14 (float, 0 to 50) held at 50; Wyvernsnipe
// recharge at -0xC (float, counts up to 80, 0 when ready) set to 80 so the
// recharge ends at once. Implausible values leave special ammo alone.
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
        Say(_bottomlessClip ? "Infinite ammo on." : "Infinite ammo off.");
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
        var special = RefillSpecial(player.CurrentWeaponType, mechanics);
        _ammoStatus = $"clip {BitConverter.ToInt32(current[0x10..])}, pouch {BitConverter.ToInt32(current[0xC..])}{special}";
        _ammoErrors = 0;
    }

    private static string RefillSpecial(WeaponType type, nint mechanics)
    {
        Span<byte> bytes = stackalloc byte[0x18];
        if (type == WeaponType.LightBowgun)
        {
            if (!TryReadBytes(mechanics + 0x4DC, bytes[..8])) return "";
            int mines = BitConverter.ToInt32(bytes); float regen = BitConverter.ToSingle(bytes[4..]);
            if (mines is < 0 or > 10 || !float.IsFinite(regen) || regen < 0 || regen > 60) return ", Wyvernblast: unexpected";
            if (regen < 59.9f) MemoryUtil.GetRef<float>(mechanics + 0x4E0) = 59.9f;
            return $", Wyvernblast {mines}";
        }
        if (!TryReadBytes(mechanics - 0x18, bytes[..0x10])) return "";
        int kind = BitConverter.ToInt32(bytes);
        float heart = BitConverter.ToSingle(bytes[4..]), snipe = BitConverter.ToSingle(bytes[0xC..]);
        if (kind == 1)
        {
            if (!float.IsFinite(heart) || heart < 0 || heart > 50) return ", Wyvernheart: unexpected";
            if (heart < 50) MemoryUtil.GetRef<float>(mechanics - 0x14) = 50;
            return ", Wyvernheart full";
        }
        if (kind == 2)
        {
            if (!float.IsFinite(snipe) || snipe < 0 || snipe > 80) return ", Wyvernsnipe: unexpected";
            if (snipe > 0 && snipe < 80) MemoryUtil.GetRef<float>(mechanics - 0xC) = 80;
            return ", Wyvernsnipe ready";
        }
        return "";
    }

    private void AmmoProblem(string reason)
    {
        _ammoStatus = reason;
        if (++_ammoErrors < 120) return;   // two seconds of failures: give up instead of retrying forever
        _bottomlessClip = false;
        Say($"Infinite ammo off: {reason}.");
        Log.Error($"[HunterTools] Infinite ammo turned off: {reason}");
    }
}
