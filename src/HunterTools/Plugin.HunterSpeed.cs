using SharpPluginLoader.Core.Components;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Hunter speed: multiplies the playback speed of the local hunter's body
// animation layer (player+0x468, layer speed +0x11C). Movement in MH:W follows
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
    private float EffectiveHunterSpeed => _normalAction ? 1 : Math.Min(ToolRules.MaxSpeed * ToolRules.MaxFireSpeed, _hunterSpeed * (_firing ? _fireSpeed : 1));
    private volatile bool _normalAction;
    private readonly Dictionary<(int, int), string?> _actionNames = new();
    private nint _speedPlayer;            // local hunter, set on the game thread
    private nint _speedLayer;             // layer we last wrote to
    private float _speedBase = 1, _speedWritten = float.NaN;
    private readonly HashSet<(int, int)> _seenActions = [];

    private void StepHunterSpeed(int direction) => SetHunterSpeed(ToolRules.StepSpeed(_hunterSpeed, direction));

    private void SetHunterSpeed(float speed, bool say = true)
    {
        _hunterSpeed = speed;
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
        bool changed = _hunterSpeed != 1 || (_firing && _fireSpeed != 1);
        if (player is not null && changed)
        {
            try
            {
                var current = player.ActionController.CurrentAction;
                (set, id) = (current.ActionSet, current.ActionId);
                if (!_actionNames.TryGetValue((set, id), out name))
                {
                    if (set is >= 0 and <= 3)
                    {
                        var actions = player.ActionController.GetActionList(set);
                        name = actions.Actions != 0 && actions.Count <= 4096 && id >= 0 && id < actions.Count ? actions[id]?.Name : null;
                    }
                    if (_actionNames.Count < 2000) _actionNames[(set, id)] = name;
                }
            }
            catch (Exception error) { if (_seenActions.Add((-1, -1))) Log.Error($"[HunterTools] action name not read: {error.Message}"); }
        }
        _normalAction = ToolRules.KeepsNormalSpeed(name);
        ApplyHunterSpeed(player);
        if (player is null || !changed || set is < 0 or > 3 || _seenActions.Count >= 400 || !_seenActions.Add((set, id))) return;
        Log.Info($"[HunterTools] hunter action at x{_hunterSpeed:0.##}{(_firing && _fireSpeed != 1 ? $", firing x{_fireSpeed:0.##}" : "")}{(_normalAction ? " (kept at x1)" : "")}: set {set} id {id} {name ?? "?"}");
    }

    // Game thread: the hold on the local hunter's layer, kept at the game's
    // speed x factor.
    private void ApplyHunterSpeed(Player? player)
    {
        float factor = EffectiveHunterSpeed;
        if (player is null) { ReleaseSpeed(null); return; }
        if (factor == 1 && _speedLayer == 0) return;
        var layer = player.AnimationLayer;
        if (layer is null || layer.Instance == 0) { ReleaseSpeed(null); return; }
        if (layer.Instance != _speedLayer) ReleaseSpeed(null);
        var held = layer.LockedSpeed;
        bool ours = _speedLayer == layer.Instance && held is { } h && MathF.Abs(h - _speedWritten) < 1e-5f;
        if (held is not null && !ours) { _speedLayer = 0; _speedWritten = float.NaN; return; }   // another plugin's hold
        float current = layer.Speed;
        float baseSpeed = ours && MathF.Abs(current - _speedWritten) < 1e-5f ? _speedBase : current;
        _speedBase = baseSpeed;
        if (factor == 1) { ReleaseSpeed(layer); return; }
        if (!float.IsFinite(baseSpeed) || baseSpeed < 0 || baseSpeed > 10) return;
        _speedLayer = layer.Instance;
        _speedWritten = baseSpeed * factor;
        layer.LockSpeed(_speedWritten);
        ApplySubLayers(layer.Instance, factor);
    }

    private const int ComponentSize = 0xE2A0, MotionLayerSize = 0x2570, FirstLayerSpeed = 0x11C;
    private int[]? _layerStarts;          // offsets of the motion layers in the component
    private int _layerSpeedOffset;        // speed offset inside a motion layer
    private nint _layerVtable;
    private bool _layersUnknown;
    private nint _subComponent;
    private float[] _subBase = [], _subWritten = [];

    private bool FindLayers(nint component)
    {
        if (_layerStarts is not null) return true;
        if (_layersUnknown) return false;
        var starts = new List<int>();
        nint vtable = 0;
        for (int offset = 0x40; offset + 8 <= ComponentSize; offset += 8)
        {
            var at = component + offset;
            if (!LooksLikeMtObject(at)) continue;
            var dti = new MtObject(at).GetDti();
            if (dti is null || dti.Name != "nAnimation::Layer::MotionLayer") continue;
            vtable = MemoryUtil.Read<nint>(at);
            starts.Add(offset);
            offset += MotionLayerSize - 8;
        }
        int speed = starts.Count > 0 ? FirstLayerSpeed - starts[0] : -1;
        if (starts.Count == 0 || speed is < 8 or >= MotionLayerSize || starts.Any(x => x + speed + 4 > ComponentSize))
        {
            _layersUnknown = true;
            Log.Warn($"[HunterTools] Hunter speed: motion layers not found ({starts.Count}); only the body layer is sped up.");
            return false;
        }
        _layerStarts = starts.ToArray(); _layerSpeedOffset = speed; _layerVtable = vtable;
        Log.Info($"[HunterTools] Hunter speed: {starts.Count} motion layers at {string.Join(", ", starts.Select(x => $"+0x{x:X}"))}, speed at layer+0x{speed:X}.");
        return true;
    }

    private static (nint Base, long Size) _module;

    // An MtObject inside the game module's types: its vtable lies in the game
    // module and its DTI getter (virtual 4) is "lea rax, [dti]; ret", the check
    // newer SharpPluginLoader versions do in MtObject.IsInstance.
    private static bool LooksLikeMtObject(nint at)
    {
        if (_module.Base == 0)
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var module = process.MainModule!;
            _module = (module.BaseAddress, module.ModuleMemorySize);
        }
        bool Inside(nint address, int length) => address >= _module.Base && address + length <= _module.Base + (nint)_module.Size;
        var vtable = MemoryUtil.Read<nint>(at);
        if (!Inside(vtable, 0x28)) return false;
        var getter = MemoryUtil.Read<nint>(vtable + 0x20);
        if (!Inside(getter, 8)) return false;
        var code = MemoryUtil.Read<ulong>(getter);
        return (code & 0xFFFFFF) == 0x058D48 && (code >> 56) == 0xC3;
    }

    // Layers after the first: game speed read back, our multiple written.
    private void ApplySubLayers(nint component, float factor)
    {
        if (!FindLayers(component)) return;
        var starts = _layerStarts!;
        if (component != _subComponent || _subBase.Length != starts.Length)
        {
            _subComponent = component;
            _subBase = new float[starts.Length]; _subWritten = new float[starts.Length];
            Array.Fill(_subWritten, float.NaN);
        }
        for (int i = 1; i < starts.Length; i++)
        {
            if (MemoryUtil.Read<nint>(component + starts[i]) != _layerVtable) continue;
            ref float speed = ref MemoryUtil.GetRef<float>(component + starts[i] + _layerSpeedOffset);
            float current = speed;
            float baseSpeed = MathF.Abs(current - _subWritten[i]) < 1e-5f ? _subBase[i] : current;
            _subBase[i] = baseSpeed;
            if (factor == 1)
            {
                if (MathF.Abs(current - _subWritten[i]) < 1e-5f) speed = baseSpeed;
                _subWritten[i] = float.NaN;
                continue;
            }
            if (!float.IsFinite(baseSpeed) || baseSpeed < 0 || baseSpeed > 10) continue;
            speed = _subWritten[i] = baseSpeed * factor;
        }
    }

    // Takes our hold off and, if the layer still plays at it, writes the game's speed back.
    private void ReleaseSpeed(AnimationLayerComponent? layer)
    {
        if (_speedLayer == 0) return;
        if (layer is not null && layer.Instance == _subComponent) ApplySubLayers(layer.Instance, 1);
        _subComponent = 0;
        var ours = layer is not null && layer.Instance == _speedLayer ? layer : new AnimationLayerComponent(_speedLayer);
        if (ours.LockedSpeed is { } held && MathF.Abs(held - _speedWritten) < 1e-5f)
        {
            ours.UnlockSpeed();
            if (layer is not null && MathF.Abs(layer.Speed - _speedWritten) < 1e-5f && float.IsFinite(_speedBase)) layer.Speed = _speedBase;
        }
        _speedLayer = 0; _speedWritten = float.NaN;
    }

    // Unload: hold off, game speed back on the live layer.
    private void RestoreHunterSpeed()
    {
        _hunterSpeed = 1;
        try { ReleaseSpeed(CurrentPlayer()?.AnimationLayer); }
        catch (Exception error) { Log.Error($"[HunterTools] Hunter speed not restored: {error.Message}"); }
        _speedLayer = 0; _speedWritten = float.NaN;
    }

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
