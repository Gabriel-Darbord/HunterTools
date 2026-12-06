using System.Runtime.InteropServices;

namespace HunterTools;

// Auto fire: while you hold the left mouse button, the button is released and
// pressed again for you, so a bowgun keeps firing without clicking. Only
// Windows input (SendInput), nothing in the game's memory.
// 0.11.1: no set rate. The plugin alternates release and press on successive
// game frames, so every frame the game reads a new press or a release and a
// shot goes off as soon as the gun accepts one (recoil, reload and hunter speed
// decide the pace, not a timer).
// The physical button is followed with a low-level mouse hook on its own
// thread: our own clicks carry a marker (dwExtraInfo) and are ignored there,
// so a release you make is always seen.
internal sealed class RapidFire : IDisposable
{
    private const int WH_MOUSE_LL = 14, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_QUIT = 0x0012;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    private static readonly nint Marker = unchecked((nint)0x48544F4F4C534146);   // "HTOOLSAF"

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHook { public int X, Y; public uint MouseData, Flags, Time; public nint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int Dx, Dy; public uint MouseData, Flags, Time; public nint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; }
    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern nint GetModuleHandleW(string? name);

    private readonly HookProc _proc;        // kept alive while the hook exists
    private readonly Thread _hookThread;
    private volatile bool _held;
    private bool _pressedByUs, _releasedByUs;
    private uint _hookThreadId;
    private nint _hook;
    public volatile string Error = "";
    public int Clicks;

    public RapidFire()
    {
        _proc = Hook;
        var ready = new ManualResetEventSlim();
        _hookThread = new Thread(() => HookLoop(ready)) { IsBackground = true, Name = "HunterTools auto fire hook" };
        _hookThread.Start();
        ready.Wait(2000);
    }

    // The physical left button, whatever our own clicks did.
    public bool Held => _held;

    // Game thread, once a frame. While allowed and held: release on one frame,
    // press on the next. Otherwise make sure no press of ours is left down.
    public void Frame(bool allowed)
    {
        if (allowed && _held)
        {
            if (!_releasedByUs) { Send(MOUSEEVENTF_LEFTUP); _releasedByUs = true; _pressedByUs = false; }
            else { Send(MOUSEEVENTF_LEFTDOWN); _releasedByUs = false; _pressedByUs = true; Interlocked.Increment(ref Clicks); }
            return;
        }
        if (_pressedByUs && !_held) Send(MOUSEEVENTF_LEFTUP);
        _pressedByUs = _releasedByUs = false;
    }

    private void HookLoop(ManualResetEventSlim ready)
    {
        _hookThreadId = GetCurrentThreadId();
        _hook = SetWindowsHookExW(WH_MOUSE_LL, _proc, GetModuleHandleW(null), 0);
        if (_hook == 0) Error = $"mouse hook refused ({Marshal.GetLastWin32Error()})";
        ready.Set();
        if (_hook == 0) return;
        while (GetMessageW(out _, 0, 0, 0) > 0) { }
        UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private nint Hook(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<MouseHook>(lParam);
            if (info.ExtraInfo != Marker)
            {
                if (wParam == WM_LBUTTONDOWN) _held = true;
                else if (wParam == WM_LBUTTONUP) _held = false;
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    private void Send(uint flags)
    {
        var input = new Input[] { new() { Type = 0, Mouse = new MouseInput { Flags = flags, ExtraInfo = Marker } } };
        if (SendInput(1, input, Marshal.SizeOf<Input>()) != 1) Error = $"click refused ({Marshal.GetLastWin32Error()})";
    }

    public void Dispose()
    {
        if (_pressedByUs && !_held) Send(MOUSEEVENTF_LEFTUP);
        if (_hookThreadId != 0) PostThreadMessageW(_hookThreadId, WM_QUIT, 0, 0);
        _hookThread.Join(500);
    }
}
