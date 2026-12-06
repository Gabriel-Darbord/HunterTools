using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Auto fire (0.11.0): see RapidFire. Clicks are allowed only with the option
// on, a light or heavy bowgun in hand, the game in front and no ImGui window
// (F9 menu, another mod's window) using the mouse.
// Fire speed (0.12.0): while you hold the left button with a bowgun in hand
// (game in front, no ImGui window using the mouse), hunter speed is multiplied
// by this factor, so recoil and reload play faster and the gun fires more
// often. Anything else done while the button is held is sped up too.
public sealed partial class Plugin
{
    private volatile bool _autoFire;
    private volatile bool _imguiWantsMouse;
    private volatile float _fireSpeed = 1;
    private volatile bool _firing;
    private RapidFire? _rapid;
    private int _shotAmmo = -1, _shotLoaded;
    private bool _shot;
    private int _shots;

    private void ToggleAutoFire()
    {
        _autoFire = !_autoFire;
        Say(_autoFire ? "Auto fire on: hold the left mouse button." : "Auto fire off.");
    }

    // Game thread, before UpdateAmmo: a shot is a drop of the equipped ammo's
    // loaded count since RememberLoaded (after the refill) last frame.
    // Same HunterPie layout as Plugin.Ammo; read only.
    private void UpdateAutoFire(Player? player, bool focused)
    {
        _shot = ReadLoaded(player, out int ammo, out int loaded) && ammo == _shotAmmo && loaded < _shotLoaded;
        if (_shot) _shots++;
        bool bowgun = player?.CurrentWeaponType is WeaponType.LightBowgun or WeaponType.HeavyBowgun;
        bool allowed = bowgun && focused && !_imguiWantsMouse && !_cursor.Held;   // not while < frees the cursor
        // The physical button: the hook's view while auto fire runs (our own clicks change the key state).
        bool held = _rapid is { } rapid ? rapid.Held : Down(VkLeftButton);
        _firing = allowed && held && _fireSpeed != 1;
        if (!_autoFire)
        {
            if (_rapid is not null) { _rapid.Dispose(); _rapid = null; }
            return;
        }
        try { _rapid ??= new RapidFire(); }
        catch (Exception error) { _autoFire = false; Say($"Auto fire unavailable: {error.Message}"); return; }
        if (_rapid.Error.Length > 0) { var reason = _rapid.Error; _rapid.Dispose(); _rapid = null; _autoFire = false; Say($"Auto fire off: {reason}."); Log.Error($"[HunterTools] Auto fire: {reason}"); return; }
        _rapid.Frame(allowed, _shot);
    }

    // Game thread, after UpdateAmmo.
    private void RememberLoaded(Player? player)
    {
        if (ReadLoaded(player, out _shotAmmo, out _shotLoaded)) return;
        _shotAmmo = -1;
    }

    private static bool ReadLoaded(Player? player, out int ammo, out int loaded)
    {
        ammo = -1; loaded = 0;
        if (player?.CurrentWeaponType is not (WeaponType.LightBowgun or WeaponType.HeavyBowgun)) return false;
        if (!TryChain(player.Instance, [0x98, 0x10, 0x70, 0x18, 0x550], 0x236C, out var mechanics)) return false;
        Span<byte> bytes = stackalloc byte[AmmoEntrySize];
        if (!TryReadBytes(mechanics + EquippedAmmo + 8, bytes[..4])) return false;
        int index = BitConverter.ToInt32(bytes);
        if (index is < 0 or >= AmmoEntries || !TryReadBytes(mechanics + AmmoList + index * AmmoEntrySize, bytes)) return false;
        int count = BitConverter.ToInt32(bytes[8..]), clip = BitConverter.ToInt32(bytes[0x10..]);
        if (!ToolRules.PlausibleClip(count, clip) || clip == 0) return false;
        ammo = index; loaded = count;
        return true;
    }

    private const int VkLeftButton = 0x01;

    private void RestoreAutoFire()
    {
        _autoFire = false;
        _firing = false;
        try { _rapid?.Dispose(); } catch (Exception error) { Log.Error($"[HunterTools] Auto fire not stopped: {error.Message}"); }
        _rapid = null;
    }
}
