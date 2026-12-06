using System.Runtime.InteropServices;

namespace HunterTools;

// Auto fire (0.11.0): while you hold the left mouse button, the button is
// released and pressed again for you at a steady rate, like an auto-clicker,
// so a bowgun keeps firing without clicking. Only Windows input (SendInput),
// nothing in the game's memory.
// The physical button is followed with a low-level mouse hook on its own
// thread: our own clicks carry a marker (dwExtraInfo) and are ignored there,
// so a release you make is always seen. The plugin says when clicking is
// allowed (option on, bowgun in hand, game in front, no menu using the mouse).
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
    private readonly Thread _hookThread, _clickThread;
    private volatile bool _held, _allowed, _stopping;
    private volatile int _interval = 100;   // ms per click cycle
    private volatile bool _pressedByUs;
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
        _clickThread = new Thread(ClickLoop) { IsBackground = true, Name = "HunterTools auto fire" };
        _clickThread.Start();
    }

    public void Allow(bool allowed, float clicksPerSecond)
    {
        _interval = (int)Math.Clamp(1000 / ToolRules.AutoFireRate(clicksPerSecond), 25, 1000);
        _allowed = allowed;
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

    private void ClickLoop()
    {
        long heldSince = 0;
        while (!_stopping)
        {
            bool active = _held && _allowed;
            if (!active)
            {
                heldSince = 0;
                // Our last click left the button down after you let go: release it.
                if (_pressedByUs && !_held) { Send(MOUSEEVENTF_LEFTUP); _pressedByUs = false; }
                Thread.Sleep(10);
                continue;
            }
            if (heldSince == 0) { heldSince = Environment.TickCount64; Thread.Sleep(10); continue; }
            // Your own press fires the first shot; clicks start after one interval.
            if (Environment.TickCount64 - heldSince < _interval) { Thread.Sleep(5); continue; }
            int half = Math.Max(10, _interval / 2);
            Send(MOUSEEVENTF_LEFTUP);
            Thread.Sleep(half);
            if (!_held || !_allowed || _stopping) { _pressedByUs = false; continue; }
            Send(MOUSEEVENTF_LEFTDOWN);
            _pressedByUs = true;
            Interlocked.Increment(ref Clicks);
            Thread.Sleep(half);
        }
    }

    private void Send(uint flags)
    {
        var input = new Input[] { new() { Type = 0, Mouse = new MouseInput { Flags = flags, ExtraInfo = Marker } } };
        if (SendInput(1, input, Marshal.SizeOf<Input>()) != 1) Error = $"click refused ({Marshal.GetLastWin32Error()})";
    }

    public void Dispose()
    {
        _allowed = false;
        _stopping = true;
        _clickThread.Join(500);
        if (_pressedByUs && !_held) Send(MOUSEEVENTF_LEFTUP);
        if (_hookThreadId != 0) PostThreadMessageW(_hookThreadId, WM_QUIT, 0, 0);
        _hookThread.Join(500);
    }
}
