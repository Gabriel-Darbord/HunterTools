using System.Collections.Concurrent;
using System.Numerics;
using ImGuiNET;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Controls in SharpPluginLoader's own menu (F9 by default, which also shows
// the mouse cursor). ImGui runs on the render thread: the menu only queues
// requests, and OnUpdate carries them out on the game thread under the lock.
public sealed partial class Plugin
{
    private sealed record MenuState(string Target, float HealthPercent, bool Frozen, Vector3? Position, float Health = float.NaN, float MaxHealth = float.NaN);
    private volatile MenuState _menu = new("", float.NaN, false, null);
    private readonly ConcurrentQueue<Action<Player>> _requests = new();
    private float _healthPercent = 50, _healthNow, _healthMax;
    private string _scenarioInput = "";
    private string[] _scenarioFiles = [];
    private string _healthNumbersFor = "";
    private volatile string? _clipboard;
    private string _positionName = "";

    private void RunRequests(Player? player)
    {
        while (_requests.TryDequeue(out var request))
            if (player is not null) request(player);
    }

    private void PublishMenu(Player? player)
    {
        var target = player is null ? null : TargetMonster(player);
        float health = target is null ? float.NaN : SafeHealth(target), max = target?.MaxHealth ?? float.NaN;
        _menu = new MenuState(target is null ? "" : MonsterName(target), max > 0 ? health / max * 100 : float.NaN,
            target is not null && _frozen.ContainsKey(target.Instance), player is null ? null : CopyPosition(player), health, max);
    }

    // In freecam the copied position is the camera's, the place Ctrl+T moves the hunter to.
    private Vector3 CopyPosition(Player player) => _freecam is { } cam ? cam.Eye : player.Position;

    private void RequestCopy(Player player)
    {
        var text = ToolRules.FormatPosition(CopyPosition(player));
        _clipboard = text;
        Say($"Copied {(_freecam is null ? "hunter" : "camera")} position: {text}");
    }

    private static readonly string[] ElementChoices = ["the move's own", "none", "fire", "water", "ice", "thunder", "dragon"];

    // Every slider (Slider.cs): double-click or Ctrl+click types a value, right-click resets it.
    private static bool Slider220(string label, ref float value, float min, float max, string format, float reset, ImGuiSliderFlags flags = ImGuiSliderFlags.None)
    {
        ImGui.SetNextItemWidth(220);
        return Slider.Float(label, ref value, min, max, format, reset, flags);
    }

    // Logarithmic speed slider, default x1.
    private static bool SpeedSlider(string label, ref float value, float min, float max) =>
        Slider220(label, ref value, min, max, "x%.2f", 1, ImGuiSliderFlags.Logarithmic);

    private static bool FactorSlider(string label, ref float value) =>
        Slider220(label, ref value, 0, ToolRules.MaxDamageFactor, "x%.2f", 1, ImGuiSliderFlags.Logarithmic);

    private void DamageSlider(bool incoming, Stat stat, string label)
    {
        float value = Volatile.Read(ref _damageFactors[(int)stat + (incoming ? 5 : 0)]);
        if (FactorSlider(label, ref value)) SetDamageFactor(incoming, stat, MathF.Abs(value - 1) < .02f ? 1 : value);
    }

    private static bool ResetButton(string label)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        bool clicked = ImGui.SmallButton(label);
        ImGui.PopStyleColor();
        return clicked;
    }

    public void OnImGuiRender()
    {
        var menu = _menu;
        var settings = _settings;
        ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(.24f, .15f, .07f, 1));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(.34f, .21f, .09f, 1));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(.44f, .27f, .11f, 1));

        ImGui.TextColored(Faint, _pad.Status);
        ImGui.TextColored(Faint, Slider.Hint);
        ImGui.SameLine();
        if (ResetButton("Reset all##HunterTools")) { _healthPercent = 50; _requests.Enqueue(ResetAll); }

        if (ImGui.CollapsingHeader("Hunter##HunterTools", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextColored(Dim, _freecam is null ? "Position" : "Camera");
            ImGui.SameLine();
            ImGui.TextUnformatted(menu.Position is { } p ? ToolRules.FormatPosition(p) : "no hunter");
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy##position")) _requests.Enqueue(RequestCopy);
            bool godmode = _godmode, stamina = _stamina;
            if (_guard is not null)
            {
                if (ImGui.Checkbox("Godmode", ref godmode)) _requests.Enqueue(_ => ToggleGodmode());
                ImGui.SameLine();
            }
            if (ImGui.Checkbox("Infinite stamina", ref stamina)) _requests.Enqueue(_ => ToggleStamina());
            ImGui.SameLine();
            bool noKnock = _noKnockback;
            if (ImGui.Checkbox("No knockback", ref noKnock)) _requests.Enqueue(_ => ToggleNoKnockback());
            ImGui.SameLine();
            bool noAffliction = _noAffliction;
            if (ImGui.Checkbox("No afflictions", ref noAffliction)) _requests.Enqueue(_ => ToggleNoAffliction());
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Monster hits give no poison, paralysis, sleep, stun, blast, bleeding or effluvia,\nand no fire, water, thunder, ice or dragon blight (their element is removed;\nraw damage stays). Any paralysis, sleep or stun that starts anyway is cancelled.");
            ImGui.SetNextItemWidth(160);
            int given = Array.IndexOf(HunterAilmentFields, _hunterAilmentField) + 1;
            if (ImGui.Combo("Monster hits give me##hunter-ailment", ref given, HunterAilmentChoices, HunterAilmentChoices.Length)) { var field = given == 0 ? -1 : HunterAilmentFields[given - 1]; _requests.Enqueue(_ => SetHunterAilment(field)); }
            bool ammo = _infiniteAmmo;
            if (ImGui.Checkbox("Infinite ammo", ref ammo)) _requests.Enqueue(_ => ToggleInfiniteAmmo());
            ImGui.SameLine();
            bool clip = _bottomlessClip;
            if (ImGui.Checkbox("Infinite clip (no reload)", ref clip)) _requests.Enqueue(_ => ToggleBottomlessClip());
            bool noRecoil = _noRecoil;
            if (ImGui.Checkbox("No recoil", ref noRecoil)) _requests.Enqueue(_ => ToggleNoRecoil());
            ImGui.SameLine();
            bool fastReload = _fastReload;
            if (ImGui.Checkbox("Fast reload", ref fastReload)) _requests.Enqueue(_ => ToggleFastReload());
            if ((_noRecoil || _fastReload) && _tableStatus is { Length: > 0 } tableStatus) ImGui.TextColored(Dim, tableStatus);
            if ((_bottomlessClip || _infiniteAmmo) && _ammoStatus is { Length: > 0 } ammoStatus) { ImGui.SameLine(); ImGui.TextColored(Dim, ammoStatus); }
            bool autoFire = _autoFire;
            if (ImGui.Checkbox("Auto fire", ref autoFire)) _requests.Enqueue(_ => ToggleAutoFire());
            float fireSpeed = _fireSpeed;
            if (SpeedSlider("Fire speed##fire-speed", ref fireSpeed, 1, ToolRules.MaxFireSpeed)) { _fireSpeed = ToolRules.FireSpeed(fireSpeed); _tuneStatus = ""; }
            float snipeSpeed = _snipeSpeed;
            if (SpeedSlider("Snipe speed##snipe-speed", ref snipeSpeed, 1, ToolRules.MaxFireSpeed)) { _snipeSpeed = ToolRules.FireSpeed(snipeSpeed); _tuneStatus = ""; }
            bool tuning = Tuning;
            if (ImGui.Button(tuning ? "Cancel##tune" : "Find best fire speed")) _requests.Enqueue(_ => StartTune(TuneTarget.Fire));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tries fire speeds while you hold fire (auto fire is turned on) and keeps the one that sends the most bullets.\nFor the ammo in the gun and the hunter speed set now: run it again after changing either. Alone: other gunners' bullets count too.");
            if (!tuning)
            {
                ImGui.SameLine();
                if (ImGui.Button("Find best snipe speed")) _requests.Enqueue(_ => StartTune(TuneTarget.Snipe));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("The same for Wyvernsnipe: hold fire in Wyvernsnipe mode.");
            }
            if (_tuneStatus is { Length: > 0 } tune) ImGui.TextWrapped(tune);
            ImGui.TextColored(_shotRate > 0 ? ValueColor : Faint, $"{_shotRate:0} shots/s, {_bulletRate:0} bullets/s seen" + (_fireSpeed > ToolRules.SafeFireSpeed ? $"   above x{ToolRules.SafeFireSpeed:0}: bullets may go missing" : ""));
            float hunterSpeed = _hunterSpeed;
            if (SpeedSlider("Hunter speed (Ctrl+R)##hunter-speed", ref hunterSpeed, ToolRules.MinSpeed, ToolRules.MaxSpeed))
            {
                var speed = ToolRules.SpeedFactor(hunterSpeed);
                _requests.Enqueue(_ => SetHunterSpeed(speed, false));
            }
            float flightSpeed = _flightSpeed;
            if (SpeedSlider("Flight speed (Shift x3)##flight-speed", ref flightSpeed, ToolRules.MinFlightSpeed, ToolRules.MaxFlightSpeed))
                _flightSpeed = ToolRules.FlightSpeed(flightSpeed);
            if (ResetButton("Reset hunter")) _requests.Enqueue(_ => { ResetHunter(); Say("Hunter options reset."); });
        }

        if (ImGui.CollapsingHeader("Monsters##HunterTools", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (menu.Target.Length == 0) ImGui.TextColored(Faint, "No monster.");
            else
            {
                ImGui.TextColored(Dim, "Target");
                ImGui.SameLine();
                ImGui.TextColored(menu.Frozen ? Accent : ValueColor, $"{menu.Target}, {menu.HealthPercent:0}%{(menu.Frozen ? ", frozen" : "")}");
                Slider220("##health", ref _healthPercent, 1, 100, "health %.0f%%", 50);
                ImGui.SameLine();
                var percent = _healthPercent;
                if (ImGui.Button("Set health")) _requests.Enqueue(player => SetTargetHealth(player, (_, max) => ToolRules.HealthAt(max, percent), "set"));
                // Exact numbers (0.17.0): current and maximum health of the target, filled in from it when the target changes.
                if (_healthNumbersFor != menu.Target && float.IsFinite(menu.Health) && float.IsFinite(menu.MaxHealth))
                    (_healthNumbersFor, _healthNow, _healthMax) = (menu.Target, MathF.Round(menu.Health), MathF.Round(menu.MaxHealth));
                ImGui.SetNextItemWidth(105);
                ImGui.InputFloat("##health-now", ref _healthNow, 0, 0, "%.0f");
                ImGui.SameLine();
                ImGui.TextColored(Dim, "/");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(105);
                ImGui.InputFloat("##health-max", ref _healthMax, 0, 0, "%.0f");
                ImGui.SameLine();
                var (now, top) = (_healthNow, _healthMax);
                if (ImGui.Button("Set numbers")) _requests.Enqueue(player => SetTargetHealthNumbers(player, now, top));
                ImGui.SameLine();
                if (ImGui.SmallButton("Read")) _healthNumbersFor = "";
                if (ImGui.Button(menu.Frozen ? "Unfreeze" : "Freeze")) _requests.Enqueue(ToggleFreeze);
                ImGui.SameLine();
                if (ImGui.Button("Kill")) _requests.Enqueue(KillTarget);
                ImGui.TextColored(Dim, "Inflict");
                foreach (var kind in Enum.GetValues<MonsterAilment>()) { ImGui.SameLine(); if (ImGui.SmallButton($"{kind}##monster")) _requests.Enqueue(player => InflictOnTarget(player, kind)); }
                PartsMenu();
            }
            if (ImGui.Button("Previous")) _requests.Enqueue(PreviousTarget);
            ImGui.SameLine();
            if (ImGui.Button("Next target")) _requests.Enqueue(NextTarget);
            ImGui.SameLine();
            if (ImGui.Button("Nearest")) _requests.Enqueue(SelectNearest);
            ImGui.SameLine();
            if (ImGui.Button("Game target")) _requests.Enqueue(SelectGameTarget);
            if (menu.Target.Length > 0)
            {
                if (ImGui.Button("Turn me toward it")) _requests.Enqueue(TurnHunterToTarget);
                ImGui.SameLine();
                if (ImGui.Button("Turn it toward me")) _requests.Enqueue(TurnTargetToHunter);
            }
            if (ImGui.Button("Freeze / unfreeze all")) _requests.Enqueue(ToggleFreezeAll);
            ImGui.SameLine();
            if (ImGui.Button("Kill all")) _requests.Enqueue(KillAll);
            ImGui.SameLine();
            bool bullet = BulletTime;
            if (ImGui.Checkbox("Bullet time (Ctrl+U)", ref bullet)) _requests.Enqueue(_ => ToggleBulletTime());

            float monsterSpeed = _monsterSpeed;
            if (SpeedSlider("Monster speed (Ctrl+M)##monster-speed", ref monsterSpeed, ToolRules.MinSpeed, ToolRules.MaxSpeed))
            {
                var speed = ToolRules.SpeedFactor(monsterSpeed);
                _requests.Enqueue(_ => { _bulletTimeBefore = null; SetMonsterSpeed(speed, false); Rec(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"monster-speed {speed:0.###}"), true); });
            }
            bool monsterStamina = _monsterStamina;
            if (ImGui.Checkbox("Monsters: infinite stamina", ref monsterStamina)) _requests.Enqueue(_ => ToggleMonsterStamina());
            ImGui.SameLine();
            bool monsterNoKnock = _monsterNoKnockback;
            if (ImGui.Checkbox("Monsters: no knockback", ref monsterNoKnock)) _requests.Enqueue(_ => ToggleMonsterNoKnockback());
            bool hitboxes = _hitboxes;
            if (ImGui.Checkbox("Hitboxes", ref hitboxes)) _requests.Enqueue(_ => ToggleHitboxes());
            ImGui.SameLine();
            bool hunterHitboxes = _hunterHitboxes;
            if (ImGui.Checkbox("Include my hunter", ref hunterHitboxes)) _requests.Enqueue(_ => ToggleHunterHitboxes());
            if (ResetButton("Reset monsters")) { _healthPercent = 50; _requests.Enqueue(player => { ResetMonsters(player); Say("Monster options reset, frozen monsters released."); }); }
        }

        if (ImGui.CollapsingHeader("Damage##HunterTools"))
        {
            ImGui.TextColored(Dim, "Your hits");
            float dealtAll = _dealtAll;
            if (FactorSlider("All damage##out", ref dealtAll)) _dealtAll = ToolRules.DamageFactor(MathF.Abs(dealtAll - 1) < .02f ? 1 : dealtAll);
            if (_dealtAll < .1f) ImGui.TextColored(Accent, _dealtAll == 0 ? "x0: monsters lose no health at all." : "Monsters lose almost no health.");
            if (_dealtAll != 1) ImGui.TextColored(Faint, "Changes the health lost, not the damage numbers shown.");
            DamageSlider(false, Stat.Raw, "Raw##out");
            DamageSlider(false, Stat.Element, "Element##out");
            DamageSlider(false, Stat.Status, "Status buildup##out");
            DamageSlider(false, Stat.Stun, "Stun and exhaust##out");
            DamageSlider(false, Stat.PartBreak, "Part breaking##out");
            int element = _elementOverride + 1;
            ImGui.SetNextItemWidth(220);
            if (ImGui.Combo("Element of every hit##out", ref element, ElementChoices, ElementChoices.Length)) { _elementOverride = element - 1; _damageDirty = true; }
            ImGui.TextColored(Dim, "Monster hits on you");
            float takenAll = _takenAll;
            if (FactorSlider("All damage taken##in", ref takenAll)) _takenAll = ToolRules.DamageFactor(MathF.Abs(takenAll - 1) < .02f ? 1 : takenAll);
            DamageSlider(true, Stat.Raw, "Damage taken##in");
            DamageSlider(true, Stat.Element, "Element and blights taken##in");
            DamageSlider(true, Stat.Status, "Status taken##in");
            DamageSlider(true, Stat.Stun, "Stun taken##in");
            if (ResetButton("Reset damage")) ResetDamage();
            var status = _damageStatus;
            if (status.Length > 0) { ImGui.SameLine(); ImGui.TextColored(Dim, status); }
        }

        if (ImGui.CollapsingHeader("Monster weapons (experimental)##HunterTools"))
        {
            ImGui.TextColored(Faint, "The target monster fires the shells of the weapon you hold. Solo only.");
            int count = _weaponShellCount, shell = _weaponShell;
            if (count <= 0) ImGui.TextColored(Faint, "Your weapon has no shell list (draw a gunlance, bowgun, bow, charge blade...).");
            else
            {
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderInt("Shell##weapon", ref shell, 0, count - 1, $"%d of {count}")) _weaponShell = shell;
            }
            ImGui.TextColored(Dim, "Owner");
            ImGui.SameLine();
            if (ImGui.RadioButton("monster##weapon-owner", _weaponOwner == WeaponOwner.Monster)) _weaponOwner = WeaponOwner.Monster;
            ImGui.SameLine();
            if (ImGui.RadioButton("you##weapon-owner", _weaponOwner == WeaponOwner.Hunter)) _weaponOwner = WeaponOwner.Hunter;
            ImGui.SameLine();
            ImGui.TextColored(Dim, "  Aim");
            ImGui.SameLine();
            if (ImGui.RadioButton("at you##weapon-aim", _weaponAim == WeaponAim.AtHunter)) _weaponAim = WeaponAim.AtHunter;
            ImGui.SameLine();
            if (ImGui.RadioButton("ahead##weapon-aim", _weaponAim == WeaponAim.Ahead)) _weaponAim = WeaponAim.Ahead;
            float height = _weaponHeight, ahead = _weaponAhead, interval = _weaponInterval;
            if (Slider220("Height##weapon", ref height, 0, 1000, "%.0f cm", 200)) _weaponHeight = height;
            if (Slider220("Ahead##weapon", ref ahead, -500, 1500, "%.0f cm", 300)) _weaponAhead = ahead;
            if (Slider220("Every##weapon", ref interval, .2f, 10, "%.1f s", 2)) _weaponInterval = interval;
            if (ImGui.Button("Fire once (Ctrl+O)")) _requests.Enqueue(FireWeaponSafely);
            ImGui.SameLine();
            bool auto = _weaponAuto;
            if (ImGui.Checkbox("Auto-fire (Ctrl+Shift+O)", ref auto)) _requests.Enqueue(_ => ToggleWeaponAuto());
            var status = _weaponStatus;
            if (status.Length > 0) ImGui.TextColored(Dim, status);
            if (ResetButton("Reset monster weapons")) _requests.Enqueue(_ => { ResetWeapons(); Say("Monster weapon options reset."); });
        }

        if (ImGui.CollapsingHeader("Scenario##HunterTools"))
        {
            ImGui.TextColored(Dim, "Records the mod's own actions (not your moves) and plays them back.");
            if (_recording)
            {
                if (ImGui.Button("Stop recording")) _requests.Enqueue(_ => StopRecording());
            }
            else if (ImGui.Button("Record (Ctrl+Shift+Y)")) _requests.Enqueue(StartRecording);
            ImGui.SameLine();
            if (_playing) { if (ImGui.Button("Stop playing")) _requests.Enqueue(_ => StopPlaying("Scenario stopped.")); }
            else if (ImGui.Button("Play (Ctrl+Y)")) _requests.Enqueue(_ => StartPlaying());
            ImGui.SameLine();
            ImGui.TextColored(_recording || _playing ? Accent : Faint, _scenarioStatus.Length > 0 ? _scenarioStatus : _scenarioName.Length > 0 ? _scenarioName : "no name");
            bool places = _recordPlaces, play = _playPlaces;
            if (ImGui.Checkbox("Record my position", ref places)) _recordPlaces = places;
            ImGui.SameLine();
            if (ImGui.Checkbox("Replay positions", ref play)) _playPlaces = play;
            ScenarioText.Step[] steps;
            lock (_scenarioGate) steps = _steps.ToArray();
            if (steps.Length > 0 && ImGui.BeginChild("##scenario-steps", new Vector2(0, MathF.Min(160, 18 * steps.Length + 8)), ImGuiChildFlags.Border))
            {
                float clock = 0;
                for (int i = 0; i < steps.Length; i++)
                {
                    clock += steps[i].Delay;
                    bool done = _playing && i < _playIndex;
                    ImGui.TextColored(done ? Faint : Dim, $"{clock,6:0.0}s");
                    ImGui.SameLine();
                    ImGui.TextColored(done ? Faint : ValueColor, steps[i].Line);
                }
                ImGui.EndChild();
            }
            ImGui.SetNextItemWidth(160);
            ImGui.InputTextWithHint("##scenario-name", "name", ref _scenarioInput, 64);
            ImGui.SameLine();
            var saveName = _scenarioInput.Length > 0 ? _scenarioInput : _scenarioName.Length > 0 ? _scenarioName : $"scenario {DateTime.Now:yyyy-MM-dd HH-mm}";
            if (ImGui.Button("Save")) { _requests.Enqueue(_ => SaveScenario(saveName)); _scenarioFiles = []; }
            ImGui.SameLine();
            if (ImGui.SmallButton("Open folder")) { try { Directory.CreateDirectory(ScenarioFolder); System.Diagnostics.Process.Start("explorer.exe", ScenarioFolder); } catch { } }
            if (_scenarioFiles.Length == 0 || ImGui.IsWindowAppearing()) _scenarioFiles = SavedScenarios();
            foreach (var file in _scenarioFiles.Take(20))
            {
                if (ImGui.SmallButton($"Load##scenario-{file}")) _requests.Enqueue(_ => LoadScenario(file));
                ImGui.SameLine();
                ImGui.TextColored(file == _scenarioName ? Accent : Dim, file);
            }
        }

        if (ImGui.CollapsingHeader("Saved positions##HunterTools"))
        {
            var positions = _mapPositions;
            if (_stage < 0) ImGui.TextColored(Faint, "No map.");
            else
            {
                ImGui.SetNextItemWidth(220);
                ImGui.InputTextWithHint("##position-name", "name (optional)", ref _positionName, 40);
                ImGui.SameLine();
                var name = _positionName;
                if (ImGui.Button("Save here")) { _requests.Enqueue(player => SavePositionNamed(player, name)); _positionName = ""; }
                if (positions.Length == 0) ImGui.TextColored(Faint, "No position saved on this map.");
                for (int i = 0; i < positions.Length; i++)
                {
                    var index = i;
                    if (ImGui.SmallButton($"Go##position{i}")) _requests.Enqueue(player => GoToPosition(player, index));
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"Delete##position{i}")) _requests.Enqueue(_ => DeletePosition(index));
                    ImGui.SameLine();
                    ImGui.TextUnformatted(positions[i].Name);
                }
            }
        }

        if (ImGui.CollapsingHeader("Mantles##HunterTools"))
        {
            bool noCooldown = _noToolCooldown, endless = _endlessTools;
            if (ImGui.Checkbox("No cooldown", ref noCooldown)) _requests.Enqueue(_ => ToggleToolCooldown());
            ImGui.SameLine();
            if (ImGui.Checkbox("Never run out", ref endless)) _requests.Enqueue(_ => ToggleEndlessTools());
            var status = _toolStatus;
            if (status.Length > 0) ImGui.TextColored(Dim, status);
            if (ResetButton("Reset mantles")) _requests.Enqueue(_ => { ResetMantles(); Say("Mantle options reset."); });
        }

        if (ImGui.CollapsingHeader("Camera##HunterTools"))
        {
            float fov = _fovFactor * 100, distance = _distanceFactor * 100;
            bool changed = Slider220("Field of view##camera", ref fov, ToolRules.MinFovFactor * 100, ToolRules.MaxFovFactor * 100, "%.0f%%", 100);
            changed |= Slider220("Distance##camera", ref distance, ToolRules.MinDistanceFactor * 100, ToolRules.MaxDistanceFactor * 100, "%.0f%%", 100);
            if (changed) SetCameraFactors(MathF.Abs(fov - 100) < 1 ? 1 : fov / 100, MathF.Abs(distance - 100) < 1 ? 1 : distance / 100);
            if (ResetButton("Reset camera")) SetCameraFactors(1, 1);
            if (_freecam is not null) { ImGui.SameLine(); ImGui.TextColored(Faint, "paused during freecam"); }
            else if (_cameraStatus is { Length: > 0 } cameraStatus) { ImGui.SameLine(); ImGui.TextColored(Faint, cameraStatus); }
        }

        if (ImGui.CollapsingHeader("Window##HunterTools", ImGuiTreeNodeFlags.DefaultOpen))
        {
            bool visible = _visible, keys = settings.ShowKeys;
            if (ImGui.Checkbox("Show status window (Insert)", ref visible)) SetVisible(visible);
            ImGui.SameLine();
            if (ImGui.Checkbox("Key hints", ref keys)) { settings.ShowKeys = keys; SaveSettings(); }
            float background = settings.Background * 100, content = settings.Content * 100;
            var defaults = new WindowSettings();
            if (Slider220("Background##opacity", ref background, 0, 100, "%.0f%%", defaults.Background * 100)) settings.Background = background / 100;
            if (Slider.Done) SaveSettings();
            if (Slider220("Text##opacity", ref content, ToolRules.MinContent * 100, 100, "%.0f%%", defaults.Content * 100)) settings.Content = content / 100;
            if (Slider.Done) SaveSettings();
            if (ResetButton("Reset look and position"))
            {
                _settings = new WindowSettings { Visible = _visible, ShowKeys = settings.ShowKeys };
                _resetWindow = true;
                SaveSettings();
            }
        }
        ImGui.PopStyleColor(3);
    }
}
