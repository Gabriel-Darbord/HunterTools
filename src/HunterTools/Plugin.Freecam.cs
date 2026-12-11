using System.Numerics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.IO;

namespace HunterTools;

// Freecam: the game camera's own update is paused (camera.Move = false) and
// its eye/target are written every frame. This is the same mechanism
// BeTheMonster's direct-control camera uses; its 1.32 test trace shows the
// paused camera keeps exactly the pose written (camera_full_pose_sample).
// The hunter is paused too, so ZQSD moves the camera, not the hunter.
// Mouse movement is read from sMhMouse +0xFC/+0x100 (relative x/y) and +0x17C
// (wheel), the fields SharpPluginLoader's own renderer reads.
public sealed partial class Plugin
{
    private sealed record FreecamState(nint Camera, nint Vtable, Vector3 OriginalEye, Vector3 OriginalTarget, Vector3 OriginalUp)
    {
        public Vector3 Eye { get; set; }
        public float Yaw { get; set; }
        public float Pitch { get; set; }
    }
    private FreecamState? _freecam;
    private float _freecamSpeed = 1;
    private bool _mouseSeen;

    private void BeginFreecam(Player player)
    {
        var camera = CameraSystem.MainViewport.Camera;
        // A camera already paused belongs to someone else (BeTheMonster's direct control).
        if (camera is null || !camera.Is("uCamera") || !camera.Move || !FlightRules.Finite(camera.Position) ||
            !FlightRules.Finite(camera.Target) || !FlightRules.Finite(camera.Up) ||
            !FlightRules.LookAngles(camera.Target - camera.Position, out var yaw, out var pitch))
        { Say("Freecam unavailable right now."); return; }
        _freecam = new FreecamState(camera.Instance, camera.Get<nint>(0), camera.Position, camera.Target, camera.Up)
            { Eye = camera.Position, Yaw = yaw, Pitch = pitch };
        camera.Move = false;
        if (player.Move || _heldPlayer == player.Instance) HoldHunter(player);
        _mouseSeen = false;
        Rec("freecam on");
        Say("Freecam on: mouse look, ZQSD move, F/V up/down, Shift faster, wheel speed.");
    }

    private void EndFreecam(string reason)
    {
        var state = _freecam;
        if (state is null) return;
        _freecam = null;
        if (reason == "key") Rec("freecam off");
        try
        {
            // Give the camera back only if it is still the one we paused.
            var camera = CameraSystem.MainViewport.Camera;
            if (reason != "unload" && camera is not null && camera.Instance == state.Camera && camera.Get<nint>(0) == state.Vtable && !camera.Move)
            {
                camera.Position = state.OriginalEye; camera.Target = state.OriginalTarget; camera.Up = state.OriginalUp;
                camera.Move = true;
            }
            else if (reason == "unload" && camera is not null && camera.Instance == state.Camera && !camera.Move) camera.Move = true;
        }
        catch (Exception error) { Log.Error($"[HunterTools] Camera restore failed: {error.Message}"); }
        ReleaseHunter();
        if (reason != "unload") Say("Freecam off.");
    }

    private void UpdateFreecam(Player player, float delta, bool input)
    {
        var state = _freecam;
        if (state is null) return;
        var camera = CameraSystem.MainViewport.Camera;
        if (camera is null || camera.Instance != state.Camera || camera.Get<nint>(0) != state.Vtable) { EndFreecam("camera_changed"); return; }
        if (camera.Move) { _freecam = null; ReleaseHunter(); Say("Freecam ended: the game took the camera back."); return; }
        if (!(delta > 0)) return;
        delta = MathF.Min(delta, .1f);

        int dx = 0, dy = 0, wheel = 0;
        var mouse = SingletonManager.GetSingleton("sMhMouse");
        if (input && mouse is not null && mouse.Is("sMhMouse")) { dx = mouse.Get<int>(0xFC); dy = mouse.Get<int>(0x100); wheel = mouse.Get<int>(0x17C); }
        if (!input || !_mouseSeen) { dx = dy = wheel = 0; _mouseSeen = input; } // skip the first sample after focus returns
        (state.Yaw, state.Pitch) = FlightRules.Look(state.Yaw, state.Pitch, dx, dy);
        _freecamSpeed = FlightRules.FreecamSpeed(_freecamSpeed, wheel);

        int vertical = input ? (Input.IsDown(Key.F) ? 1 : 0) - (Input.IsDown(Key.V) ? 1 : 0) : 0;
        state.Eye = FlightRules.FreecamStep(state.Eye, state.Yaw, state.Pitch,
            input && Input.IsDown(Key.W), input && Input.IsDown(Key.S), input && Input.IsDown(Key.A), input && Input.IsDown(Key.D),
            vertical, _freecamSpeed * (input && Input.IsDown(Key.LeftShift) ? 4 : 1), delta);
        camera.Position = state.Eye;
        camera.Target = state.Eye + FlightRules.LookDirection(state.Yaw, state.Pitch) * 1000;
        camera.Up = Vector3.UnitY;
    }
}
