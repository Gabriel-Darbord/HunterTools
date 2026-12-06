using System.Numerics;
using System.Runtime.InteropServices;
using SharpPluginLoader.Core.Memory;
using SharpPluginLoader.Core.View;

namespace HunterTools;

// Camera field of view and distance (0.9.0). The game's camera rewrites its eye
// and field of view during its own update, after SharpPluginLoader's OnUpdate,
// so values written from OnUpdate never reached the screen (0.5.0 to 0.8.0).
// Instead this wraps the camera's own matrix functions: while the game builds
// the view matrix (uCamera virtual 34, from eye +0x150, up +0x160, target
// +0x170) the eye is moved along the target-to-eye line; while it builds the
// projection (virtual 35, field of view +0x144) the field of view is scaled.
// Both are put back right after the call, so the game's camera logic never
// keeps our values. Virtual 33 (target-world query) calls the view function
// itself for camera-follow maths: inside it nothing is changed.
// Addresses and instruction bytes come from BeTheMonster's camera evidence
// (startup-20261105: uMhCamera, uInterpolationCamera, uMhSimpleCamera
// vtables), game build 421810; a camera class whose functions are not in
// these tables, or whose bytes differ, is left alone.
internal sealed class CameraLens : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint MatrixFunction(nint camera, nint output);
    private enum Kind { Target, View, Projection }

    private sealed class Entry(Kind kind)
    {
        public readonly Kind Kind = kind;
        public volatile Hook<MatrixFunction>? Hook;
    }

    private const int TargetSlot = 33, ViewSlot = 34, ProjectionSlot = 35;
    private static readonly Dictionary<int, string> TargetFunctions = new()
    {
        [0x23B1340] = "48895C2408574881ECA0000000488B01",   // shared by the three classes
    };
    private static readonly Dictionary<int, string> ViewFunctions = new()
    {
        [0x1FA0CC0] = "488BC448895808574881EC30010000F3",   // uMhCamera
        [0x1F7DF60] = "488BC44889580855488D68C84881EC30",   // uInterpolationCamera
        [0x1FC5890] = "488BC44889580855488DA848FFFFFF48",   // uMhSimpleCamera
    };
    private static readonly Dictionary<int, string> ProjectionFunctions = new()
    {
        [0x4D9810] = "40534883EC30F30F109944010000488B",    // uMhCamera, uInterpolationCamera
        [0x1FC5800] = "40534883EC3080B9A001000000488BDA",   // uMhSimpleCamera (its perspective branch reads +0x144)
    };

    private readonly nint _image;
    private readonly Dictionary<nint, Entry> _hooks = new();
    private readonly HashSet<nint> _refused = new();
    private volatile bool _disposed;
    private nint _camera;
    private float _fov = 1, _distance = 1;
    private int _faults, _calls;
    [ThreadStatic] private static int _targetDepth;

    public CameraLens(nint image) => _image = image;
    public int Faults => Volatile.Read(ref _faults);
    public int Calls => Volatile.Read(ref _calls);

    // Game thread (OnUpdate): the camera to change and by how much. False, with
    // a reason, when this camera's functions are not the known ones.
    public bool Apply(Camera? camera, float fov, float distance, out string reason)
    {
        reason = "";
        if (fov == 1 && distance == 1) { Clear(); return true; }
        if (_disposed || camera is null || camera.Instance == 0 || !camera.Is("uCamera")) { Clear(); reason = "no camera"; return false; }
        if (!Ensure(camera.GetVirtualFunction(TargetSlot), TargetFunctions, Kind.Target, out reason) ||
            (distance != 1 && !Ensure(camera.GetVirtualFunction(ViewSlot), ViewFunctions, Kind.View, out reason)) ||
            (fov != 1 && !Ensure(camera.GetVirtualFunction(ProjectionSlot), ProjectionFunctions, Kind.Projection, out reason)))
        { Clear(); return false; }
        Volatile.Write(ref _fov, fov);
        Volatile.Write(ref _distance, distance);
        Volatile.Write(ref _camera, camera.Instance);
        return true;
    }

    public void Clear() => Volatile.Write(ref _camera, 0);

    private bool Ensure(nint address, Dictionary<int, string> table, Kind kind, out string reason)
    {
        reason = "";
        if (_hooks.ContainsKey(address)) return true;
        long rva = address - _image;
        if (rva is <= 0 or > int.MaxValue || !table.TryGetValue((int)rva, out var bytes))
        {
            reason = $"unknown camera function +0x{rva:X} ({kind})";
            return false;
        }
        if (_refused.Contains(address) || !Matches(address, bytes))
        {
            _refused.Add(address);
            reason = $"camera function +0x{rva:X} differs from game build 421810";
            return false;
        }
        var entry = new Entry(kind);
        entry.Hook = Hook.Create<MatrixFunction>(address, (camera, output) => Dispatch(entry, camera, output));
        _hooks[address] = entry;
        return true;
    }

    private nint Dispatch(Entry entry, nint instance, nint output)
    {
        var hook = entry.Hook;
        if (hook is null) { Interlocked.Increment(ref _faults); return output; }   // called before Create returned
        if (entry.Kind == Kind.Target)
        {
            _targetDepth++;
            try { return hook.Original(instance, output); }
            finally { _targetDepth--; }
        }
        if (_disposed || _targetDepth > 0 || instance == 0 || instance != Volatile.Read(ref _camera)) return hook.Original(instance, output);

        var camera = new Camera(instance);
        if (entry.Kind == Kind.View)
        {
            float distance = Volatile.Read(ref _distance);
            Vector3 eye = camera.Position, target = camera.Target;
            if (distance == 1 || !FlightRules.Finite(eye) || !FlightRules.Finite(target) || Vector3.Distance(eye, target) is <= 1 or >= 10000)
                return hook.Original(instance, output);
            camera.Position = target + (eye - target) * distance;
            try { Interlocked.Increment(ref _calls); return hook.Original(instance, output); }
            finally { camera.Position = eye; }
        }
        else
        {
            float factor = Volatile.Read(ref _fov), fov = camera.FieldOfView;
            if (factor == 1 || !ToolRules.PlausibleFov(fov)) return hook.Original(instance, output);
            camera.FieldOfView = ToolRules.ScaleFov(fov, factor);
            try { Interlocked.Increment(ref _calls); return hook.Original(instance, output); }
            finally { camera.FieldOfView = fov; }
        }
    }

    private static bool Matches(nint address, string hex)
    {
        var expected = Convert.FromHexString(hex);
        var actual = new byte[expected.Length];
        Marshal.Copy(address, actual, 0, actual.Length);
        return actual.AsSpan().SequenceEqual(expected);
    }

    public void Dispose()
    {
        _disposed = true;
        Clear();
        foreach (var entry in _hooks.Values) entry.Hook?.Dispose();
        _hooks.Clear();
    }
}
