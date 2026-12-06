using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Auto fire (0.11.0): see RapidFire. Clicks are allowed only with the option
// on, a light or heavy bowgun in hand, the game in front and no ImGui window
// (F9 menu, another mod's window) using the mouse.
public sealed partial class Plugin
{
    private volatile bool _autoFire;
    private volatile float _autoFireRate = 10;
    private volatile bool _imguiWantsMouse;
    private RapidFire? _rapid;

    private void ToggleAutoFire()
    {
        _autoFire = !_autoFire;
        Say(_autoFire ? "Auto fire on: hold the left mouse button." : "Auto fire off.");
    }

    // Game thread.
    private void UpdateAutoFire(Player? player, bool focused)
    {
        if (!_autoFire)
        {
            if (_rapid is not null) { _rapid.Dispose(); _rapid = null; }
            return;
        }
        try { _rapid ??= new RapidFire(); }
        catch (Exception error) { _autoFire = false; Say($"Auto fire unavailable: {error.Message}"); return; }
        if (_rapid.Error.Length > 0) { var reason = _rapid.Error; _rapid.Dispose(); _rapid = null; _autoFire = false; Say($"Auto fire off: {reason}."); Log.Error($"[HunterTools] Auto fire: {reason}"); return; }
        bool bowgun = player?.CurrentWeaponType is WeaponType.LightBowgun or WeaponType.HeavyBowgun;
        _rapid.Allow(bowgun && focused && !_imguiWantsMouse, _autoFireRate);
    }

    private void RestoreAutoFire()
    {
        _autoFire = false;
        try { _rapid?.Dispose(); } catch (Exception error) { Log.Error($"[HunterTools] Auto fire not stopped: {error.Message}"); }
        _rapid = null;
    }
}
