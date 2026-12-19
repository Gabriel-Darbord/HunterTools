using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Reset buttons in the F9 menu (0.14.0): one per section and "Reset all",
// each back to how HunterTools starts: options off, sliders at their default.
// Saved positions and the status window's look are kept (the Window section
// has its own reset). Game thread, through the request queue.
public sealed partial class Plugin
{
    private void ResetHunter()
    {
        _godmode = _stamina = _bottomlessClip = _infiniteAmmo = _autoFire = _noRecoil = _fastReload = false;
        _snipeSpeed = 1;
        if (Tuning) StopTune("", false);
        _tuneStatus = "";
        _ammoErrors = 0;
        if (_noKnockback) { _noKnockback = false; _damageDirty = true; }
        if (_noAffliction) { _noAffliction = false; _damageDirty = true; }
        _keepPartsWeak = false;
        _fireSpeed = 1;
        _flightSpeed = 1;
        SetHunterSpeed(1, false);
    }

    private void ResetMonsters(Player player)
    {
        foreach (var monster in Monsters(player))
            if (_frozen.Remove(monster.Instance, out var before)) monster.Frozen = before;
        _bulletTimeBefore = null;
        SetMonsterSpeed(1, false);
        if (_hitboxes) { _hitboxes = false; _shapes = []; _hitboxStats = ""; _scanMs = 0; }
        _hunterHitboxes = false;
        _monsterStamina = _monsterNoKnockback = false;
    }

    private void ResetWeapons()
    {
        _weaponAuto = false;
        _weaponShell = 0;
        _weaponOwner = WeaponOwner.Monster;
        _weaponAim = WeaponAim.AtHunter;
        _weaponHeight = 200; _weaponAhead = 300; _weaponInterval = 2;
    }

    private void ResetMantles() { _noToolCooldown = _endlessTools = false; _toolErrors = 0; }

    private void ResetAll(Player player)
    {
        ResetHunter();
        ResetMonsters(player);
        ResetDamage();
        ResetWeapons();
        ResetMantles();
        SetCameraFactors(1, 1);
        Say("HunterTools reset: every option off, every slider at its default.");
    }
}
