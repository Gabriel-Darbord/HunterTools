using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using ImGuiNET;
using SharpPluginLoader.Core;

namespace HunterTools;

// The status window (top left, Insert hides it): ImGui through
// SharpPluginLoader. Rows are built on the game thread (Publish) and drawn on
// the render thread. Look and opacity settings are kept in
// %APPDATA%\HunterTools\settings.json, outside the game folder.
public sealed partial class Plugin
{
    private enum Tone { Off, On, Value, Alert }
    private readonly record struct Row(string Name, string State, Tone Tone, string Keys, bool Header = false);
    private volatile Row[] _rows = [];
    private volatile string _noticeShown = "";
    private volatile bool _resetWindow;

    private WindowSettings _settings = new();
    private readonly object _settingsGate = new();
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HunterTools", "settings.json");

    private static readonly Vector4 Accent = new(.95f, .62f, .25f, 1), Dim = new(.62f, .64f, .70f, 1), Faint = new(.45f, .47f, .52f, 1),
        OnColor = new(.45f, .88f, .50f, 1), ValueColor = new(.93f, .93f, .96f, 1);

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath) && JsonSerializer.Deserialize<WindowSettings>(File.ReadAllText(SettingsPath)) is { } loaded)
                _settings = ToolRules.Sanitize(loaded);
        }
        catch (Exception error) { Log.Error($"[HunterTools] Settings not read, using defaults: {error.Message}"); }
        _visible = _settings.Visible;
    }

    private void SaveSettings()
    {
        lock (_settingsGate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                var temporary = SettingsPath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, SettingsPath, true);
            }
            catch (Exception error) { Log.Error($"[HunterTools] Settings not saved: {error.Message}"); }
        }
    }

    private void SetVisible(bool visible) { _visible = visible; _settings.Visible = visible; SaveSettings(); }

    // Ctrl+PageUp/PageDown: background opacity; with Shift: text opacity.
    private void StepOpacity(int direction, bool content)
    {
        if (content) _settings.Content = ToolRules.StepOpacity(_settings.Content, direction, ToolRules.MinContent);
        else _settings.Background = ToolRules.StepOpacity(_settings.Background, direction, 0);
        SaveSettings();
        Say(content ? $"Text opacity {_settings.Content * 100:0}%." : $"Background opacity {_settings.Background * 100:0}%.");
    }

    private void Publish()
    {
        var player = CurrentPlayer();
        PublishMenu(player);
        _noticeShown = _notice.Length > 0 && Stopwatch.GetTimestamp() < _noticeUntil ? _notice : "";
        if (!_visible) { _rows = []; return; }
        var target = player is null ? null : Monsters(player).FirstOrDefault(m => m.Instance == _target);
        var shown = player is null ? null : target ?? TargetMonster(player);
        float health = shown is null ? float.NaN : SafeHealth(shown) / shown.MaxHealth * 100;
        static Row Toggle(string name, bool on, string keys, string onText = "ON") => new(name, on ? onText : "off", on ? Tone.On : Tone.Off, keys);

        _rows =
        [
            new("HUNTER", "", Tone.Off, "", true),
            player is null ? new("Position", "no hunter", Tone.Off, "")
                : new(_freecam is null ? "Position" : "Camera", ToolRules.FormatPosition(CopyPosition(player)), Tone.Value, "Ctrl+P copy"),
            _guard is null ? new("Godmode", "unavailable", Tone.Alert, "") : Toggle("Godmode", _godmode, "Ctrl+G"),
            Toggle("Stamina", _stamina, "Ctrl+E", "INFINITE"),
            Toggle("Knockback", _noKnockback, "F9", "NONE"),
            Toggle("Afflictions", _noAffliction, "F9", "NONE"),
            _recording || _playing ? new("Scenario", _scenarioStatus, Tone.Alert, "Ctrl+Y play/stop  +Shift record") : new("Scenario", StepCount() > 0 ? $"{StepCount()} steps" : "none", Tone.Off, "Ctrl+Y play  Ctrl+Shift+Y record"),
            _autoFire ? new("Auto fire", AutoFireState(), Tone.On, "F9") : new("Auto fire", "off", Tone.Off, "F9"),
            _snipeSpeed == 1 ? new("Snipe speed", "normal", Tone.Off, "F9") : new("Snipe speed", $"x{_snipeSpeed:0.##}", Tone.Alert, "F9"),
            _fireSpeed == 1 ? new("Fire speed", "normal", Tone.Off, "F9") : new("Fire speed", $"x{_fireSpeed:0.##}" + (_firing ? $", FIRING {_shotRate:0}/s" : ""), Tone.Alert, "F9"),
            _bottomlessClip || _infiniteAmmo
                ? new("Ammo", (_infiniteAmmo && _bottomlessClip ? "INFINITE, NO RELOAD" : _infiniteAmmo ? "INFINITE" : "NO RELOAD") + (_ammoStatus.Length > 0 ? $" ({_ammoStatus})" : ""), Tone.On, "F9")
                : new("Ammo", "normal", Tone.Off, "F9"),
            new("Speed", _hunterSpeed == 1 ? "normal" : $"x{_hunterSpeed:0.##}", _hunterSpeed == 1 ? Tone.Off : Tone.Alert, "Ctrl+R slower  +Shift faster"),
            Toggle("Flight", _flight.Active, _flightSpeed == 1 ? "Ctrl+F  ZQSD  F/V  Shift" : $"Ctrl+F  ZQSD  F/V  Shift  (speed x{_flightSpeed:0.##})"),
            Toggle("Freecam", _freecam is not null, "Ctrl+C  mouse  ZQSD  F/V  wheel", $"ON  x{_freecamSpeed:0.##}"),
            new("Saved", _saved is null ? "none" : "yes", _saved is null ? Tone.Off : Tone.Value, "Ctrl+K save  Ctrl+L return  F9 list"),
            _noToolCooldown || _endlessTools
                ? new("Mantles", (_noToolCooldown && _endlessTools ? "no cooldown, endless" : _noToolCooldown ? "no cooldown" : "endless") + (_toolStatus.Length > 0 ? $" ({_toolStatus})" : ""), Tone.On, "F9")
                : new("Mantles", "normal", Tone.Off, "F9"),
            _monsterStamina || _monsterNoKnockback ? new("Monster perks", string.Join(", ", new[] { _monsterStamina ? "infinite stamina" : "", _monsterNoKnockback ? "no knockback" : "" }.Where(s => s.Length > 0)), Tone.Alert, "F9") : new("Monster perks", "none", Tone.Off, "F9"),
            DamageChanged ? new("Damage", DamageSummary(), Tone.Alert, "F9") : new("Damage", "normal", Tone.Off, "F9"),
            _fovFactor == 1 && _distanceFactor == 1 ? new("Camera", "normal", Tone.Off, "F9")
                : new("Camera", $"view {_fovFactor * 100:0}%, distance {_distanceFactor * 100:0}%", Tone.On, "F9"),
            new("MONSTERS", "", Tone.Off, "", true),
            target is null ? new("Target", "nearest", Tone.Off, "Ctrl+N next  Ctrl+T go")
                : new("Target", $"{MonsterName(target)}, {Vector3.Distance(target.Position, player!.Position) / 100:0} m", Tone.Value, "Ctrl+N next  Ctrl+T go"),
            shown is null ? new("Monster", "none", Tone.Off, "")
                : _frozen.ContainsKey(shown.Instance) ? new("Monster", $"{MonsterName(shown)}, {health:0}%, FROZEN", Tone.Alert, "Ctrl+J freeze  Ctrl+H half  Ctrl+End kill  (+Shift: all)")
                : new("Monster", $"{MonsterName(shown)}, {health:0}%", Tone.Value, "Ctrl+J freeze  Ctrl+H half  Ctrl+End kill  (+Shift: all)"),
            _keepPartsWeak ? new("Parts", "kept weak", Tone.Alert, "F9") : new("Parts", "normal", Tone.Off, "F9"),
            new("Speed", _monsterSpeed == 1 ? "normal" : BulletTime ? "BULLET TIME x0.25" : $"x{_monsterSpeed:0.##}", _monsterSpeed == 1 ? Tone.Off : Tone.Alert, "Ctrl+M slower  +Shift faster  Ctrl+U bullet time"),
            _weaponAuto ? new("Weapon", $"auto-fire shell {_weaponShell} every {_weaponInterval:0.#} s", Tone.Alert, "Ctrl+O fire  +Shift auto")
                : new("Weapon", _weaponShellCount > 0 ? $"shell {_weaponShell} of {_weaponShellCount}" : "no shells", Tone.Off, "Ctrl+O fire  +Shift auto"),
            Toggle("Hitboxes", _hitboxes, "Ctrl+B", _hitboxes ? _hitboxStats : "ON"),
            new("Frame", $"{_frameMs:0.0} ms  ({(_frameMs > 0 ? 1000 / _frameMs : 0):0} fps), tools {_toolsMs:0.00} ms",
                _frameMs > 34 ? Tone.Alert : Tone.Off, ""),
        ];
    }

    private static Vector4 Color(Tone tone) => tone switch
    {
        Tone.On => OnColor, Tone.Alert => Accent, Tone.Value => ValueColor, _ => Faint,
    };

    public void OnImGuiFreeRender()
    {
        _imguiWantsMouse = ImGui.GetIO().WantCaptureMouse;
        _cursor.Render();
        _pad.Render();
        if (_clipboard is { } text) { _clipboard = null; ImGui.SetClipboardText(text); }
        var rows = _rows;
        if (rows.Length == 0) return;
        var settings = _settings;

        ImGui.SetNextWindowPos(new Vector2(settings.X, settings.Y), _resetWindow ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
        _resetWindow = false;
        ImGui.SetNextWindowBgAlpha(settings.Background);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, settings.Content);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 8);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(10, 2));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.06f, .065f, .08f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(Accent.X, Accent.Y, Accent.Z, .35f * settings.Background + .1f));
        ImGui.PushStyleColor(ImGuiCol.TitleBg, new Vector4(.16f, .11f, .06f, settings.Background));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, new Vector4(.24f, .15f, .07f, settings.Background));
        ImGui.PushStyleColor(ImGuiCol.Text, ValueColor);

        // The title bar X hides the window like Insert (Insert or the F9 menu brings it back).
        var open = true;
        if (ImGui.Begin(Title + "###HunterToolsStatus", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoSavedSettings))
        {
            if (ImGui.BeginTable("rows", settings.ShowKeys ? 3 : 2, ImGuiTableFlags.SizingFixedFit))
            {
                foreach (var row in rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    if (row.Header)
                    {
                        if (row.Name != rows[0].Name) ImGui.Dummy(new Vector2(0, 4));
                        ImGui.TextColored(Accent, row.Name);
                        continue;
                    }
                    ImGui.TextColored(Dim, row.Name);
                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextColored(Color(row.Tone), row.State);
                    if (settings.ShowKeys) { ImGui.TableSetColumnIndex(2); ImGui.TextColored(Faint, row.Keys); }
                }
                ImGui.EndTable();
            }
            if (_noticeShown is { Length: > 0 } notice)
            {
                ImGui.Separator();
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 460);
                ImGui.TextColored(Accent, notice);
                ImGui.PopTextWrapPos();
            }
            if (settings.ShowKeys) ImGui.TextColored(Faint, "Insert hides   F9 more   Ctrl+PgUp/PgDn opacity");

            // Remember where the window was dragged (once the mouse is released).
            var position = ImGui.GetWindowPos();
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && Vector2.Distance(position, new Vector2(settings.X, settings.Y)) > 1)
            {
                settings.X = position.X; settings.Y = position.Y;
                SaveSettings();
            }
        }
        ImGui.End();
        ImGui.PopStyleColor(5);
        ImGui.PopStyleVar(5);
        if (!open) SetVisible(false);
    }
}
