using System.Numerics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.View;

namespace HunterTools;

// Camera field of view and distance (experimental), on the main viewport's
// uCamera (SharpPluginLoader: FieldOfView +0x144 in radians, Position and
// Target as the freecam uses them). The game's camera writes these every
// frame, so HunterTools scales the game's own values each frame from OnUpdate:
// field of view x factor, eye moved along the target-to-eye line x factor.
// If a value still equals our last write, the game did not refresh it and it
// is not scaled again. Whether the scaled values are the ones drawn depends on
// the order of the game's camera update and OnUpdate: not tried in game yet.
// Off during freecam; set back when the factors return to 1 or on unload.
public sealed partial class Plugin
{
    private volatile float _fovFactor = 1, _distanceFactor = 1;
    private nint _cameraWritten;
    private float _fovBase, _fovWritten = float.NaN;
    private Vector3 _eyeBase, _eyeWritten = new(float.NaN);

    private void SetCameraFactors(float fov, float distance)
    {
        _fovFactor = Math.Clamp(fov, ToolRules.MinFovFactor, ToolRules.MaxFovFactor);
        _distanceFactor = Math.Clamp(distance, ToolRules.MinDistanceFactor, ToolRules.MaxDistanceFactor);
    }

    private void UpdateCamera()
    {
        float fovFactor = _fovFactor, distanceFactor = _distanceFactor;
        if (_freecam is not null || (fovFactor == 1 && distanceFactor == 1 && _cameraWritten == 0)) return;
        var camera = CameraSystem.MainViewport.Camera;
        if (camera is null || !camera.Is("uCamera")) { _cameraWritten = 0; return; }
        if (camera.Instance != _cameraWritten) { _fovWritten = float.NaN; _eyeWritten = new(float.NaN); }

        float fov = camera.FieldOfView;
        float fovBase = MathF.Abs(fov - _fovWritten) < 1e-6f ? _fovBase : fov;
        Vector3 eye = camera.Position, target = camera.Target;
        Vector3 eyeBase = Vector3.Distance(eye, _eyeWritten) < .01f ? _eyeBase : eye;
        _fovBase = fovBase; _eyeBase = eyeBase;

        if (fovFactor == 1 && distanceFactor == 1)
        {
            // Back to normal: undo our last writes if they are still in place.
            if (MathF.Abs(fov - _fovWritten) < 1e-6f) camera.FieldOfView = fovBase;
            if (Vector3.Distance(eye, _eyeWritten) < .01f) camera.Position = eyeBase;
            _cameraWritten = 0; _fovWritten = float.NaN; _eyeWritten = new(float.NaN);
            return;
        }
        _cameraWritten = camera.Instance;
        if (ToolRules.PlausibleFov(fovBase)) camera.FieldOfView = _fovWritten = ToolRules.ScaleFov(fovBase, fovFactor);
        if (FlightRules.Finite(eyeBase) && FlightRules.Finite(target) && Vector3.Distance(eyeBase, target) is > 1 and < 10000)
            camera.Position = _eyeWritten = target + (eyeBase - target) * distanceFactor;
    }

    private void RestoreCamera()
    {
        _fovFactor = _distanceFactor = 1;
        try { UpdateCamera(); } catch (Exception error) { Log.Error($"[HunterTools] Camera not restored: {error.Message}"); }
    }
}
