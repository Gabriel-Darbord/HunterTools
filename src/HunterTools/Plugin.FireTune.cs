using System.Diagnostics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Find best fire speed / snipe speed (0.21.0). Too low a fire speed wastes
// time; too high and shots stop going off, so the shots-per-second readout
// (clip drops) cannot tell the best speed. Real bullets can be counted: each
// bullet that leaves the gun is a unit of class uShellPlGunner on one of the
// game's move lines while it flies (1374 of them seen while the user fired on
// 2026-12-19; none while not firing). The button tries the speeds in
// ToolRules.TuneCandidates in turn while the user holds fire with auto fire on:
// each gets 0.5 s to settle, then its new bullets are counted for 1.5 s (4 s
// without infinite clip, to take reloads in). It keeps the lowest speed within
// 3% of the most bullets a second, and stops early once two speeds in a row fall
// under 70% of the best. Hunter speed multiplies fire speed in the animations
// (EffectiveHunterSpeed), so the result holds for the hunter speed set now.
// Bullets of other gunners are counted too: tune alone. Spread counts pellets.
public sealed partial class Plugin
{
    private const string BulletClass = "uShellPlGunner";
    private enum TuneTarget { None, Fire, Snipe }
    private TuneTarget _tuneTarget;
    private float[] _tuneSpeeds = [];
    private readonly List<float> _tuneRates = [];
    private int _tuneIndex, _tuneAmmo, _tuneBullets;
    private long _tuneStart;
    private bool _tuneMeasuring;
    private float _tuneSaved;
    private volatile string _tuneStatus = "";
    private volatile float _bulletRate;
    private int _bulletLine = -1;
    private HashSet<nint> _bullets = [], _bulletsNext = [];
    private readonly Queue<long> _bulletTimes = new();

    private bool Tuning => _tuneTarget != TuneTarget.None;

    private void StartTune(TuneTarget target)
    {
        if (Tuning) { StopTune("cancelled", true); return; }
        _tuneTarget = target;
        _tuneSpeeds = ToolRules.TuneCandidates(_hunterSpeed);
        _tuneRates.Clear();
        _tuneIndex = 0;
        _tuneAmmo = _lastShot.Ammo;
        _tuneSaved = target == TuneTarget.Fire ? _fireSpeed : _snipeSpeed;
        SetTuneSpeed(_tuneSpeeds[0]);
        _tuneStart = Stopwatch.GetTimestamp(); _tuneMeasuring = false; _tuneBullets = 0;
        if (!_autoFire) ToggleAutoFire();
        var what = target == TuneTarget.Fire ? "fire speed" : "snipe speed";
        Say($"Finding the best {what}: hold fire (F9 menu closed) for up to {_tuneSpeeds.Length * (_bottomlessClip ? 2 : 4.5):0} s. {(_bottomlessClip ? "" : "Infinite clip makes it quicker and steadier. ")}Click again to cancel.");
        Log.Info($"[HunterTools] Tune {what}: trying x{string.Join(", x", _tuneSpeeds)} at hunter speed x{_hunterSpeed:0.##}.");
    }

    private void SetTuneSpeed(float speed)
    {
        if (_tuneTarget == TuneTarget.Fire) _fireSpeed = speed; else _snipeSpeed = speed;
    }

    private void StopTune(string why, bool restore)
    {
        if (restore) SetTuneSpeed(_tuneSaved);
        _tuneStatus = why.Length > 0 ? $"Find best: {why}" : "";
        if (why.Length > 0) Say($"Find best: {why}.");
        _tuneTarget = TuneTarget.None;
    }

    // Game thread, every frame after UpdateAutoFire: count the bullets, run the test.
    private void UpdateFireTune(Player? player, bool focused)
    {
        bool bowgun = player?.CurrentWeaponType is WeaponType.LightBowgun or WeaponType.HeavyBowgun;
        bool holding = bowgun && focused && !_imguiWantsMouse && Down(VkLeftButton);
        int born = holding || Tuning ? CountNewBullets() : 0;
        long now = Stopwatch.GetTimestamp(), second = Stopwatch.Frequency;
        for (int i = 0; i < born; i++) _bulletTimes.Enqueue(now);
        while (_bulletTimes.Count > 0 && now - _bulletTimes.Peek() > second) _bulletTimes.Dequeue();
        _bulletRate = _bulletTimes.Count;

        if (!Tuning) return;
        if (!bowgun) { StopTune("no bowgun in hand", true); return; }
        if (_lastShot.Ammo != _tuneAmmo) { StopTune("the ammo changed, start again", true); return; }
        var label = $"x{_tuneSpeeds[_tuneIndex]:0.##} ({_tuneIndex + 1}/{_tuneSpeeds.Length})";
        if (!holding) { _tuneStart = now; _tuneMeasuring = false; _tuneBullets = 0; _tuneStatus = $"Find best: hold fire to test {label}"; return; }
        double elapsed = (now - _tuneStart) / (double)second;
        double measure = _bottomlessClip ? 1.5 : 4;
        if (!_tuneMeasuring)
        {
            _tuneStatus = $"Find best: settling at {label}";
            if (elapsed >= 0.5) { _tuneMeasuring = true; _tuneStart = now; _tuneBullets = 0; }
            return;
        }
        _tuneBullets += born;
        _tuneStatus = $"Find best: measuring {label}, {_tuneBullets} bullets";
        if (elapsed < measure) return;

        float rate = (float)(_tuneBullets / elapsed);
        _tuneRates.Add(rate);
        Log.Info($"[HunterTools] Tune: x{_tuneSpeeds[_tuneIndex]:0.##} -> {rate:0.#} bullets/s.");
        if (++_tuneIndex < _tuneSpeeds.Length && !ToolRules.TuneStops(_tuneRates))
        {
            SetTuneSpeed(_tuneSpeeds[_tuneIndex]);
            _tuneStart = now; _tuneMeasuring = false; _tuneBullets = 0;
            return;
        }
        if (ToolRules.BestTune(_tuneRates) is not { } best) { StopTune("no bullets seen, speed put back", true); return; }
        float speed = _tuneSpeeds[best];
        SetTuneSpeed(speed);
        var tried = string.Join(", ", _tuneRates.Select((r, i) => $"x{_tuneSpeeds[i]:0.##} {r:0}/s"));
        var what = _tuneTarget == TuneTarget.Fire ? "Fire speed" : "Snipe speed";
        Log.Info($"[HunterTools] Tune: {what} x{speed:0.##} kept ({_tuneRates[best]:0.#} bullets/s at hunter speed x{_hunterSpeed:0.##}); tried {tried}.");
        _tuneTarget = TuneTarget.None;
        _tuneStatus = $"Best {what.ToLowerInvariant()}: x{speed:0.##}, {_tuneRates[best]:0} bullets/s (hunter speed x{_hunterSpeed:0.##}). Tried {tried}.";
        Say($"{what} set to x{speed:0.##}: {_tuneRates[best]:0} bullets a second.");
    }

    // Bullets that appeared since the last frame. The line holding them is
    // found once (any line, by class name), then only that line is walked.
    private int CountNewBullets()
    {
        nint lines = UnitLineArray();
        if (lines == 0) return 0;
        _bulletsNext.Clear();
        for (int line = _bulletLine < 0 ? 0 : _bulletLine; line < (_bulletLine < 0 ? UnitLines : _bulletLine + 1); line++)
        {
            nint unit = MemoryUtil.Read<nint>(lines + line * UnitLineSize + UnitLineTop);
            for (int count = 0; unit != 0 && count < MaxUnitsPerLine; count++, unit = MemoryUtil.Read<nint>(unit + UnitNext))
            {
                if (UnitClass(unit) != BulletClass) continue;
                _bulletsNext.Add(unit);
                if (_bulletLine < 0) { _bulletLine = line; Log.Info($"[HunterTools] Bullets ({BulletClass}) are on unit line {line}."); }
            }
        }
        int born = 0;
        foreach (var bullet in _bulletsNext) if (!_bullets.Contains(bullet)) born++;
        (_bullets, _bulletsNext) = (_bulletsNext, _bullets);
        return born;
    }
}
