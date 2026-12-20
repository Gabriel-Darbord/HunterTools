using SharpPluginLoader.Core.Components;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Hunter speed: multiplies the playback speed of the local hunter's
// animations (since 0.16.0 through the game's per-frame speed request, below;
// the notes up to "Every layer" describe the older method). Movement in MH:W follows
// the animation (root motion), so walking, running and every other motion of
// the hunter play faster or slower; other hunters, the Palico and monsters
// are untouched.
// Write point (0.9.1): SharpPluginLoader's speed hold (AnimationLayer.
// LockSpeed), set from OnUpdate; the loader writes it to the layer right before
// each of its updates. TravelQuick (MIT, reference\) holds the same layer the
// same way. The hold is the game's own speed x factor: after each update the
// layer's speed is read back, and a value other than our hold is the game's
// new speed (an action change, hitstop), so hitstop and slow motions keep
// their shape, one frame late at most. A hold set by another plugin is left
// alone. On a factor of 1, on unload or when the layer changes, the hold is
// removed and the game's speed written back.
// 0.4.0 to 0.9.0 wrote the speed from OnEntityAnimationUpdate. Subscribing to
// that event makes SharpPluginLoader read +0x55B8 of the owner of EVERY
// animation layer in the game (owner.CurrentAnimation) and +0xE27C of the
// layer, whatever the object: on 2026-12-06 that read hit unmapped memory
// (AccessViolation in AnimationLayerComponent.UpdateHook) and the game closed.
// HunterTools no longer subscribes to it.
// Every layer (0.9.2): the component (cpAnimationLayer, 0xE2A0 bytes) holds
// several motion layers inline (nAnimation::Layer::MotionLayer, 0x2570 each):
// the body, and partial layers such as the lower body while aiming. The speed
// above (+0x11C) is the first one's. The layers are found once by their type
// (an MtObject whose DTI is nAnimation::Layer::MotionLayer, checked through
// its vtable inside the game module), and each further layer's speed is at
// the same distance from its start as +0x11C from the first layer's start.
// Those are multiplied from OnUpdate with the same read-back rule.
public sealed partial class Plugin
{
    private volatile float _hunterSpeed = 1;
    // Hunter speed x fire speed while firing a bowgun (Plugin.AutoFire).
    // 0.15.0: x1 during the actions ToolRules.KeepsNormalSpeed names (the capture net).
    // 0.18.1: Wyvernsnipe (SIT_AIM actions) has its own factor, Snipe speed: recorded
    // at x1 on 2026-12-11, one snipe is SHOOT_SIT_AIM (0.5 s) then SIT_AIM_IDLE
    // (0.12 s) with the button held, about 1.6 snipes a second; at fire speed x20
    // the shot went missing, so the snipe factor is set apart to find its own limit.
    private float EffectiveHunterSpeed => _normalAction ? 1 : _firing ? Math.Min(ToolRules.MaxFireSpeed, _hunterSpeed * (_skipFireSpeed ? _snipeSpeed : _fireSpeed)) : _hunterSpeed;
    private volatile bool _normalAction, _skipFireSpeed, _sniping, _snipeHold;
    private volatile float _snipeSpeed = 1;
    private (int, int) _lastAction = (-1, -1);
    private int _snipeShots;
    private readonly Dictionary<(int, int), string?> _actionNames = new();
    private nint _speedPlayer;            // local hunter, set on the game thread
    private readonly HashSet<(int, int)> _seenActions = [];

    private void StepHunterSpeed(int direction) => SetHunterSpeed(ToolRules.StepSpeed(_hunterSpeed, direction));

    private void SetHunterSpeed(float speed, bool say = true)
    {
        _hunterSpeed = speed;
        Rec(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"hunter-speed {speed:0.###}"), true);
        if (say) Say(speed == 1 ? "Hunter speed normal." : $"Hunter speed x{speed:0.##}.");
    }

    // Game thread: remembers the local hunter, keeps the actions that must stay
    // at x1 at x1 and, while the speed is changed (fire speed included), logs
    // each new action once (set, id, name) to learn which actions to limit.
    private void UpdateHunterSpeed(Player? player)
    {
        _speedPlayer = player?.Instance ?? 0;
        string? name = null;
        int set = -1, id = -1;
        bool changed = _hunterSpeed != 1 || _firing;
        if (player is not null && (changed || (_autoFire && _rapid?.Held == true)))
        {
            try
            {
                var current = player.ActionController.CurrentAction;
                (set, id) = (current.ActionSet, current.ActionId);
                name = ActionName(player, set, id);
            }
            catch (Exception error) { if (_seenActions.Add((-1, -1))) Log.Error($"[HunterTools] action name not read: {error.Message}"); }
        }
        _normalAction = ToolRules.KeepsNormalSpeed(name);
        _skipFireSpeed = ToolRules.SkipsFireSpeed(name);
        _sniping = ToolRules.Sniping(name);
        _snipeHold = ToolRules.SnipeHold(name);
        if ((set, id) != _lastAction && name is not null && (name.EndsWith("::SHOOT_SIT_AIM", StringComparison.Ordinal) || name.EndsWith("::SHOOT_SIT_AIM_QUICK", StringComparison.Ordinal))) _snipeShots++;
        _lastAction = (set, id);
        ApplyHunterSpeed(player);
        if (player is null || !changed || set is < 0 or > 3 || _seenActions.Count >= 400 || !_seenActions.Add((set, id))) return;
        Log.Info($"[HunterTools] hunter action at x{_hunterSpeed:0.##}{(_firing && _fireSpeed != 1 ? $", firing x{_fireSpeed:0.##}" : "")}{(_normalAction ? " (kept at x1)" : _firing && _fireSpeed != 1 && _skipFireSpeed ? " (fire speed off)" : "")}: set {set} id {id} {name ?? "?"}");
    }

    // Game thread: the name of one of the hunter's actions ("Common::IDLE"), cached.
    private string? ActionName(Player player, int set, int id)
    {
        if (_actionNames.TryGetValue((set, id), out var name)) return name;
        if (set is >= 0 and <= 3)
        {
            var actions = player.ActionController.GetActionList(set);
            name = actions.Actions != 0 && actions.Count <= 4096 && id >= 0 && id < actions.Count ? actions[id]?.Name : null;
        }
        if (_actionNames.Count < 2000) _actionNames[(set, id)] = name;
        return name;
    }

    // 0.16.0: the game's own per-frame speed request. In the hunter's update
    // (MonsterHunterWorld.exe+0x1F637A0, game build 421810) the body layer's
    // speed is [player+0xE188] x [+0xE180] x [+0xE18C] x ... and the four
    // partial layers' speed [player+0xE190] x [+0xE180] x ...; each is written
    // to every motion slot of the layer, then [player+0xE180] is set back to
    // 1.0. So +0xE180 is a one-frame speed request on every layer and slot of
    // the hunter, as Monster+0x1D8A8 is for monsters. HunterTools multiplies it
    // each frame from OnUpdate, after checking the three instructions that use
    // it (bytes below): a mismatch turns hunter speed off instead of guessing.
    // 0.4.0 to 0.15.0 held the first speed slot of each layer instead
    // (SharpPluginLoader's LockSpeed, then reads back), which missed the other
    // three slots: bowgun firing and recoil play in them, so fire speed never
    // changed the fire rate (found in game on 2026-12-11).
    public const int FrameSpeedField = 0xE180;
    private static readonly (int Rva, string Bytes)[] FrameSpeedCode =
    [
        (0x1F65ECD, "F3410F598E80E10000"),       // mulss xmm1, [r14+0xE180]: body layer
        (0x1F65F09, "F3410F59B680E10000"),       // mulss xmm6, [r14+0xE180]: partial layers
        (0x1F65F5C, "41C78680E100000000803F"),   // mov [r14+0xE180], 1.0: reset after use
    ];
    private bool? _frameSpeedChecked;
    private float _frameSpeedWritten = float.NaN;

    private bool FrameSpeedAvailable()
    {
        if (_frameSpeedChecked is { } known) return known;
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var image = process.MainModule!.BaseAddress;
            _frameSpeedChecked = FrameSpeedCode.All(c => Matches(image + c.Rva, c.Bytes));
        }
        catch { _frameSpeedChecked = false; }
        if (_frameSpeedChecked == false)
        {
            Log.Error("[HunterTools] Hunter speed off: the hunter update differs from game build 421810.");
            Say("Hunter speed unavailable: unknown game version.");
        }
        return _frameSpeedChecked.Value;
    }

    private static bool Matches(nint address, string hex)
    {
        var expected = Convert.FromHexString(hex);
        var actual = new byte[expected.Length];
        System.Runtime.InteropServices.Marshal.Copy(address, actual, 0, actual.Length);
        return actual.AsSpan().SequenceEqual(expected);
    }

    // Game thread, once a frame. The request is multiplied, not set, so a
    // request made by the game itself keeps its shape; a value still equal to
    // our last write was not used yet (no hunter update since) and is left as it is.
    private void ApplyHunterSpeed(Player? player)
    {
        float factor = EffectiveHunterSpeed;
        if (player is null || player.Instance == 0 || factor == 1) { _frameSpeedWritten = float.NaN; return; }
        if (!FrameSpeedAvailable()) { _hunterSpeed = 1; return; }
        ref float request = ref MemoryUtil.GetRef<float>(player.Instance + FrameSpeedField);
        float current = request;
        if (current == _frameSpeedWritten) return;
        if (!float.IsFinite(current) || current <= 0 || current > 10) return;
        request = _frameSpeedWritten = current * factor;
    }

    // Unload: nothing is held; the game resets the request after each use.
    private void RestoreHunterSpeed() { _hunterSpeed = 1; _frameSpeedWritten = float.NaN; }

    // Blends between two motions (walk into sprint, run into stop...) last a
    // number of interpolation frames that the layer speed does not shorten:
    // SharpPluginLoader hands them over when a motion starts, so divide them
    // by the same factor for the local hunter.
    public void OnEntityAnimation(Entity entity, ref AnimationId animationId, ref float startFrame, ref float interFrame)
    {
        if (entity.Instance == 0 || entity.Instance != _speedPlayer) return;
        interFrame = ToolRules.ScaleBlend(interFrame, EffectiveHunterSpeed);
    }
}
