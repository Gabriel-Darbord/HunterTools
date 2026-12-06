using System.Runtime.InteropServices;

namespace HunterTools;

// Auto fire: while you hold the left mouse button, the button is released and
// pressed again for you, so a bowgun keeps firing without clicking. Only
// Windows input (SendInput), nothing in the game's memory.
// 0.13.1: no set rate, and each press is held until the gun fires. The
// physical press counts as the first one; once the plugin sees a shot (the
// loaded ammo count drops) the button is released, held up for at least two
// frames and 30 ms, then pressed again. A press with no shot seen is released
// after 200 ms (recoil, reload, or ammo the plugin cannot read), so the pace is
// the gun's own. (0.11.1 alternated press and release every frame, which the
// game never took as a shot.)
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
    private enum State { Idle, Pressed, Released }
    private const long MinPhaseMs = 30, PressTimeoutMs = 200;
    private const int MinPhaseFrames = 2;
    private State _state;
    private bool _pressedByUs;
    private long _since;
    private int _frames;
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

    // Game thread, once a frame; shot: the gun fired since the last frame.
    // While allowed and held: keep the press until a shot (or the timeout),
    // then release, then press again. Otherwise give the button back to the
    // hand: no press of ours left down, no release of ours left up.
    public void Frame(bool allowed, bool shot)
    {
        long now = Environment.TickCount64;
        if (allowed && _held)
        {
            _frames++;
            long elapsed = now - _since;
            switch (_state)
            {
                case State.Idle:          // the physical press is the first one
                    Enter(State.Pressed, now);
                    break;
                case State.Pressed when (shot || elapsed >= PressTimeoutMs) && elapsed >= MinPhaseMs && _frames >= MinPhaseFrames:
                    Send(MOUSEEVENTF_LEFTUP); _pressedByUs = false;
                    Enter(State.Released, now);
                    break;
                case State.Released when elapsed >= MinPhaseMs && _frames >= MinPhaseFrames:
                    Send(MOUSEEVENTF_LEFTDOWN); _pressedByUs = true; Interlocked.Increment(ref Clicks);
                    Enter(State.Pressed, now);
                    break;
            }
            return;
        }
        if (_state == State.Released && _held) Send(MOUSEEVENTF_LEFTDOWN);   // still held by hand: press it back
        else if (_pressedByUs && !_held) Send(MOUSEEVENTF_LEFTUP);
        _pressedByUs = false;
        _state = State.Idle;
    }

    private void Enter(State state, long now) { _state = state; _since = now; _frames = 0; }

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
