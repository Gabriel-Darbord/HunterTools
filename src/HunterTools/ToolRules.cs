using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace HunterTools;

public enum ShapeKind { Sphere, Capsule, Obb, Box }

// One collision shape as the game stores it (MtGeometry data at +0x10).
// Obb keeps the raw 0x50 bytes (4x4 transform + extents) to hand to the
// renderer unchanged.
public sealed record Shape(ShapeKind Kind, Vector3 A, Vector3 B, float Radius, byte[]? Raw = null)
{
    public Vector3 Center => Kind == ShapeKind.Sphere || Kind == ShapeKind.Obb ? A : (A + B) / 2;
}

// Status window look, saved in %APPDATA%\HunterTools\settings.json.
public sealed class WindowSettings
{
    public float Background { get; set; } = .75f;  // window background opacity
    public float Content { get; set; } = 1;        // text and frame opacity
    public bool ShowKeys { get; set; } = true;
    public bool Visible { get; set; } = true;
    public float X { get; set; } = 16;
    public float Y { get; set; } = 16;
}

// Pure rules for the 0.3 tools (no engine calls), so tools/Checks covers them.
public static class ToolRules
{
    public const int GeometryBytes = 0x50;
    public const float MaxShapeSize = 10000;   // 100 m: anything larger is not a hitbox
    public const float FarLimit = 10000;       // shapes farther than 100 m from their owner are not drawn

    static float F(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
    static Vector3 V(ReadOnlySpan<byte> data, int offset) => new(F(data, offset), F(data, offset + 4), F(data, offset + 8));
    static bool Size(float value) => float.IsFinite(value) && value > 0 && value <= MaxShapeSize;

    // GeometryType values from SharpPluginLoader's MtGeometry: Sphere 5, Capsule 6, Aabb 7, Obb 8.
    // Layouts from its MtTypes: MtSphere (center, radius at +0xC), MtCapsule (p1, p2 at +0x10,
    // radius at +0x20), MtAabb (min, max at +0x10), MtObb (4x4 transform, extents at +0x40).
    public static bool TryDecode(int type, ReadOnlySpan<byte> data, [NotNullWhen(true)] out Shape? shape)
    {
        shape = null;
        if (data.Length < GeometryBytes) return false;
        switch (type)
        {
            case 5:
                { var c = V(data, 0); var r = F(data, 0xC); if (FlightRules.Finite(c) && Size(r)) shape = new(ShapeKind.Sphere, c, c, r); break; }
            case 6:
                {
                    var a = V(data, 0); var b = V(data, 0x10); var r = F(data, 0x20);
                    if (FlightRules.Finite(a) && FlightRules.Finite(b) && Size(r) && Vector3.Distance(a, b) <= MaxShapeSize) shape = new(ShapeKind.Capsule, a, b, r);
                    break;
                }
            case 7:
                {
                    var min = V(data, 0); var max = V(data, 0x10); var size = max - min;
                    if (FlightRules.Finite(min) && FlightRules.Finite(max) && size.X >= 0 && size.Y >= 0 && size.Z >= 0 && size.Length() <= MaxShapeSize)
                        shape = new(ShapeKind.Box, min, max, 0);
                    break;
                }
            case 8:
                {
                    for (int i = 0; i < 16; i++) if (!float.IsFinite(F(data, i * 4))) return false;
                    var extents = V(data, 0x40);
                    if (!Size(extents.X) || !Size(extents.Y) || !Size(extents.Z)) return false;
                    var center = V(data, 0x30); // translation row of a row-major 4x4 (as Node.WorldMatrix)
                    shape = new(ShapeKind.Obb, center, extents, 0, data[..GeometryBytes].ToArray());
                    break;
                }
        }
        return shape is not null;
    }

    public static bool NearOwner(Shape shape, Vector3 owner) =>
        FlightRules.Finite(owner) && Vector3.Distance(shape.Center, owner) <= FarLimit;

    // The 12 edges of an axis-aligned box.
    public static IEnumerable<(Vector3 From, Vector3 To)> BoxEdges(Vector3 min, Vector3 max)
    {
        var c = new Vector3[8];
        for (int i = 0; i < 8; i++) c[i] = new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        for (int i = 0; i < 8; i++)
            foreach (var bit in new[] { 1, 2, 4 })
                if ((i & bit) == 0) yield return (c[i], c[i | bit]);
    }

    // Ctrl+H: halve the monster's current health, never below 1.
    public static float Halve(float health) => float.IsFinite(health) && health > 1 ? MathF.Max(1, health / 2) : health;

    // Menu slider: a percentage of max health, at least 1.
    public const float MaxHealthNumber = 10_000_000;
    public static bool ValidHealthNumbers(float now, float max) =>
        float.IsFinite(now) && float.IsFinite(max) && max >= 1 && max <= MaxHealthNumber && now >= 1 && now <= max;

    public static float HealthAt(float max, float percent) =>
        float.IsFinite(max) && max > 0 && float.IsFinite(percent) ? MathF.Max(1, max * Math.Clamp(percent, 0, 100) / 100) : float.NaN;

    // Speed ladder (hunter Ctrl+R, monsters Ctrl+M): one step slower or faster,
    // stopping at both ends. A value off the ladder (set with the F9 slider)
    // steps to the next rung in that direction.
    public static readonly float[] SpeedSteps = [.1f, .25f, .5f, 1, 1.5f, 2, 3, 5, 10, 20, 50];
    public const float MinSpeed = .1f, MaxSpeed = 50;
    public static float StepSpeed(float current, int direction)
    {
        if (!float.IsFinite(current)) current = 1;
        if (direction > 0) { foreach (var s in SpeedSteps) if (s > current + .001f) return s; return SpeedSteps[^1]; }
        if (direction < 0) { for (int i = SpeedSteps.Length - 1; i >= 0; i--) if (SpeedSteps[i] < current - .001f) return SpeedSteps[i]; return SpeedSteps[0]; }
        return current;
    }
    // Motion blend frames at hunter speed x factor (a blend of 0 stays a cut).
    public static float ScaleBlend(float frames, float factor) =>
        float.IsFinite(frames) && frames > 0 && float.IsFinite(factor) && factor > 0 && factor != 1 ? frames / factor : frames;
    // Bowgun clip entry: clip size 0 to 99, loaded rounds within it.
    public static bool PlausibleClip(int loaded, int clip) => clip is >= 0 and <= 99 && loaded >= 0 && loaded <= clip;
    // Bowgun fire speed: hunter speed factor while firing, 1 (off) to 20.
    // The game fires one shot per click and a click needs a frame pressed and a
    // frame released, so at 60 frames a second about 30 shots a second is the
    // most auto fire can reach (x23 for a 0.78 s shot). 0.17.0 tried x50: the
    // user saw the casings fly out but no bullet and no damage (the frame that
    // spawns the bullet is skipped), while x20 fired fine. The slider still goes
    // to x50, with a warning above SafeFireSpeed and a shots-per-second readout,
    // to find where each ammo starts losing bullets; while firing the hunter's
    // whole speed (hunter speed x fire speed) is held at MaxFireSpeed.
    public const float MaxFireSpeed = 50, SafeFireSpeed = 20;
    public static float FireSpeed(float value) => !float.IsFinite(value) || value < 1.02f ? 1 : Math.Min(value, MaxFireSpeed);

    // No knockback (0.15.0): a monster hit's knockback type (AttackParam+0xA0,
    // SharpPluginLoader's KnockbackType) becomes NoKnock (39), so it neither
    // flinches, trips, launches nor pushes the hunter; roars, wind pressure and
    // tremors are knockback types too. Grabs (pinned, vortex, Vaal Hazak's
    // drain, 51) are kept: a monster's grab move expects the hunter it holds.
    public const uint NoKnock = 39;
    public static uint NoKnockback(uint type) => type is 1 or 2 or 20 or 21 or 48 or 49 or 51 ? type : NoKnock;

    // Actions hunter speed leaves at normal speed (0.15.0): aiming and shooting
    // the capture net (Common::SLINGER_MUSHI_AMI_*) hung the game above x1.
    public static bool KeepsNormalSpeed(string? action) => action is not null && action.Contains("MUSHI_AMI", StringComparison.Ordinal);

    // Bowgun ammo table ids (Plugin.ShellTable), from MHW-Editor's lookups.
    // Recoil: kind (N normal, C cluster, R rapid fire) and level (+1 lowest);
    // null: auto-reload (10), Wyvern (17), sticky rapid fire (35), unknown.
    public static (char Kind, int Level)? RecoilKind(byte id) => id switch
    {
        0 => ('N', 1), 1 or 2 or 3 or 36 => ('N', 2), 24 or 11 or 7 or 20 or 5 or 4 or 32 => ('N', 3),
        25 or 19 or 8 or 12 or 13 or 6 or 9 or 21 => ('N', 4),
        18 => ('C', 1), 27 or 14 => ('C', 2), 26 or 22 or 15 or 23 or 16 => ('C', 3),
        29 or 28 or 30 or 34 => ('R', 2), 33 or 31 => ('R', 3),
        _ => null,
    };
    public static bool KnownRecoil(byte id) => RecoilKind(id) is not null || id is 10 or 17 or 35;
    // Reload: 0 fast, 1 normal, 2 slow, 3 very slow.
    public static int? ReloadRank(byte id) => id switch
    {
        17 => 0, 14 or 0 or 1 or 18 => 1, 15 or 3 or 2 or 16 or 4 or 5 or 11 => 2,
        19 or 13 or 8 or 12 or 20 or 9 or 6 or 7 or 10 => 3, _ => null,
    };
    // The lowest recoil of the same kind among the ids used for this ammo type (seen), else the id itself.
    public static byte LowestRecoil(byte id, IReadOnlyCollection<byte> seen)
    {
        if (RecoilKind(id) is not { } kind) return id;
        var better = seen.Where(s => RecoilKind(s) is { } k && k.Kind == kind.Kind && k.Level < kind.Level)
            .GroupBy(s => s).OrderBy(g => RecoilKind(g.Key)!.Value.Level).ThenByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
        return better?.Key ?? id;
    }
    public static byte FastestReload(byte id, IReadOnlyCollection<byte> seen)
    {
        if (ReloadRank(id) is not { } rank) return id;
        var better = seen.Where(s => ReloadRank(s) < rank)
            .GroupBy(s => s).OrderBy(g => ReloadRank(g.Key)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
        return better?.Key ?? id;
    }

    // No knockback (0.17.0): hit reactions of the hunter replaced by idle when the
    // game starts them (names from the running game, notes/hunter-actions-hbg.txt
    // in the workspace): flinches, knock-downs, launches, wind, tremor, roar and
    // mud reactions, slams into walls or the ground, and the lying poses after
    // them. Kept: grabs (CATCH), paralysis, sleep, stun, deaths, scripted hits
    // (EM*_ names), climbing and weapon guard reactions.
    private static readonly string[] Reactions =
        ["::DAMAGE_S_", "::DAMAGE_HIP_DOWN", "::DAMAGE_KNEEL_DOWN", "::DAMAGE_SMASH", "::DAMAGE_QUAKE", "::DAMAGE_EAR", "::DAMAGE_WIND",
         "::DAMAGE_MUD", "::MUD_DAMAGE_S", "::DAMAGE_GROUND_SLAM", "::DAMAGE_WALL_", "::DAMAGE_SLOPE_SLAM", "::DAMAGE_AIR_SLIP",
         "::DAMAGE_SLIP_FALL", "::DOWN_FACEUP_IDLE", "::DOWN_FACEDOWN_IDLE", "::DOWN_UPPER_"];
    private static readonly string[] ReactionsKept = ["PARALYSE", "SLEEP", "STUN", "CATCH", "EGG", "GESTURE", "ZOMBIE"];
    public static bool CancelsReaction(string? action) =>
        action is not null && action.StartsWith("Common::", StringComparison.Ordinal)
        && Reactions.Any(r => action.Contains(r, StringComparison.Ordinal))
        && !ReactionsKept.Any(k => action.Contains(k, StringComparison.Ordinal));

    // No afflictions (0.21.0), second layer: the hunter's ailment reactions
    // (paralysis, sleep, stun and flash stun, with the falls into them from the
    // air, the ground or a mount) become idle like the knockback reactions. Names
    // from notes/hunter-actions-hbg.txt in the workspace. The first layer clears
    // the ailment buildup of monster hits (Plugin.Damage).
    private static readonly string[] Afflictions = ["PARALYSE", "SLEEP", "::DAMAGE_STUN", "::DAMAGE_FLASH_STUN", "_TO_STUN"];
    public static bool CancelsAffliction(string? action) =>
        action is not null && action.StartsWith("Common::", StringComparison.Ordinal)
        && Afflictions.Any(a => action.Contains(a, StringComparison.Ordinal))
        && !action.Contains("CATCH", StringComparison.Ordinal);

    // 0.18.1: monster no knockback. Reaction names from the action lists of three
    // large monsters read in the running game (2026-12-11): flinches (DAMAGE_LOW,
    // _HIGH, _HEAD_LOW, _TAIL_BREAK, _PETIT, _SUPER, _COUNTER), topples and
    // knock-downs (DAMAGE_DOWN*, _RUSH_DOWN, _DROP_TO_GROUND, SWIM_DAMAGE_DOWN_*),
    // knocked out of the air (DAMAGE_FLY, _AIR) and hits by rocks, Dragonator and
    // Palico mines. Ailments, traps, capture, flash, vines, clutch claw, mounting,
    // slides and deaths are not in the list.
    private static readonly string[] MonsterReactions =
        ["DAMAGE_LOW", "DAMAGE_HIGH", "DAMAGE_HEAD_LOW", "DAMAGE_TAIL_BREAK", "DAMAGE_PETIT", "DAMAGE_SUPER", "DAMAGE_COUNTER",
         "DAMAGE_DOWN", "DAMAGE_RUSH_DOWN", "DAMAGE_RUSH_TURN_DOWN", "DAMAGE_DROP_TO_GROUND", "SWIM_DAMAGE_LOW", "SWIM_DAMAGE_DOWN_",
         "DAMAGE_ROCK", "DAMAGE_DRAGON_CANNON", "DAMAGE_OTOMO_MINE"];
    private static readonly string[] MonsterReactionsExact = ["ACTION::DAMAGE_FLY", "ACTION::DAMAGE_AIR"];
    public static bool MonsterReactionCancelled(string? action) =>
        action is not null && action.StartsWith("ACTION::", StringComparison.Ordinal)
        && (MonsterReactionsExact.Contains(action) || MonsterReactions.Any(r => action.AsSpan(8).StartsWith(r, StringComparison.Ordinal)));

    // Signed difference a - b in degrees, in (-180, 180].
    public static float AngleDifference(float a, float b)
    {
        float d = (a - b) % 360;
        if (d > 180) d -= 360;
        if (d <= -180) d += 360;
        return d;
    }

    // 0.17.0: fire speed (not hunter speed) leaves Wyvernsnipe (SIT_AIM) at the
    // hunter speed: sped up, its shot went missing. Leaving moving actions out too
    // (walk, turn, dodge...) took the fire rate boost away as well, so the user
    // chose to keep fast legs with a fast fire rate.
    private static readonly string[] FireSpeedSkips = ["SIT_AIM"];
    public static bool SkipsFireSpeed(string? action) => action is not null && FireSpeedSkips.Any(k => action.Contains(k, StringComparison.Ordinal));

    // Auto fire: a press with no shot seen is released after 200 ms of game
    // time, so at x20 after 10 ms (the release itself lasts one mouse update).
    public const long PressTimeoutMs = 200;
    public static long PressTimeout(float speed) => !float.IsFinite(speed) || speed <= 1 ? PressTimeoutMs : Math.Max(1, (long)(PressTimeoutMs / speed));

    // What auto fire reads each frame from the bowgun (Plugin.AutoFire):
    // equipped ammo index and its loaded count, light bowgun Wyvernblast count,
    // heavy bowgun special type (1 Wyvernheart, 2 Wyvernsnipe), Wyvernheart
    // rounds and Wyvernsnipe recharge (0 when ready). -1 / NaN when unknown.
    public readonly record struct BowgunShot(int Ammo, int Loaded, int Mines, int Kind, float Heart, float Snipe)
    {
        public static readonly BowgunShot None = new(-1, 0, -1, 0, float.NaN, float.NaN);
    }

    // A shot since the last frame: the loaded count of the same ammo dropped, a
    // Wyvernblast was used, or Wyvernsnipe left its ready state.
    public static bool ShotFired(BowgunShot before, BowgunShot now) =>
        (now.Ammo >= 0 && now.Ammo == before.Ammo && now.Loaded < before.Loaded) ||
        (now.Mines >= 0 && before.Mines >= 0 && now.Mines < before.Mines) ||
        (now.Kind == 2 && before.Kind == 2 && before.Snipe == 0 && now.Snipe > 0);

    // 0.21.0: Wyvernsnipe repeats while the button is held, kneeling (SIT_AIM_IDLE
    // between shots). Auto fire's release after each snipe made the hunter stand
    // up (SIT_AIM_TO_IDLE) and kneel again (SHOOT_SIT_AIM_QUICK), seen live on
    // 2026-12-19 at x15: auto fire keeps the press during every SIT_AIM action.
    public static bool Sniping(string? action) => action is not null && action.Contains("SIT_AIM", StringComparison.Ordinal);

    // 0.21.1: recorded 2026-12-20 at snipe speed x15 with 0.21.0: a held button
    // gives one snipe only (SHOOT_SIT_AIM, SHOOT_SIT_AIM_END, IDLE: the hunter
    // stands up by itself, IDLE_TO_SIT_AIM, then SIT_AIM_IDLE for 4 s with no
    // second snipe: a snipe needs a new press). So auto fire holds the press
    // through the snipe and the kneel, and re-presses only in SIT_AIM_IDLE.
    public static bool SnipeHold(string? action) => Sniping(action) && !action!.EndsWith("::SIT_AIM_IDLE", StringComparison.Ordinal);

    // 0.21.1 Stay kneeling: with auto fire and the button held, the stand-up the
    // game starts after a snipe (IDLE or SIT_AIM_TO_IDLE after a SHOOT_SIT_AIM...,
    // or SIT_AIM_TO_IDLE from SIT_AIM_IDLE on auto fire's short release) becomes
    // SIT_AIM_IDLE, so the next snipe starts from the kneel.
    // 0.21.2: tried 2026-12-20 with 0.21.1: snipes repeated (about 4-5 a second at
    // x15) but the hunter still stood up: the stand-up is SHOOT_SIT_AIM_END itself,
    // played before the IDLE that 0.21.1 redirected. So the shot's end
    // (SHOOT_SIT_AIM or SHOOT_SIT_AIM_QUICK to SHOOT_SIT_AIM_END) goes to the kneel too.
    public static bool StandsUpFromSnipe(string? previous, string? next)
    {
        if (previous is null || next is null) return false;
        bool afterShot = previous.Contains("::SHOOT_SIT_AIM", StringComparison.Ordinal);
        bool kneeling = previous.EndsWith("::SIT_AIM_IDLE", StringComparison.Ordinal);
        bool shotEnds = afterShot && !previous.EndsWith("::SHOOT_SIT_AIM_END", StringComparison.Ordinal) && next.EndsWith("::SHOOT_SIT_AIM_END", StringComparison.Ordinal);
        bool standing = shotEnds || next.EndsWith("::SIT_AIM_TO_IDLE", StringComparison.Ordinal) || (afterShot && next.EndsWith("::IDLE", StringComparison.Ordinal));
        return standing && (afterShot || kneeling) && previous.StartsWith("WP_12::", StringComparison.Ordinal);
    }

    // 0.21.0 Find best fire speed (Plugin.FireTune): the speeds tried, as the
    // combined factor the hunter's animations get (hunter speed x fire speed, at
    // most MaxFireSpeed), turned into fire speeds for the hunter speed set now.
    // Fire speed 1 is always tried first; speeds the slider cannot reach are left out.
    public static readonly float[] TuneSpeeds = [1, 1.5f, 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 25, 30, 40, 50];
    public static float[] TuneCandidates(float hunterSpeed)
    {
        if (!float.IsFinite(hunterSpeed) || hunterSpeed <= 0) hunterSpeed = 1;
        var list = new List<float> { 1 };
        foreach (var combined in TuneSpeeds)
        {
            float fire = MathF.Round(combined / hunterSpeed, 2);
            if (fire <= list[^1] || fire > MaxFireSpeed || hunterSpeed * fire > MaxFireSpeed + 0.01f) continue;
            list.Add(fire);
        }
        return list.ToArray();
    }
    // The speed to keep: the lowest one within 3% of the most bullets a second
    // seen (a faster one gains nothing and loses shots sooner). null: none seen.
    public static int? BestTune(IReadOnlyList<float> rates)
    {
        float top = rates.Count == 0 ? 0 : rates.Max();
        if (!(top > 0)) return null;
        for (int i = 0; i < rates.Count; i++) if (rates[i] >= top * 0.97f) return i;
        return null;
    }
    // Stop early: the last two speeds tried both gave under 70% of the best so far.
    public static bool TuneStops(IReadOnlyList<float> rates)
    {
        if (rates.Count < 3) return false;
        float top = rates.Take(rates.Count - 2).Max();
        return top > 0 && rates[^1] < top * 0.7f && rates[^2] < top * 0.7f;
    }

    // Wyvernheart is fired by holding: while its rounds go down, auto fire keeps the press.
    public static bool HeartFiring(BowgunShot before, BowgunShot now) =>
        now.Kind == 1 && before.Kind == 1 && now.Heart < before.Heart;

    // Wyvernheart in special mode spins up while the button is held and fires
    // only after that; auto fire's re-presses restarted the spin-up, so it never
    // fired (seen 2026-12-20: 11 s and 14 s holds, no bullet). With a Wyvernheart
    // gun, once the button has been held this long without a normal shot, auto
    // fire holds the press until the button is let go.
    public const double GatlingWait = .35;
    public static bool HoldForGatling(int kind, double heldSeconds, bool shotSincePress) =>
        kind == 1 && !shotSincePress && heldSeconds >= GatlingWait;
    // F9 speed sliders: clamped to the ladder's ends, close to 1 snaps to normal.
    public static float SpeedFactor(float value) =>
        !float.IsFinite(value) ? 1 : MathF.Abs(value - 1) < .02f ? 1 : Math.Clamp(value, MinSpeed, MaxSpeed);

    // Flight speed: a factor on cruise and climb speed (Shift still x3 on top).
    public const float MinFlightSpeed = .25f, MaxFlightSpeed = 20;
    public static float FlightSpeed(float value) =>
        !float.IsFinite(value) ? 1 : MathF.Abs(value - 1) < .02f ? 1 : Math.Clamp(value, MinFlightSpeed, MaxFlightSpeed);
    public static bool PlausibleSpeed(float speed) => float.IsFinite(speed) && speed > 0 && speed <= 10;

    // Stamina component sanity: hunter health and stamina maxima are small positive numbers.
    public static bool PlausibleVital(float max) => float.IsFinite(max) && max > 0 && max <= 1000;

    // Status window opacity: 10% steps; text never below 30% so it stays findable.
    public const float MinContent = .3f;
    public static float StepOpacity(float value, int direction, float min)
    {
        if (!float.IsFinite(value)) value = 1;
        // Snap to the next 10% mark in that direction (0.75 -> 0.8 up, 0.7 down).
        var tenths = direction > 0 ? MathF.Floor(value * 10 + .001f) + 1 : direction < 0 ? MathF.Ceiling(value * 10 - .001f) - 1 : MathF.Round(value * 10);
        return Math.Clamp(tenths / 10, min, 1);
    }
    public static WindowSettings Sanitize(WindowSettings s)
    {
        s.Background = float.IsFinite(s.Background) ? Math.Clamp(s.Background, 0, 1) : .75f;
        s.Content = float.IsFinite(s.Content) ? Math.Clamp(s.Content, MinContent, 1) : 1;
        if (!float.IsFinite(s.X) || !float.IsFinite(s.Y) || s.X is < -100 or > 10000 || s.Y is < -100 or > 10000) { s.X = 16; s.Y = 16; }
        return s;
    }

    // Exponential smoothing for the frame-time readout; the first sample is taken as is.
    public static double Smooth(double previous, double sample) =>
        !double.IsFinite(sample) || sample < 0 ? previous : previous <= 0 ? sample : previous * .9 + sample * .1;

    // SharpPluginLoader (2.0.0, still in 3.1.0) builds monster names with
    // new string(sbyte*), which decodes the game's UTF-8 text with the Windows
    // ANSI code page: "Fléau" arrives as "FlÃ©au". Re-encode with that code
    // page and decode as strict UTF-8; anything that does not round-trip is
    // returned unchanged.
    public static string RepairAnsiUtf8(string text, int codePage)
    {
        if (string.IsNullOrEmpty(text) || text.All(c => c < 0x80)) return text;
        try
        {
            byte[] bytes;
            if (codePage == 1252)
            {
                // Exact inverse of Windows' 1252 table, including the five bytes it
                // passes through unchanged (0x81, 0x8D, 0x8F, 0x90, 0x9D).
                bytes = new byte[text.Length];
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    int index = Cp1252High.IndexOf(c);
                    if (index >= 0) bytes[i] = (byte)(0x80 + index);
                    else if (c <= 0xFF) bytes[i] = (byte)c;
                    else return text;
                }
            }
            else
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                bytes = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(text);
            }
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (Exception) { return text; }
    }

    // Unicode characters of Windows-1252 bytes 0x80 to 0x9F ('\0' marks the five undefined ones).
    private const string Cp1252High = "\u20AC\0\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\0\u017D\0" +
        "\0\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\0\u017E\u0178";

    // Saved positions (record at the end of this file): finite, inside the game's coordinate range, short printable name.
    public static bool ValidSavedPosition(SavedPosition? p) =>
        p is not null && !string.IsNullOrWhiteSpace(p.Name) && p.Name.Length <= 40 &&
        float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) &&
        MathF.Abs(p.X) < 1e6f && MathF.Abs(p.Y) < 1e6f && MathF.Abs(p.Z) < 1e6f;

    public static string PositionName(string? name, int number)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > 40) clean = clean[..40].TrimEnd();
        return clean.Length > 0 ? clean : $"Position {number}";
    }

    // Mantle times: full between 1 s and 1 h, time left between 0 and full.
    public static bool PlausibleToolTime(float left, float full) =>
        float.IsFinite(left) && float.IsFinite(full) && full >= 1 && full <= 3600 && left >= 0 && left <= full + .01f;

    // Damage tweaks: factor 0 (no damage) to 100, anything else back to 1.
    public const float MaxDamageFactor = 100;
    public static float DamageFactor(float factor) => float.IsFinite(factor) ? Math.Clamp(factor, 0, MaxDamageFactor) : 1;
    public static float ScaleDamage(float original, float factor)
    {
        if (!float.IsFinite(original)) return original;
        var scaled = original * DamageFactor(factor);
        return float.IsFinite(scaled) ? scaled : original;
    }

    // Camera: factors on the game's own field of view and distance.
    public const float MinFovFactor = .5f, MaxFovFactor = 1.6f, MinDistanceFactor = .5f, MaxDistanceFactor = 4;
    public static bool PlausibleFov(float radians) => float.IsFinite(radians) && radians > .05f && radians < 3f;
    public static float ScaleFov(float radians, float factor) => Math.Clamp(radians * factor, .17f, 2.6f);

    // Game units are centimetres.
    public static string FormatPosition(Vector3 p) =>
        string.Create(CultureInfo.InvariantCulture, $"{p.X:0.0}, {p.Y:0.0}, {p.Z:0.0}");
}

// A named hunter position on one map (Plugin.Positions.cs).
public sealed record SavedPosition(string Name, float X, float Y, float Z);
