using System.Runtime.InteropServices;
using SharpPluginLoader.Core.Memory;

namespace HunterTools;

// Godmode for your own hunter only. Two game routines change a health
// component: an adjust (current += amount) and a set (current = value). Both
// are hooked; for the one protected component (your hunter's, player+0x7630)
// damage is dropped and lowering sets are held at the current value. Healing
// and every other entity pass through unchanged. Moved from BeTheMonster
// (HunterTestProtection, 1.31 to 1.33), unchanged in behaviour.
// Damage multipliers (0.13.0): the same two routines scale every loss of
// health on the monsters' health components ("all damage dealt") and on your
// hunter's ("all damage taken"), whatever hit it: melee, shells, blights.
// Adjust: a negative amount is multiplied. Set: a lower value is moved so
// the drop is multiplied. A set made from inside an adjust is not scaled again.
internal sealed class HealthGuard : IDisposable
{
    public const int AdjustRva = 0x1216880, SetRva = 0x1216940;
    // Instruction bytes at each entry, checked before hooking (game 15.23, build 421810).
    public const string AdjustBytes = "F30F5849640F2F0DCC95C3017312", SetBytes = "4584C0741FF30F5F0D0B95C3010F57C0";

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void AdjustHealth(nint health, float amount);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void SetHealth(nint health, float value, byte flags);

    private Hook<AdjustHealth>? _adjust;
    private Hook<SetHealth>? _set;
    private nint _protected, _player;
    private volatile nint[] _monsters = [];
    private float _dealt = 1, _taken = 1;
    [ThreadStatic] private static int _inAdjust;

    public HealthGuard(nint image)
    {
        if (!Matches(image + AdjustRva, AdjustBytes) || !Matches(image + SetRva, SetBytes))
            throw new InvalidDataException("Hunter health routines differ from game build 421810.");
        try
        {
            _adjust = Hook.Create<AdjustHealth>(image + AdjustRva, (health, amount) =>
            {
                _inAdjust++;
                try { _adjust!.Original(health, Adjust(health, amount)); }
                finally { _inAdjust--; }
            });
            _set = Hook.Create<SetHealth>(image + SetRva, (health, value, flags) =>
                _set!.Original(health, Protect(health, _inAdjust > 0 ? value : ScaleSet(health, value)), flags));
        }
        catch { Dispose(); throw; }
    }

    private float Factor(nint health)
    {
        if (health == 0) return 1;
        if (health == Volatile.Read(ref _player)) return Volatile.Read(ref _taken);
        foreach (var monster in _monsters) if (monster == health) return Volatile.Read(ref _dealt);
        return 1;
    }

    private float Adjust(nint health, float amount)
    {
        if (health == 0 || !(amount < 0)) return amount;
        if (health == Volatile.Read(ref _protected)) return 0;
        float factor = Factor(health);
        return factor == 1 ? amount : ToolRules.ScaleDamage(amount, factor);
    }

    private float ScaleSet(nint health, float value)
    {
        float factor = Factor(health);
        if (factor == 1) return value;
        float current = Marshal.PtrToStructure<float>(health + 0x64);
        if (!float.IsFinite(current) || !float.IsFinite(value) || value >= current) return value;
        return MathF.Max(0, current - ToolRules.ScaleDamage(current - value, factor));
    }

    // Game thread: who is who, and the factors.
    public void Scale(nint player, nint[] monsters, float dealt, float taken)
    {
        Volatile.Write(ref _player, player);
        _monsters = monsters;
        Volatile.Write(ref _dealt, dealt);
        Volatile.Write(ref _taken, taken);
    }

    private float Protect(nint health, float value)
    {
        if (health == 0 || health != Volatile.Read(ref _protected)) return value;
        float current = Marshal.PtrToStructure<float>(health + 0x64);
        return current > 0 && value < current ? current : value;
    }

    // 0 protects nothing.
    public void Protect(nint health) => Volatile.Write(ref _protected, health);

    private static bool Matches(nint address, string hex)
    {
        var expected = Convert.FromHexString(hex);
        var actual = new byte[expected.Length];
        Marshal.Copy(address, actual, 0, actual.Length);
        return actual.AsSpan().SequenceEqual(expected);
    }

    public void Dispose()
    {
        Protect(0);
        Scale(0, [], 1, 1);
        _set?.Dispose();
        _adjust?.Dispose();
    }
}
