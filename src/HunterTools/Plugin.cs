using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.IO;
using SharpPluginLoader.Core.Memory;
using SharpPluginLoader.Core.MtTypes;

namespace HunterTools;

// Test tools: godmode, free flight, freecam, teleport, position copy,
// infinite stamina, monster freeze/health/kill, monster speed (slow/fast) and
// hitboxes. Local only: the game is not told about any of it, so
// other players may see your hunter jump around. Everything is restored when
// switched off, at quest/stage changes and on unload.
public sealed partial class Plugin : IPlugin
{
    public string Name => "HunterTools";
    public string Author => "HunterTools";
    private static readonly string Title = $"HunterTools {typeof(Plugin).Assembly.GetName().Version!.ToString(3)}";

    private const int VkShift = 0x10, VkControl = 0x11, VkInsert = 0x2D, VkEnd = 0x23;
    private readonly object _gate = new();
    private HealthGuard? _guard;
    private string _guardError = "";
    private bool _godmode, _visible = true, _stamina;

    private readonly FlightMotor _flight = new();
    private nint _heldPlayer;        // hunter whose update we paused (flight or freecam)

    private nint _target;            // selected monster (address used only as a lookup key)
    private Vector3? _saved;
    private string _notice = "";
    private long _noticeUntil;
    private volatile string[] _lines = [];
    private readonly Dictionary<int, bool> _keys = new();

    public void OnLoad()
    {
        try
        {
            var image = Process.GetCurrentProcess().MainModule!.BaseAddress;
            _guard = new HealthGuard(image);
            Log.Info("[HunterTools] Health guard ready.");
        }
        catch (Exception error) { _guardError = error.Message; Log.Error($"[HunterTools] Godmode unavailable: {error.Message}"); }
    }

    public void OnUnload()
    {
        lock (_gate)
        {
            EndFreecam("unload");
            EndFlight("unload");
            try { RestoreMonsters(); } catch (Exception error) { Log.Error($"[HunterTools] Monster restore failed: {error.Message}"); }
            _shapes = [];
            _guard?.Dispose(); _guard = null;
        }
    }

    // ---- frame ------------------------------------------------------------

    public void OnUpdate(float deltaTime)
    {
        lock (_gate)
        {
            try { Update(deltaTime); }
            catch (Exception error)
            {
                EndFreecam("error");
                EndFlight("error");
                Say("Stopped after an error; see the log.");
                Log.Error($"[HunterTools] {error}");
            }
            Publish();
        }
    }

    public void OnQuestLeave(int questId) { lock (_gate) { _frozen.Clear(); _speeds.Clear(); _target = 0; } }

    private void Update(float delta)
    {
        bool focused = GameHasFocus();
        bool ctrl = focused && Down(VkControl);
        if (Edge(VkInsert, focused)) _visible = !_visible;
        bool godKey = Edge('G', ctrl), flyKey = Edge('F', ctrl), nextKey = Edge('N', ctrl), tpKey = Edge('T', ctrl),
            saveKey = Edge('K', ctrl), returnKey = Edge('L', ctrl), camKey = Edge('C', ctrl),
            copyKey = Edge('P', ctrl), freezeKey = Edge('J', ctrl), halveKey = Edge('H', ctrl), killKey = Edge(VkEnd, ctrl),
            speedKey = Edge('M', ctrl), staminaKey = Edge('E', ctrl), hitboxKey = Edge('B', ctrl);

        var player = CurrentPlayer();
        _guard?.Protect(_godmode && player is not null && TryReadPointer(player.Instance + 0x7630, out var health) ? health : 0);

        if (godKey)
        {
            if (_guard is null) Say("Godmode unavailable: " + _guardError);
            else { _godmode = !_godmode; Say(_godmode ? "Godmode on." : "Godmode off."); }
        }
        if (staminaKey) ToggleStamina();
        if (hitboxKey) ToggleHitboxes();
        if (speedKey) StepMonsterSpeed(Down(VkShift) ? 1 : -1);
        UpdateMonsters();
        RunRequests(player);
        CollectHitboxes(player);
        if (player is null) { EndFreecam("no_hunter"); EndFlight("no_hunter"); return; }
        if (_stamina) RefillStamina(player);
        if (copyKey) RequestCopy(player);
        if (freezeKey) ToggleFreeze(player);
        if (halveKey) SetTargetHealth(player, (health, _) => ToolRules.Halve(health), "halved");
        if (killKey) KillTarget(player);
        if (camKey) { if (_freecam is not null) EndFreecam("key"); else BeginFreecam(player); }
        if (flyKey) { if (_flight.Active) EndFlight("key"); else BeginFlight(player); }
        if (nextKey) NextTarget(player);
        if (tpKey) { if (_freecam is { } cam) { MoveHunter(player, cam.Eye); Say("Hunter moved to the camera."); } else TeleportToTarget(player); }
        if (saveKey) { _saved = player.Position; Say("Position saved."); }
        if (returnKey)
        {
            if (_saved is { } saved) { MoveHunter(player, saved); Say("Back to the saved position."); }
            else Say("No saved position (Ctrl+K saves one).");
        }
        UpdateFreecam(player, delta, focused && !ctrl);
        UpdateFlight(player, delta, focused && !ctrl && _freecam is null);
    }

    // ---- stamina --------------------------------------------------------------

    // The hunter's vitals component (player+0x7630) holds health at +0x64 and
    // max health at +0x60 (SharpPluginLoader's Player.Health), stamina at
    // +0x12C and max stamina at +0x130 (HunterPie's MHWHudStructure, read at
    // the same component for game build 421810). Stamina is set to its max
    // every frame; both maxima are checked first.
    private void ToggleStamina() { _stamina = !_stamina; Say(_stamina ? "Infinite stamina on." : "Infinite stamina off."); }

    private void RefillStamina(Player player)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (!TryReadPointer(player.Instance + 0x7630, out var vitals) || !TryReadBytes(vitals + 0x60, bytes) ||
            !ToolRules.PlausibleVital(BitConverter.ToSingle(bytes)) || !TryReadBytes(vitals + 0x130, bytes)) return;
        var max = BitConverter.ToSingle(bytes);
        if (!ToolRules.PlausibleVital(max)) { _stamina = false; Say("Infinite stamina off: stamina not found."); return; }
        MemoryUtil.GetRef<float>(vitals + 0x12C) = max;
    }

    // ---- flight -------------------------------------------------------------

    private void BeginFlight(Player player)
    {
        if (!(player.Move || _heldPlayer == player.Instance) || !(player.Health > 0) || !FlightRules.Finite(player.Position) || !CameraYaw(out var yaw) ||
            !_flight.Begin(player.Position, new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw))))
        { Say("Flight unavailable right now."); return; }
        HoldHunter(player);
        Say("Flight on: ZQSD move, F/V up/down, Shift faster.");
    }

    private void EndFlight(string reason)
    {
        if (!_flight.Active) return;
        _flight.Reset();
        ReleaseHunter();
        if (reason != "unload") Say("Flight off.");
    }

    // The hunter's own update (input, gravity) is paused while flying or in
    // freecam, and resumed once neither needs it.
    private void HoldHunter(Player player)
    {
        player.Move = false;
        _heldPlayer = player.Instance;
    }

    private void ReleaseHunter()
    {
        if (_flight.Active || _freecam is not null || _heldPlayer == 0) return;
        try { if (CurrentPlayer() is { } player && player.Instance == _heldPlayer) player.Move = true; }
        catch (Exception error) { Log.Error($"[HunterTools] Hunter restore failed: {error.Message}"); }
        _heldPlayer = 0;
    }

    private void UpdateFlight(Player player, float delta, bool input)
    {
        if (!_flight.Active) return;
        if (player.Instance != _heldPlayer || !(player.Health > 0)) { EndFlight("hunter_changed"); return; }
        if (!(delta > 0)) return;
        var horizontal = input && CameraYaw(out var yaw)
            ? FlightRules.MoveDirection(yaw, Input.IsDown(Key.W), Input.IsDown(Key.S), Input.IsDown(Key.A), Input.IsDown(Key.D))
            : Vector3.Zero;
        int vertical = input ? (Input.IsDown(Key.F) ? 1 : 0) - (Input.IsDown(Key.V) ? 1 : 0) : 0;
        if (!_flight.Step(horizontal, vertical, MathF.Min(delta, .1f), input && Input.IsDown(Key.LeftShift))) { EndFlight("motor"); return; }
        player.Teleport(_flight.Position);
        if (horizontal.LengthSquared() > .1f)
        {
            var rotation = _flight.Rotation;
            player.Rotation = new MtQuaternion(rotation.X, rotation.Y, rotation.Z, rotation.W);
        }
    }

    private void MoveHunter(Player player, Vector3 position)
    {
        if (!FlightRules.Finite(position)) return;
        player.Teleport(position);
        if (_flight.Active) _flight.Begin(position, _flight.Heading);
    }

    // ---- teleport -------------------------------------------------------------

    private Monster[] Monsters(Player player) => Monster.GetAllMonsters()
        .Where(m => m.Instance != 0 && FlightRules.Finite(m.Position) && SafeHealth(m) > 0)
        .OrderBy(m => Vector3.Distance(m.Position, player.Position)).ToArray();

    private void NextTarget(Player player)
    {
        var monsters = Monsters(player);
        if (monsters.Length == 0) { _target = 0; Say("No monster here."); return; }
        var at = Array.FindIndex(monsters, m => m.Instance == _target);
        var next = monsters[(at + 1) % monsters.Length]; // wraps; -1 starts at the nearest
        _target = next.Instance;
        Say($"Target: {MonsterName(next)}.");
    }

    private void TeleportToTarget(Player player)
    {
        var monsters = Monsters(player);
        var target = monsters.FirstOrDefault(m => m.Instance == _target) ?? monsters.FirstOrDefault();
        if (target is null) { Say("No monster to teleport to."); return; }
        _target = target.Instance;
        MoveHunter(player, FlightRules.BesideTarget(player.Position, target.Position, target.Forward));
        Say($"Teleported to {MonsterName(target)}.");
    }

    // ---- status window ----------------------------------------------------------

    private void Publish()
    {
        var player = CurrentPlayer();
        PublishMenu(player);
        if (!_visible) { _lines = []; return; }
        var target = player is null ? null : Monsters(player).FirstOrDefault(m => m.Instance == _target);
        var shown = player is null ? null : target ?? TargetMonster(player);
        float health = shown is null ? float.NaN : SafeHealth(shown) / shown.MaxHealth * 100;
        var lines = new List<string>
        {
            player is null ? "Position: no hunter" : $"Position: {ToolRules.FormatPosition(player.Position)}   Ctrl+P copy{(_freecam is null ? "" : " (camera)")}",
            _guard is null ? "Godmode: unavailable" : $"Godmode: {(_godmode ? "ON" : "off")}   Ctrl+G",
            $"Flight: {(_flight.Active ? "ON" : "off")}   Ctrl+F   (ZQSD, F/V, Shift)",
            $"Target: {(target is null ? "nearest" : $"{MonsterName(target)}, {Vector3.Distance(target.Position, player!.Position) / 100:0} m")}   Ctrl+N next, Ctrl+T go",
            $"Saved: {(_saved is null ? "none" : "yes")}   Ctrl+K save, Ctrl+L return",
            _freecam is null ? "Freecam: off   Ctrl+C" : $"Freecam: ON   Ctrl+C   (mouse, ZQSD, F/V, Shift, wheel speed x{_freecamSpeed:0.##}; Ctrl+T moves the hunter here)",
            $"Stamina: {(_stamina ? "INFINITE" : "normal")}   Ctrl+E",
            shown is null ? "Monster: none" : $"Monster: {MonsterName(shown)}, {health:0}% health{(_frozen.ContainsKey(shown.Instance) ? ", FROZEN" : "")}   Ctrl+J freeze, Ctrl+H halve health, Ctrl+End kill",
            $"Monster speed: {(_monsterSpeed == 1 ? "normal" : $"x{_monsterSpeed:0.##}")}   Ctrl+M slower, Ctrl+Shift+M faster",
            _hitboxes ? $"Hitboxes: ON, {_hitboxStats}   Ctrl+B" : "Hitboxes: off   Ctrl+B",
            "More in the F9 menu (health slider).",
        };
        if (_notice.Length > 0 && Stopwatch.GetTimestamp() < _noticeUntil) lines.Add(_notice);
        _lines = lines.ToArray();
    }

    public void OnImGuiFreeRender()
    {
        if (_clipboard is { } text) { _clipboard = null; ImGui.SetClipboardText(text); }
        var lines = _lines;
        if (lines.Length == 0) return;
        ImGui.SetNextWindowPos(new Vector2(16, 16), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(.75f);
        if (ImGui.Begin(Title + "  (Insert hides)", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoSavedSettings))
            foreach (var line in lines) ImGui.TextUnformatted(line);
        ImGui.End();
    }

    // ---- helpers ----------------------------------------------------------------

    private void Say(string text)
    {
        _notice = text; _noticeUntil = Stopwatch.GetTimestamp() + 4 * Stopwatch.Frequency;
        Log.Info("[HunterTools] " + text);
    }

    private static Player? CurrentPlayer() => SingletonManager.GetSingleton("sPlayer") is not null ? Player.MainPlayer : null;

    private static string MonsterName(Monster monster)
    {
        try { return monster.Name; } catch { return monster.Type.ToString(); }
    }

    private static float SafeHealth(Monster monster)
    {
        Span<byte> bytes = stackalloc byte[4];
        return TryReadPointer(monster.Instance + 0x7670, out var component) && TryReadBytes(component + 0x64, bytes)
            ? BitConverter.ToSingle(bytes) : float.NaN;
    }

    private static bool CameraYaw(out float yaw)
    {
        yaw = 0;
        var camera = CameraSystem.MainViewport.Camera;
        if (camera is null || !FlightRules.Finite(camera.Position) || !FlightRules.Finite(camera.Target)) return false;
        var look = camera.Target - camera.Position;
        if (look.X * look.X + look.Z * look.Z < 1) return false;
        yaw = MathF.Atan2(look.X, look.Z);
        return float.IsFinite(yaw);
    }

    // Physical key state (the game's own keyboard buffer can be cleared by the loader).
    private static bool Down(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    private bool Edge(int virtualKey, bool enabled)
    {
        bool down = enabled && Down(virtualKey);
        bool was = _keys.TryGetValue(virtualKey, out var previous) && previous;
        _keys[virtualKey] = down;
        return down && !was;
    }

    private static bool GameHasFocus()
    {
        var window = GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out var pid) != 0 && pid == (uint)Environment.ProcessId;
    }

    private static bool TryReadPointer(nint address, out nint value)
    {
        Span<byte> bytes = stackalloc byte[8];
        value = TryReadBytes(address, bytes) ? (nint)BitConverter.ToInt64(bytes) : 0;
        return value != 0;
    }
    private static unsafe bool TryReadBytes(nint address, Span<byte> buffer)
    {
        if (address == 0) return false;
        fixed (byte* pointer = buffer)
            return ReadProcessMemory(GetCurrentProcess(), address, (nint)pointer, buffer.Length, out var read) && read == buffer.Length;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(nint process, nint address, nint buffer, nint size, out nint read);
}
