using System.Runtime.InteropServices;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Auto fire: while you hold the left mouse button with a bowgun, the game is
// shown the button released for a moment after each shot, then pressed again,
// so the gun keeps firing without clicking.
// 0.13.3: no more Windows input. Clicks sent with SendInput (0.11.0-0.13.2)
// never reached the gun: the game reads the mouse through DirectInput, which
// merges every mouse, so a synthetic release did not end the real mouse's
// press and only the first shot went off. Now the release is written where
// the game itself reads the button: sMhMouse+0x108, the combat buttons, bit 0
// the left one, the byte SharpPluginLoader clears to keep clicks over its
// windows from the game (Core Renderer.cs, its sMhMouse update hook). This
// class hooks the same update, the sMhMouse singleton's virtual function 6
// (singleton checked by its DTI name), after the loader's hook: the button
// state is read once the update ran, and bit 0 is cleared on release frames.
// The press is held until the gun fires (the loaded count drops, a
// Wyvernblast is used, Wyvernsnipe leaves its ready state) or 200 ms of game
// time pass (10 ms at x20); the release then lasts one mouse update and the
// press comes back on the next. 0.13.4: phases are counted in mouse updates,
// not real milliseconds: at x10 and above the 30 ms release of 0.13.3 lasted
// long enough in game time for Wyvernsnipe's prone pose to end between shots.
// While Wyvernheart's rounds go down (fired by holding) the press is kept.
// The pace is the gun's own: recoil, reload and hunter speed decide it.
internal sealed class RapidFire : IDisposable
{
    private const int CombatButtons = 0x108;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void MouseUpdate(nint mouse);

    private enum State { Idle, Pressed, Released }
    private readonly Hook<MouseUpdate> _hook;
    private volatile bool _held, _release;
    private State _state;
    private long _since;
    private int _enteredAt;
    public int Updates, Clicks;

    public RapidFire()
    {
        var mouse = SingletonManager.GetSingleton("sMhMouse");
        if (mouse is null || mouse.Instance == 0) throw new InvalidOperationException("mouse data not found");
        if (!mouse.Is("sMhMouse")) throw new InvalidDataException("mouse data is not sMhMouse");
        _hook = Hook.Create<MouseUpdate>(mouse.GetVirtualFunction(6), Update);
    }

    // The left button as the game saw it at the last update, before any release of ours.
    public bool Held => _held;

    private void Update(nint mouse)
    {
        _hook.Original(mouse);
        try
        {
            Interlocked.Increment(ref Updates);
            ref byte buttons = ref MemoryUtil.GetRef<byte>(mouse + CombatButtons);
            _held = (buttons & 1) != 0;
            if (_release) buttons &= 0xFE;
        }
        catch { _release = false; }
    }

    // Game thread, once a frame; shot: the gun fired since the last frame;
    // holding: a held special shot is firing; speed: the hunter's animation speed.
    // While allowed and held: keep the press until a shot (or the timeout),
    // then show a release for one mouse update, then the press again.
    public void Frame(bool allowed, bool shot, bool holding, float speed)
    {
        long now = Environment.TickCount64;
        if (!allowed || !_held) { _state = State.Idle; _release = false; return; }
        bool seen = Volatile.Read(ref Updates) - _enteredAt >= 1;   // the game read this phase at least once
        switch (_state)
        {
            case State.Idle:          // your own press is the first one
                Enter(State.Pressed, now);
                break;
            case State.Pressed when holding:
                _since = now;
                break;
            case State.Pressed when seen && (shot || now - _since >= ToolRules.PressTimeout(speed)):
                Enter(State.Released, now);
                break;
            case State.Released when seen:
                Interlocked.Increment(ref Clicks);
                Enter(State.Pressed, now);
                break;
        }
        _release = _state == State.Released;
    }

    private void Enter(State state, long now) { _state = state; _since = now; _enteredAt = Volatile.Read(ref Updates); }

    public void Dispose()
    {
        _release = false;
        _hook.Dispose();
    }
}
