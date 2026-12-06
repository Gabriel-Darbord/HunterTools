using System.Numerics;

namespace HunterTools;

// Pure movement rules (no engine calls), so tools/Checks covers them.
public static class FlightRules
{
    public static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    // Camera-relative ground direction. Keys are positional (scan codes), so
    // W/A/S/D here are Z/Q/S/D on AZERTY.
    public static Vector3 MoveDirection(float yaw, bool forward, bool back, bool left, bool right)
    {
        if (!float.IsFinite(yaw)) return Vector3.Zero;
        var f = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
        var r = Vector3.Cross(f, Vector3.UnitY); // screen right for the game's view convention
        var desired = f * ((forward ? 1 : 0) - (back ? 1 : 0)) + r * ((right ? 1 : 0) - (left ? 1 : 0));
        return desired.LengthSquared() > .01f ? Vector3.Normalize(desired) : Vector3.Zero;
    }

    // Heading turns toward the input at a bounded rate instead of snapping.
    public static Vector3 Turn(Vector3 previous, Vector3 desired, float delta, float degreesPerSecond = 540)
    {
        if (desired.LengthSquared() < .1f || !float.IsFinite(delta) || delta <= 0) return Vector3.Zero;
        desired = Vector3.Normalize(new Vector3(desired.X, 0, desired.Z));
        if (previous.LengthSquared() < .1f) return desired;
        previous = Vector3.Normalize(new Vector3(previous.X, 0, previous.Z));
        var angle = MathF.Atan2(previous.X * desired.Z - previous.Z * desired.X, Vector3.Dot(previous, desired));
        var step = MathF.Min(MathF.Abs(angle), degreesPerSecond * MathF.PI / 180 * delta) * MathF.Sign(angle);
        var (sin, cos) = MathF.SinCos(step);
        var turned = new Vector3(previous.X * cos - previous.Z * sin, 0, previous.X * sin + previous.Z * cos);
        return turned.LengthSquared() > .1f ? Vector3.Normalize(turned) : desired;
    }

    // ---- freecam ----
    public const float FreecamBaseSpeed = 1500, MouseRadiansPerCount = .00125f, MaxPitch = 1.45f;

    // Yaw as in MoveDirection (0 looks along +Z); pitch positive looks up.
    public static Vector3 LookDirection(float yaw, float pitch)
    {
        var (sinYaw, cosYaw) = MathF.SinCos(yaw); var (sinPitch, cosPitch) = MathF.SinCos(pitch);
        return new Vector3(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
    }
    public static bool LookAngles(Vector3 direction, out float yaw, out float pitch)
    {
        yaw = pitch = 0;
        if (!Finite(direction) || direction.LengthSquared() < 1e-6f) return false;
        direction = Vector3.Normalize(direction);
        yaw = MathF.Atan2(direction.X, direction.Z);
        pitch = Math.Clamp(MathF.Asin(Math.Clamp(direction.Y, -1, 1)), -MaxPitch, MaxPitch);
        return true;
    }
    // Mouse right turns right (yaw toward screen right, which is -yaw here), mouse down looks down.
    public static (float Yaw, float Pitch) Look(float yaw, float pitch, int dx, int dy)
    {
        if (dx is < -4096 or > 4096 || dy is < -4096 or > 4096) return (yaw, pitch); // spikes on focus changes
        yaw -= dx * MouseRadiansPerCount;
        if (yaw > MathF.PI) yaw -= 2 * MathF.PI; else if (yaw < -MathF.PI) yaw += 2 * MathF.PI;
        return (yaw, Math.Clamp(pitch - dy * MouseRadiansPerCount, -MaxPitch, MaxPitch));
    }
    // Wheel: x1.25 per notch (120 units), between x0.1 and x10.
    public static float FreecamSpeed(float speed, int wheel)
    {
        if (wheel == 0 || !float.IsFinite(speed)) return float.IsFinite(speed) ? speed : 1;
        var notches = Math.Clamp(Math.Abs((long)wheel) >= 120 ? wheel / 120f : wheel, -8, 8);
        return Math.Clamp(speed * MathF.Pow(1.25f, notches), .1f, 10);
    }
    // Forward/back follow the view (fly where you look), strafe stays level, F/V are world up/down.
    public static Vector3 FreecamStep(Vector3 eye, float yaw, float pitch, bool forward, bool back, bool left, bool right,
        int vertical, float speed, float delta)
    {
        if (!Finite(eye) || !float.IsFinite(speed) || !float.IsFinite(delta) || delta <= 0 || vertical is < -1 or > 1) return eye;
        var look = LookDirection(yaw, pitch);
        var side = Vector3.Cross(new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)), Vector3.UnitY);
        var move = look * ((forward ? 1 : 0) - (back ? 1 : 0)) + side * ((right ? 1 : 0) - (left ? 1 : 0)) + Vector3.UnitY * vertical;
        if (move.LengthSquared() < .01f) return eye;
        var next = eye + Vector3.Normalize(move) * FreecamBaseSpeed * speed * delta;
        return Finite(next) ? next : eye;
    }

    // Beside a monster on the hunter's side, slightly above, so the teleport
    // never lands inside it.
    public static Vector3 BesideTarget(Vector3 hunter, Vector3 target, Vector3 targetForward, float distance = 1500, float height = 300)
    {
        var away = new Vector3(hunter.X - target.X, 0, hunter.Z - target.Z);
        if (away.LengthSquared() < 1) away = new Vector3(targetForward.X, 0, targetForward.Z);
        if (away.LengthSquared() < 1e-6f) away = Vector3.UnitZ;
        return target + Vector3.Normalize(away) * distance + Vector3.UnitY * height;
    }
}

// Free flight: horizontal camera-relative movement plus up/down, no gravity.
public sealed class FlightMotor
{
    public const float CruiseSpeed = 1950, ClimbSpeed = 1000, BoostMultiplier = 3;
    public bool Active { get; private set; }
    public Vector3 Position { get; private set; }
    public Vector3 Heading { get; private set; }

    public void Reset() { Active = false; Position = Heading = Vector3.Zero; }

    public bool Begin(Vector3 position, Vector3 forward)
    {
        Reset();
        var flat = new Vector3(forward.X, 0, forward.Z);
        if (!FlightRules.Finite(position) || !FlightRules.Finite(flat) || flat.LengthSquared() < 1e-6f) return false;
        Position = position; Heading = Vector3.Normalize(flat); Active = true;
        return true;
    }

    public bool Step(Vector3 horizontal, int vertical, float delta, bool boost, float speed = 1)
    {
        if (!float.IsFinite(speed) || speed <= 0) speed = 1;
        if (!Active || !FlightRules.Finite(horizontal) || vertical is < -1 or > 1 || !float.IsFinite(delta) || delta is <= 0 or > .25f) return false;
        var flat = new Vector3(horizontal.X, 0, horizontal.Z);
        bool moving = flat.LengthSquared() > .1f;
        if (moving) Heading = FlightRules.Turn(Heading, flat, delta);
        var direction = (moving ? Heading : Vector3.Zero) + Vector3.UnitY * vertical;
        if (direction.LengthSquared() > .01f)
        {
            direction = Vector3.Normalize(direction);
            Position += new Vector3(direction.X * CruiseSpeed, direction.Y * ClimbSpeed, direction.Z * CruiseSpeed) * delta * speed * (boost ? BoostMultiplier : 1);
        }
        if (!FlightRules.Finite(Position)) { Reset(); return false; }
        return true;
    }

    public Quaternion Rotation => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(Heading.X, Heading.Z));
}
