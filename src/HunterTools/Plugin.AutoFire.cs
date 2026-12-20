using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Auto fire (0.11.0): see RapidFire. Releases are shown only with the option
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
    private ToolRules.BowgunShot _lastShot = ToolRules.BowgunShot.None;
    private bool _shot, _holding, _shotSincePress, _gatlingHold;
    private long _pressSince;
    private int _shots;
    // Shots per second (0.17.0): shots seen in the last second, for finding how
    // far fire speed can go before bullets go missing. Logged every 2 s while firing.
    private readonly Queue<long> _shotTimes = new();
    private volatile float _shotRate;
    private long _rateLogAt;
    private int _rateLogs;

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
        var now = ReadShot(player);
        _shot = ToolRules.ShotFired(_lastShot, now);
        long tick = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!Down(VkLeftButton)) { _pressSince = 0; _shotSincePress = false; _gatlingHold = false; }
        else if (_pressSince == 0) _pressSince = tick;
        if (_shot) _shotSincePress = true;
        double held = _pressSince == 0 ? 0 : (tick - _pressSince) / (double)System.Diagnostics.Stopwatch.Frequency;
        _gatlingHold |= ToolRules.HoldForGatling(now.Kind, held, _shotSincePress);
        _holding = ToolRules.HeartFiring(_lastShot, now) || _snipeHold || _gatlingHold;
        if (_shot) _shots++;
        UpdateShotRate(player);
        bool bowgun = player?.CurrentWeaponType is WeaponType.LightBowgun or WeaponType.HeavyBowgun;
        bool allowed = bowgun && focused && !_imguiWantsMouse && !_cursor.Held;   // not while < frees the cursor
        _firing = allowed && Down(VkLeftButton) && (_fireSpeed != 1 || _snipeSpeed != 1);
        if (!_autoFire) { _rapid?.Frame(false, false, false, 1); return; }   // the hook stays, passing the button through
        try { _rapid ??= new RapidFire(); }
        catch (Exception error) { _autoFire = false; Say($"Auto fire unavailable: {error.Message}"); Log.Error($"[HunterTools] Auto fire: {error}"); return; }
        _rapid.Frame(allowed, _shot, _holding, EffectiveHunterSpeed);
    }

    private void UpdateShotRate(Player? player)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp(), second = System.Diagnostics.Stopwatch.Frequency;
        if (_shot) _shotTimes.Enqueue(now);
        for (; _snipeShots > 0; _snipeShots--) _shotTimes.Enqueue(now);   // Wyvernsnipe shots, seen as actions
        while (_shotTimes.Count > 0 && now - _shotTimes.Peek() > second) _shotTimes.Dequeue();
        _shotRate = _shotTimes.Count;
        if (!Down(VkLeftButton) || _shotTimes.Count == 0 || now < _rateLogAt || _rateLogs >= 300) return;
        _rateLogAt = now + 2 * second;
        _rateLogs++;
        var ammo = _lastShot.Ammo;
        Log.Info($"[HunterTools] firing: {_shotRate:0} shots/s, ammo slot {ammo}, fire speed x{_fireSpeed:0.##}, snipe speed x{_snipeSpeed:0.##}, hunter x{EffectiveHunterSpeed:0.##}{(_bottomlessClip ? ", infinite clip" : "")}{(_noRecoil ? ", no recoil" : "")}{(_autoFire ? ", auto fire" : "")}.");
    }

    // Game thread, after UpdateAmmo.
    private void RememberLoaded(Player? player) => _lastShot = ReadShot(player);

    // Read only; each part is left unknown when its values are implausible.
    private static ToolRules.BowgunShot ReadShot(Player? player)
    {
        var shot = ToolRules.BowgunShot.None;
        var type = player?.CurrentWeaponType;
        if (type is not (WeaponType.LightBowgun or WeaponType.HeavyBowgun)) return shot;
        if (!TryChain(player!.Instance, [0x98, 0x10, 0x70, 0x18, 0x550], 0x236C, out var mechanics)) return shot;
        Span<byte> bytes = stackalloc byte[AmmoEntrySize];
        if (TryReadBytes(mechanics + EquippedAmmo + 8, bytes[..4]) && BitConverter.ToInt32(bytes) is var index and >= 0 and < AmmoEntries &&
            TryReadBytes(mechanics + AmmoList + index * AmmoEntrySize, bytes))
        {
            int count = BitConverter.ToInt32(bytes[8..]), clip = BitConverter.ToInt32(bytes[0x10..]);
            if (ToolRules.PlausibleClip(count, clip) && clip > 0) shot = shot with { Ammo = index, Loaded = count };
        }
        if (type == WeaponType.LightBowgun)
        {
            if (TryReadBytes(mechanics + 0x4DC, bytes[..4]) && BitConverter.ToInt32(bytes) is var mines and >= 0 and <= 10) shot = shot with { Mines = mines };
            return shot;
        }
        if (!TryReadBytes(mechanics - 0x18, bytes[..0x10])) return shot;
        int kind = BitConverter.ToInt32(bytes);
        float heart = BitConverter.ToSingle(bytes[4..]), snipe = BitConverter.ToSingle(bytes[0xC..]);
        if (kind == 1 && float.IsFinite(heart) && heart is >= 0 and <= 50) shot = shot with { Kind = 1, Heart = heart };
        if (kind == 2 && float.IsFinite(snipe) && snipe is >= 0 and <= 80) shot = shot with { Kind = 2, Snipe = snipe };
        return shot;
    }

    private const int VkLeftButton = 0x01;

    // Status row: what to report if it does not fire.
    private string AutoFireState() => _rapid switch
    {
        null => "ON, hold left click",
        { Updates: 0 } => "ON, mouse not seen",
        var rapid => $"ON, {_shots} shots, {rapid.Clicks} re-presses",
    };

    private void RestoreAutoFire()
    {
        _autoFire = false;
        _firing = false;
        try { _rapid?.Dispose(); } catch (Exception error) { Log.Error($"[HunterTools] Auto fire not stopped: {error.Message}"); }
        _rapid = null;
    }
}
