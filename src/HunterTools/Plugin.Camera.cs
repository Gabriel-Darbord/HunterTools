using System.Diagnostics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.View;

namespace HunterTools;

// Camera field of view and distance. 0.5.0 to 0.8.0 wrote the camera's fields
// from OnUpdate, which runs before the game's camera update: the game
// overwrote them every frame and nothing showed. Since 0.9.0 CameraLens
// changes them only while the game builds the view and projection matrices.
// The hooks exist only while a factor is not 1 (BeTheMonster's camera preview
// hooks the same view functions: with both on, the second one refuses).
// Off during freecam.
public sealed partial class Plugin
{
    private volatile float _fovFactor = 1, _distanceFactor = 1;
    private CameraLens? _lens;
    private volatile string _cameraStatus = "";

    private void SetCameraFactors(float fov, float distance)
    {
        _fovFactor = Math.Clamp(fov, ToolRules.MinFovFactor, ToolRules.MaxFovFactor);
        _distanceFactor = Math.Clamp(distance, ToolRules.MinDistanceFactor, ToolRules.MaxDistanceFactor);
    }

    // Game thread.
    private void UpdateCamera()
    {
        float fov = _fovFactor, distance = _distanceFactor;
        if (_freecam is not null || (fov == 1 && distance == 1))
        {
            if (_lens is not null) { _lens.Dispose(); _lens = null; }
            _cameraStatus = "";
            return;
        }
        _lens ??= new CameraLens(Process.GetCurrentProcess().MainModule!.BaseAddress);
        if (_lens.Apply(CameraSystem.MainViewport.Camera, fov, distance, out var reason)) { _cameraStatus = ""; return; }
        if (_cameraStatus != reason) Log.Warn($"[HunterTools] Camera tweak unavailable: {reason}");
        _cameraStatus = reason;
    }

    private void RestoreCamera()
    {
        _fovFactor = _distanceFactor = 1;
        try { _lens?.Dispose(); } catch (Exception error) { Log.Error($"[HunterTools] Camera hooks not removed: {error.Message}"); }
        _lens = null;
    }
}
