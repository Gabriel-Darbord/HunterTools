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

    private const int VkShift = 0x10, VkControl = 0x11, VkInsert = 0x2D, VkEnd = 0x23, VkPageUp = 0x21, VkPageDown = 0x22;
    private readonly object _gate = new();
    private HealthGuard? _guard;
    private string _guardError = "";
    private bool _godmode, _visible = true, _stamina;

    private readonly FlightMotor _flight = new();
    private readonly FreeCursor _cursor = new();
    private volatile float _flightSpeed = 1;
    private nint _heldPlayer;        // hunter whose update we paused (freecam)
    private nint _flyingPlayer;      // hunter being flown

    private nint _target;            // selected monster (address used only as a lookup key)
    private Vector3? _saved;
    private string _notice = "";
    private long _noticeUntil;
    private readonly Dictionary<int, bool> _keys = new();

    public void OnLoad()
    {
        LoadSettings();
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
            RestoreHunterSpeed();
            RestoreAutoFire();
            RestoreCamera();
            try { RestoreMonsters(); } catch (Exception error) { Log.Error($"[HunterTools] Monster restore failed: {error.Message}"); }
            RestoreDamage(CurrentPlayer());
            try { ReturnShells(); } catch (Exception error) { Log.Error($"[HunterTools] Monster weapon lists not returned: {error.Message}"); }
            _shapes = [];
            _guard?.Dispose(); _guard = null;
        }
    }

    // ---- frame ------------------------------------------------------------

    // Performance: wall time between game frames and this plugin's own cost
    // per frame (smoothed), shown in the status window and written to the
    // loader log every 10 s while hitboxes, freecam or flight are on, so a
    // slowdown can be traced to this plugin or not.
    private long _lastFrame, _lastPerfLog;
    private double _frameMs, _toolsMs;

    public void OnUpdate(float deltaTime)
    {
        var start = Stopwatch.GetTimestamp();
        if (_lastFrame != 0) _frameMs = ToolRules.Smooth(_frameMs, Stopwatch.GetElapsedTime(_lastFrame, start).TotalMilliseconds);
        _lastFrame = start;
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
            _toolsMs = ToolRules.Smooth(_toolsMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if ((_hitboxes || _freecam is not null || _flight.Active) && Stopwatch.GetElapsedTime(_lastPerfLog).TotalSeconds >= 10)
            {
                _lastPerfLog = Stopwatch.GetTimestamp();
                Log.Info($"[HunterTools] perf: frame {_frameMs:0.0} ms, tools {_toolsMs:0.00} ms, hitboxes {(_hitboxes ? _hitboxStats : "off")}, " +
                    $"freecam {(_freecam is null ? "off" : "on")}, flight {(_flight.Active ? "on" : "off")}");
            }
        }
    }

    public void OnQuestLeave(int questId) { lock (_gate) { _frozen.Clear(); _speeds.Clear(); _lent.Clear(); _params.Clear(); _weaponAuto = false; _target = 0; } }

    private void Update(float delta)
    {
        bool focused = GameHasFocus();
        _cursor.Poll(focused);
        bool ctrl = focused && Down(VkControl);
        if (Edge(VkInsert, focused)) SetVisible(!_visible);
        bool shift = focused && Down(VkShift);
        if (Edge(VkPageUp, ctrl)) StepOpacity(1, shift);
        if (Edge(VkPageDown, ctrl)) StepOpacity(-1, shift);
        bool godKey = Edge('G', ctrl), flyKey = Edge('F', ctrl), nextKey = Edge('N', ctrl), tpKey = Edge('T', ctrl),
            saveKey = Edge('K', ctrl), returnKey = Edge('L', ctrl), camKey = Edge('C', ctrl),
            copyKey = Edge('P', ctrl), freezeKey = Edge('J', ctrl), halveKey = Edge('H', ctrl), killKey = Edge(VkEnd, ctrl),
            speedKey = Edge('M', ctrl), staminaKey = Edge('E', ctrl), hitboxKey = Edge('B', ctrl), hunterSpeedKey = Edge('R', ctrl), bulletKey = Edge('U', ctrl), weaponKey = Edge('O', ctrl);

        var player = CurrentPlayer();
        _guard?.Protect(_godmode && player is not null && TryReadPointer(player.Instance + 0x7630, out var health) ? health : 0);
        if (_guard is not null)
        {
            float dealt = _dealtAll, taken = _takenAll;
            nint playerHealth = 0;
            nint[] monsterHealth = [];
            if (taken != 1 && player is not null) TryReadPointer(player.Instance + 0x7630, out playerHealth);
            _guard.Scale(playerHealth, monsterHealth, 1, taken);
        }
        ScaleMonsterDamage(_dealtAll);

        if (godKey)
        {
            if (_guard is null) Say("Godmode unavailable: " + _guardError);
            else { _godmode = !_godmode; Say(_godmode ? "Godmode on." : "Godmode off."); }
        }
        if (staminaKey) ToggleStamina();
        if (hitboxKey) ToggleHitboxes();
        if (speedKey) { _bulletTimeBefore = null; StepMonsterSpeed(Down(VkShift) ? 1 : -1); }
        if (bulletKey) ToggleBulletTime();
        if (hunterSpeedKey) StepHunterSpeed(Down(VkShift) ? 1 : -1);
        UpdateHunterSpeed(player);
        UpdatePositions();
        UpdateCamera();
        UpdateTools(player);
        UpdateAutoFire(player, focused);   // before the refill: it watches the clip drop
        UpdateAmmo(player);
        RememberLoaded(player);
        UpdateMonsters();
        RunRequests(player);
        UpdateDamage(player);
        CollectHitboxes(player);
        if (player is null) { EndFreecam("no_hunter"); EndFlight("no_hunter"); return; }
        if (_stamina) RefillStamina(player);
        if (weaponKey) { if (shift) ToggleWeaponAuto(); else FireWeaponSafely(player); }
        UpdateMonsterWeapons(player);
        if (copyKey) RequestCopy(player);
        if (freezeKey) { if (shift) ToggleFreezeAll(player); else ToggleFreeze(player); }
        if (halveKey) SetTargetHealth(player, (health, _) => ToolRules.Halve(health), "halved");
        if (killKey) { if (shift) KillAll(player); else KillTarget(player); }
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

    // 0.3.0 paused the hunter's update while flying: the position fields moved
    // but the visible model and the camera did not (they are refreshed by that
    // update; game test 2026-12-05). Now the hunter keeps updating and is put
    // back on the flight path every frame, starting 1 m up so it is airborne
    // (expect its falling pose) rather than walking on the ground.
    private const float FlightLift = 100;

    private void BeginFlight(Player player)
    {
        if (!(player.Move || _heldPlayer == player.Instance) || !(player.Health > 0) || !FlightRules.Finite(player.Position) || !CameraYaw(out var yaw) ||
            !_flight.Begin(player.Position + Vector3.UnitY * FlightLift, new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw))))
        { Say("Flight unavailable right now."); return; }
        _flyingPlayer = player.Instance;
        player.Teleport(_flight.Position);
        Say("Flight on: ZQSD move, F/V up/down, Shift faster.");
    }

    private void EndFlight(string reason)
    {
        if (!_flight.Active) return;
        _flight.Reset();
        _flyingPlayer = 0;
        if (reason != "unload") Say("Flight off.");
    }

    // The hunter's own update (input, gravity) is paused in freecam, so the
    // movement keys drive the camera only, and resumed when freecam ends.
    private void HoldHunter(Player player)
    {
        player.Move = false;
        _heldPlayer = player.Instance;
    }

    private void ReleaseHunter()
    {
        if (_freecam is not null || _heldPlayer == 0) return;
        try { if (CurrentPlayer() is { } player && player.Instance == _heldPlayer) player.Move = true; }
        catch (Exception error) { Log.Error($"[HunterTools] Hunter restore failed: {error.Message}"); }
        _heldPlayer = 0;
    }

    private void UpdateFlight(Player player, float delta, bool input)
    {
        if (!_flight.Active) return;
        if (player.Instance != _flyingPlayer || !(player.Health > 0)) { EndFlight("hunter_changed"); return; }
        if (!(delta > 0)) return;
        var horizontal = input && CameraYaw(out var yaw)
            ? FlightRules.MoveDirection(yaw, Input.IsDown(Key.W), Input.IsDown(Key.S), Input.IsDown(Key.A), Input.IsDown(Key.D))
            : Vector3.Zero;
        int vertical = input ? (Input.IsDown(Key.F) ? 1 : 0) - (Input.IsDown(Key.V) ? 1 : 0) : 0;
        if (!_flight.Step(horizontal, vertical, MathF.Min(delta, .1f), input && Input.IsDown(Key.LeftShift), _flightSpeed)) { EndFlight("motor"); return; }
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

    // ---- helpers ----------------------------------------------------------------

    private void Say(string text)
    {
        _notice = text; _noticeUntil = Stopwatch.GetTimestamp() + 4 * Stopwatch.Frequency;
        Log.Info("[HunterTools] " + text);
    }

    private static Player? CurrentPlayer() => SingletonManager.GetSingleton("sPlayer") is not null ? Player.MainPlayer : null;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetACP();

    private static string MonsterName(Monster monster)
    {
        try { return ToolRules.RepairAnsiUtf8(monster.Name, (int)GetACP()); } catch { return monster.Type.ToString(); }
    }

    // All damage (0.17.0): the health routines HealthGuard hooks carry your
    // hunter's damage but not the monsters' (the user saw no change with the
    // 0.13.0 hook), so each frame every monster's health (component at
    // monster+0x7670, current +0x64, maximum +0x60, SharpPluginLoader's layout)
    // is compared with the last frame and a drop is multiplied: new health =
    // before - drop x factor, within 0 and the maximum. A hit that already
    // took the monster to 0 is left alone (never revived). HunterTools' own
    // health changes clear the memory first. Solo or host: a guest's writes are
    // overwritten by the host.
    private readonly Dictionary<nint, float> _lastMonsterHealth = new();

    private float _loggedDealt = 1;

    private void ScaleMonsterDamage(float factor)
    {
        if (factor != _loggedDealt && !Down(VkLeftButton))
        {
            _loggedDealt = factor;
            Log.Info($"[HunterTools] All damage x{factor:0.###}{(factor == 0 ? ": monsters take no damage" : "")}.");
        }
        if (factor == 1) { _lastMonsterHealth.Clear(); return; }
        var seen = new HashSet<nint>();
        foreach (var monster in Monster.GetAllMonsters())
        {
            if (monster.Instance == 0 || !TryReadPointer(monster.Instance + 0x7670, out var component) || component == 0) continue;
            Span<byte> bytes = stackalloc byte[8];
            if (!TryReadBytes(component + 0x60, bytes)) continue;
            float max = BitConverter.ToSingle(bytes), now = BitConverter.ToSingle(bytes[4..]);
            seen.Add(component);
            if (!float.IsFinite(now) || !float.IsFinite(max) || max <= 0 || now > max * 1.01f) { _lastMonsterHealth.Remove(component); continue; }
            if (_lastMonsterHealth.TryGetValue(component, out var before) && now < before && now > 0)
            {
                now = ToolRules.ScaledHealth(before, now, max, factor);
                MemoryUtil.GetRef<float>(component + 0x64) = now;
            }
            _lastMonsterHealth[component] = now;
        }
        foreach (var gone in _lastMonsterHealth.Keys.Where(k => !seen.Contains(k)).ToArray()) _lastMonsterHealth.Remove(gone);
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
