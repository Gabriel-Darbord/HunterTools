using System.Diagnostics;

using System.Numerics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Scenarios (0.19.0): record the mod's own actions and play them back, for
// staged fights and showcase videos. Recording notes each action you trigger
// (keys or F9) with the time since the previous one, and, if asked, where your
// hunter stands: a "place" step is added before an action when the hunter has
// moved more than 1.5 m or turned more than 15 degrees since the last one.
// Playback runs the steps on the game thread with the same waits, after a
// 3 second countdown; your own moves and attacks are never recorded or played.
// Steps name the monster by species ("target Diablos": the nearest one alive),
// so a scenario works in any quest with that monster.
// Saved as text, one step per line (ScenarioText), in
// %APPDATA%\HunterTools\scenarios\<name>.txt.
public sealed partial class Plugin
{
    private static readonly string ScenarioFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HunterTools", "scenarios");
    private const float PlaceDistance = 150, PlaceTurn = 15, MergeSeconds = 1, Countdown = 3;
    private const int MaxSteps = 2000;

    private readonly object _scenarioGate = new();
    private List<ScenarioText.Step> _steps = new();
    private volatile bool _recording, _playing;
    private volatile bool _recordPlaces = true, _playPlaces = true;
    private long _lastStepAt;                 // recording: timestamp of the last step
    private Vector3? _lastPlace;
    private string _lastTargetLine = "";   // a target step is written only when the target changes
    private float _lastPlaceYaw;
    private int _playIndex;
    private double _playClock, _playNextAt;
    private volatile string _scenarioName = "", _scenarioStatus = "";
    private int _lastCountdown;

    private static double Seconds(long from, long to) => (to - from) / (double)Stopwatch.Frequency;

    // Called by each recordable action, on the game thread, after it succeeded.
    private void Rec(string line, bool merge = false)
    {
        if (!_recording) return;
        if (ScenarioText.Verb(line) == "target") { if (line == _lastTargetLine) return; _lastTargetLine = line; }
        long now = Stopwatch.GetTimestamp();
        lock (_scenarioGate)
        {
            if (_steps.Count >= MaxSteps) { _recording = false; Say($"Recording stopped: {MaxSteps} steps at most."); return; }
            float delay = (float)Seconds(_lastStepAt, now);
            if (merge && _steps.Count > 0 && ScenarioText.Verb(_steps[^1].Line) == ScenarioText.Verb(line) && delay < MergeSeconds)
            {
                _steps[^1] = _steps[^1] with { Line = line };   // a slider being dragged: keep its last value
                _lastStepAt = now;
                return;
            }
            if (_recordPlaces && CurrentPlayer() is { } player && PlaceStep(player) is { } place)
            {
                _steps.Add(new(delay, place));
                delay = 0;
            }
            _steps.Add(new(delay, line));
            _lastStepAt = now;
        }
    }

    private string? PlaceStep(Player player)
    {
        var position = player.Position;
        if (!FlightRules.Finite(position)) return null;
        var forward = player.Forward;
        float yaw = MathF.Atan2(forward.X, forward.Z) * 180 / MathF.PI;
        if (_lastPlace is { } last && Vector3.Distance(last, position) < PlaceDistance && MathF.Abs(ToolRules.AngleDifference(yaw, _lastPlaceYaw)) < PlaceTurn) return null;
        _lastPlace = position;
        _lastPlaceYaw = yaw;
        return ScenarioText.Place(position, yaw);
    }

    private void RecTarget(Monster monster) => Rec("target " + MonsterName(monster));
    private static string OnOff(bool on) => on ? "on" : "off";

    private void StartRecording(Player player)
    {
        if (_playing) { Say("Stop the playback first."); return; }
        lock (_scenarioGate) { _steps = new(); _lastStepAt = Stopwatch.GetTimestamp(); _lastPlace = null; _lastTargetLine = ""; }
        _recording = true;
        _scenarioName = "";
        if (_recordPlaces && PlaceStep(player) is { } place) lock (_scenarioGate) _steps.Add(new(0, place));
        if (_target != 0 && Monsters(player).FirstOrDefault(m => m.Instance == _target) is { } target)
            lock (_scenarioGate) { _lastTargetLine = "target " + MonsterName(target); _steps.Add(new(0, _lastTargetLine)); }
        Say("Recording: use the mod as usual; F9 or Ctrl+Shift+Y to stop.");
    }

    private void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        int count; float length;
        lock (_scenarioGate) { count = _steps.Count; length = _steps.Sum(s => s.Delay); }
        Say($"Recorded {count} steps, {length:0.0} s. Ctrl+Y plays it.");
    }

    private void StartPlaying()
    {
        if (_recording) StopRecording();
        lock (_scenarioGate) if (_steps.Count == 0) { Say("No scenario: record or load one first."); return; }
        _playIndex = 0;
        _playClock = -Countdown;
        _playNextAt = 0;
        _lastCountdown = int.MaxValue;
        _playing = true;
    }

    private void StopPlaying(string why)
    {
        if (!_playing) return;
        _playing = false;
        _scenarioStatus = "";
        Say(why);
    }

    // Game thread, every frame.
    private void UpdateScenario(Player? player, float delta)
    {
        if (!_playing) { _scenarioStatus = _recording ? $"REC {StepCount()} steps" : ""; return; }
        if (player is null) { StopPlaying("Scenario stopped: no hunter."); return; }
        _playClock += Math.Clamp(delta, 0, .25);
        if (_playClock < 0)
        {
            int left = (int)Math.Ceiling(-_playClock);
            if (left != _lastCountdown) { _lastCountdown = left; Say($"Scenario starts in {left}..."); }
            _scenarioStatus = $"starts in {left}";
            return;
        }
        while (true)
        {
            ScenarioText.Step step;
            int total;
            lock (_scenarioGate)
            {
                total = _steps.Count;
                if (_playIndex >= total) { StopPlaying("Scenario finished."); return; }
                step = _steps[_playIndex];
            }
            if (_playClock < _playNextAt + step.Delay) break;
            _playNextAt += step.Delay;
            _playIndex++;
            try { Perform(player, step.Line); }
            catch (Exception error) { Log.Error($"[HunterTools] Scenario step {_playIndex} \"{step.Line}\": {error.Message}"); }
            _scenarioStatus = $"PLAY {_playIndex}/{total}";
        }
    }

    private int StepCount() { lock (_scenarioGate) return _steps.Count; }

    // One step, on the game thread. Unknown steps are logged and skipped.
    private void Perform(Player player, string line)
    {
        var verb = ScenarioText.Verb(line);
        var rest = line.Length > verb.Length ? line[(verb.Length + 1)..].Trim() : "";
        bool on = rest == "on";
        switch (verb)
        {
            case "place":
                if (!_playPlaces) return;
                if (!ScenarioText.TryPlace(rest, out var position, out var yaw)) break;
                MoveHunter(player, position);
                if (!_flight.Active)
                {
                    var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
                    player.Rotation = new SharpPluginLoader.Core.MtTypes.MtQuaternion(q.X, q.Y, q.Z, q.W);
                }
                return;
            case "target":
            {
                var monsters = Monsters(player);
                var pick = monsters.FirstOrDefault(m => MonsterName(m) == rest) ?? monsters.FirstOrDefault();
                if (pick is null) { Say("Scenario: no monster here."); return; }
                _target = pick.Instance;
                if (MonsterName(pick) != rest) Say($"Scenario: no {rest}, using {MonsterName(pick)}.");
                return;
            }
            case "teleport-to-target": TeleportToTarget(player); return;
            case "turn": if (rest == "me") TurnHunterToTarget(player); else TurnTargetToHunter(player); return;
            case "inflict":
                if (Enum.TryParse<MonsterAilment>(rest, true, out var ailment)) { InflictOnTarget(player, ailment); return; }
                break;
            case "health-percent":
                if (ScenarioText.TryNumber(rest, out var percent)) { SetTargetHealth(player, (_, max) => ToolRules.HealthAt(max, percent), "set"); return; }
                break;
            case "health-numbers":
            {
                var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && ScenarioText.TryNumber(parts[0], out var now) && ScenarioText.TryNumber(parts[1], out var max)) { SetTargetHealthNumbers(player, now, max); return; }
                break;
            }
            case "freeze":
                if (TargetMonster(player) is { } frozen && _frozen.ContainsKey(frozen.Instance) != on) ToggleFreeze(player);
                return;
            case "freeze-all":
            {
                var monsters = Monsters(player);
                if (monsters.Length > 0 && monsters.All(m => _frozen.ContainsKey(m.Instance)) != on) ToggleFreezeAll(player);
                return;
            }
            case "kill": KillTarget(player); return;
            case "kill-all": KillAll(player); return;
            case "bullet-time": if (BulletTime != on) ToggleBulletTime(); return;
            case "monster-speed": if (ScenarioText.TryNumber(rest, out var monsterSpeed)) { _bulletTimeBefore = null; SetMonsterSpeed(ToolRules.SpeedFactor(monsterSpeed)); return; } break;
            case "hunter-speed": if (ScenarioText.TryNumber(rest, out var hunterSpeed)) { SetHunterSpeed(ToolRules.SpeedFactor(hunterSpeed)); return; } break;
            case "godmode": if (_godmode != on) ToggleGodmode(); return;
            case "stamina": if (_stamina != on) ToggleStamina(); return;
            case "no-knockback": if (_noKnockback != on) ToggleNoKnockback(); return;
            case "no-affliction": if (_noAffliction != on) ToggleNoAffliction(); return;
            case "keep-parts-weak": if (_keepPartsWeak != on) ToggleKeepPartsWeak(); return;
            case "weaken-parts":
                if (rest == "all") { WeakenParts(player, -1, false); return; }
                if (rest.Split(' ') is [var kindWord and ("break" or "flinch"), var number] && int.TryParse(number, System.Globalization.CultureInfo.InvariantCulture, out var partNumber) && partNumber >= 1)
                { WeakenParts(player, partNumber - 1, kindWord == "break"); return; }
                break;
            case "monster-stamina": if (_monsterStamina != on) ToggleMonsterStamina(); return;
            case "monster-no-knockback": if (_monsterNoKnockback != on) ToggleMonsterNoKnockback(); return;
            case "hits-give":
            {
                int at = Array.IndexOf(HunterAilmentChoices, rest);
                if (at >= 0) { SetHunterAilment(at == 0 ? -1 : HunterAilmentFields[at - 1]); return; }
                break;
            }
            case "freecam":
                if (on && _freecam is null) BeginFreecam(player);
                else if (!on && _freecam is not null) EndFreecam("scenario");
                return;
            case "say": Say(rest); return;
        }
        Log.Info($"[HunterTools] Scenario step not understood, skipped: \"{line}\".");
    }

    private void ToggleGodmode()
    {
        if (_guard is null) { Say("Godmode unavailable: " + _guardError); return; }
        _godmode = !_godmode;
        Say(_godmode ? "Godmode on." : "Godmode off.");
        Rec("godmode " + OnOff(_godmode));
    }

    // ---- files ------------------------------------------------------------------

    private static string SafeName(string name)
    {
        var clean = new string(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        return clean.Length == 0 ? "scenario" : clean.Length > 60 ? clean[..60] : clean;
    }

    private void SaveScenario(string name)
    {
        ScenarioText.Step[] steps;
        lock (_scenarioGate) steps = _steps.ToArray();
        if (steps.Length == 0) { Say("Nothing to save: record a scenario first."); return; }
        try
        {
            Directory.CreateDirectory(ScenarioFolder);
            var file = SafeName(name);
            File.WriteAllText(Path.Combine(ScenarioFolder, file + ".txt"),
                $"# HunterTools scenario \"{file}\", {DateTime.Now:yyyy-MM-dd HH:mm}. One step per line: +seconds to wait, then the step.\n" + ScenarioText.Format(steps));
            _scenarioName = file;
            Say($"Scenario saved: {file} ({steps.Length} steps).");
        }
        catch (Exception error) { Say($"Scenario not saved: {error.Message}"); }
    }

    private void LoadScenario(string file)
    {
        if (_recording || _playing) { Say("Stop recording or playback first."); return; }
        try
        {
            var (steps, problems) = ScenarioText.Parse(File.ReadAllText(Path.Combine(ScenarioFolder, file + ".txt")));
            lock (_scenarioGate) _steps = steps.Take(MaxSteps).ToList();
            _scenarioName = file;
            foreach (var problem in problems.Take(10)) Log.Info($"[HunterTools] Scenario {file}: {problem}");
            Say($"Scenario loaded: {file}, {steps.Count} steps" + (problems.Count > 0 ? $", {problems.Count} lines skipped (see the log)." : "."));
        }
        catch (Exception error) { Say($"Scenario not loaded: {error.Message}"); }
    }

    private static string[] SavedScenarios()
    {
        try { return Directory.Exists(ScenarioFolder) ? Directory.GetFiles(ScenarioFolder, "*.txt").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order().ToArray() : []; }
        catch { return []; }
    }
}
