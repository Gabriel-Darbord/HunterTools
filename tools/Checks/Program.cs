using System.Numerics;
using HunterTools;

int failures = 0;
void Require(bool condition, string message) { if (!condition) { failures++; Console.WriteLine("FAIL: " + message); } }
bool Near(Vector3 a, Vector3 b, float tolerance = .01f) => Vector3.Distance(a, b) < tolerance;

// Movement directions (yaw 0 looks along +Z).
Require(Near(FlightRules.MoveDirection(0, true, false, false, false), Vector3.UnitZ), "Forward is not the camera direction");
Require(Near(FlightRules.MoveDirection(0, false, true, false, false), -Vector3.UnitZ), "Back is not opposite");
Require(FlightRules.MoveDirection(0, true, true, false, false) == Vector3.Zero, "Opposite keys moved");
Require(MathF.Abs(FlightRules.MoveDirection(0, true, false, false, true).Length() - 1) < .001f, "Diagonal is not normalized");
Require(FlightRules.MoveDirection(float.NaN, true, false, false, false) == Vector3.Zero, "Invalid yaw moved");
var right = FlightRules.MoveDirection(0, false, false, false, true);
Require(MathF.Abs(right.Z) < .001f && MathF.Abs(MathF.Abs(right.X) - 1) < .001f, "Strafe is not sideways");

// Turning is bounded and reaches the target.
var turned = FlightRules.Turn(Vector3.UnitX, Vector3.UnitZ, 1f / 60);
Require(Vector3.Dot(turned, Vector3.UnitX) > .99f * MathF.Cos(9.1f * MathF.PI / 180) && Vector3.Dot(turned, Vector3.UnitZ) > 0, "Turn step is not bounded toward the target");
var heading = Vector3.UnitX;
for (int i = 0; i < 60; i++) heading = FlightRules.Turn(heading, Vector3.UnitZ, 1f / 60);
Require(Near(heading, Vector3.UnitZ), "Turn did not reach the target within a second");
heading = Vector3.UnitX;
for (int i = 0; i < 60; i++) heading = FlightRules.Turn(heading, -Vector3.UnitZ, 1f / 60);
Require(Near(heading, -Vector3.UnitZ), "Turn the other way did not reach the target");

// Motor: speed, climb, boost, invalid input.
var motor = new FlightMotor();
Require(!motor.Step(Vector3.UnitZ, 0, .1f, false), "Inactive motor moved");
Require(motor.Begin(Vector3.Zero, Vector3.UnitZ), "Motor did not start");
Require(motor.Step(Vector3.UnitZ, 0, .1f, false) && Near(motor.Position, new Vector3(0, 0, 195)), "Cruise speed");
Require(motor.Step(Vector3.Zero, 1, .1f, false) && Near(motor.Position, new Vector3(0, 100, 195)), "Climb speed");
Require(motor.Step(Vector3.UnitZ, 0, .1f, true) && Near(motor.Position, new Vector3(0, 100, 780)), "Boost speed");
Require(motor.Step(Vector3.Zero, 0, .1f, false) && Near(motor.Position, new Vector3(0, 100, 780)), "Hovering drifted");
Require(!motor.Step(Vector3.UnitZ, 2, .1f, false) && !motor.Step(Vector3.UnitZ, 0, 1, false) && !motor.Step(Vector3.UnitZ, 0, float.NaN, false), "Invalid step accepted");
Require(!motor.Begin(new Vector3(float.NaN, 0, 0), Vector3.UnitZ) && !motor.Active, "Invalid start accepted");
Require(!motor.Begin(Vector3.Zero, Vector3.UnitY), "Vertical heading accepted");

// Teleport beside a monster: on the hunter's side, at distance, raised.
var beside = FlightRules.BesideTarget(new Vector3(0, 0, -5000), Vector3.Zero, Vector3.UnitX);
Require(Near(beside, new Vector3(0, 300, -1500)), "Teleport is not on the hunter's side");
beside = FlightRules.BesideTarget(Vector3.Zero, Vector3.Zero, Vector3.UnitX);
Require(Near(beside, new Vector3(1500, 300, 0)), "Hunter on top of the monster does not use its facing");

// Freecam.
Require(Near(FlightRules.LookDirection(0, 0), Vector3.UnitZ) && Near(FlightRules.LookDirection(MathF.PI / 2, 0), Vector3.UnitX), "Look direction yaw");
Require(FlightRules.LookDirection(0, .5f).Y > 0, "Positive pitch does not look up");
Require(FlightRules.LookAngles(new Vector3(1, 1, 0), out var lookYaw, out var lookPitch) &&
    MathF.Abs(lookYaw - MathF.PI / 2) < .001f && MathF.Abs(lookPitch - MathF.PI / 4) < .001f, "Look angles from a direction");
Require(!FlightRules.LookAngles(Vector3.Zero, out _, out _), "Zero direction accepted");
var screenRight = FlightRules.MoveDirection(0, false, false, false, true);
var (turnYaw, _) = FlightRules.Look(0, 0, 100, 0);
Require(Vector3.Dot(FlightRules.LookDirection(turnYaw, 0), screenRight) > 0, "Mouse right does not turn toward screen right");
Require(FlightRules.Look(0, 0, 0, 100).Pitch < 0, "Mouse down does not look down");
Require(FlightRules.Look(0, 1.4f, 0, -10000) == (0, 1.4f), "Mouse spike accepted");
Require(MathF.Abs(FlightRules.Look(0, 1.4f, 0, -1000).Pitch - FlightRules.MaxPitch) < .001f, "Pitch is not clamped");
Require(MathF.Abs(FlightRules.FreecamSpeed(1, 120) - 1.25f) < .001f && MathF.Abs(FlightRules.FreecamSpeed(1, -240) - .64f) < .001f &&
    FlightRules.FreecamSpeed(9, 1200) == 10 && FlightRules.FreecamSpeed(2, 0) == 2, "Freecam wheel speed");
var eye = FlightRules.FreecamStep(Vector3.Zero, 0, MathF.PI / 4, true, false, false, false, 0, 1, .1f);
Require(Near(eye, new Vector3(0, 150 * MathF.Sin(MathF.PI / 4), 150 * MathF.Cos(MathF.PI / 4)), .1f), "Freecam forward does not follow the view");
eye = FlightRules.FreecamStep(Vector3.Zero, 0, MathF.PI / 4, false, false, false, true, 0, 1, .1f);
Require(MathF.Abs(eye.Y) < .001f && Vector3.Dot(eye, screenRight) > 149, "Freecam strafe is not level to screen right");
Require(Near(FlightRules.FreecamStep(Vector3.Zero, 0, 0, false, false, false, false, 1, 2, .1f), new Vector3(0, 300, 0)), "Freecam climb/speed");
Require(FlightRules.FreecamStep(Vector3.Zero, 0, 0, true, false, false, false, 0, float.NaN, .1f) == Vector3.Zero, "Invalid freecam speed moved");

// Hitbox shapes decoded from MtGeometry bytes.
byte[] Geometry(params (int Offset, float Value)[] fields)
{
    var data = new byte[ToolRules.GeometryBytes];
    foreach (var (offset, value) in fields) BitConverter.TryWriteBytes(data.AsSpan(offset), value);
    return data;
}
Require(ToolRules.TryDecode(5, Geometry((0, 1), (4, 2), (8, 3), (0xC, 50)), out var sphere) && sphere!.Kind == ShapeKind.Sphere &&
    sphere.A == new Vector3(1, 2, 3) && sphere.Radius == 50, "Sphere decode");
Require(ToolRules.TryDecode(6, Geometry((0, 0), (0x10, 100), (0x20, 30)), out var capsule) && capsule!.Kind == ShapeKind.Capsule &&
    capsule.B == new Vector3(100, 0, 0) && capsule.Radius == 30 && Near(capsule.Center, new Vector3(50, 0, 0)), "Capsule decode (second point at +0x10, radius at +0x20)");
Require(ToolRules.TryDecode(7, Geometry((0, -1), (4, -1), (8, -1), (0x10, 1), (0x14, 1), (0x18, 1)), out var box) && box!.Kind == ShapeKind.Box, "Box decode");
Require(!ToolRules.TryDecode(7, Geometry((0, 1), (0x10, -1)), out _), "Inverted box accepted");
var obbBytes = Geometry((0, 1), (0x14, 1), (0x28, 1), (0x30, 7), (0x34, 8), (0x38, 9), (0x3C, 1), (0x40, 10), (0x44, 20), (0x48, 30));
Require(ToolRules.TryDecode(8, obbBytes, out var obb) && obb!.Kind == ShapeKind.Obb && obb.Center == new Vector3(7, 8, 9) &&
    obb.Raw!.Length == ToolRules.GeometryBytes, "Obb decode keeps the raw bytes and the translation row");
Require(!ToolRules.TryDecode(5, Geometry((0xC, 0)), out _) && !ToolRules.TryDecode(5, Geometry((0, float.NaN), (0xC, 5)), out _) &&
    !ToolRules.TryDecode(5, Geometry((0xC, 1e6f)), out _), "Bad sphere accepted");
Require(!ToolRules.TryDecode(2, Geometry((0xC, 5)), out _) && !ToolRules.TryDecode(5, new byte[8], out _), "Unsupported type or short data accepted");
Require(ToolRules.NearOwner(sphere!, new Vector3(0, 0, 9000)) && !ToolRules.NearOwner(sphere!, new Vector3(0, 0, 20000)), "Far filter");
var edges = ToolRules.BoxEdges(-Vector3.One, Vector3.One).ToArray();
Require(edges.Length == 12 && edges.All(e => MathF.Abs(Vector3.Distance(e.From, e.To) - 2) < .001f), "Box edges");

// Monster health, speed, stamina, position text.
Require(ToolRules.Halve(1000) == 500 && ToolRules.Halve(1.5f) == 1 && ToolRules.Halve(1) == 1 && float.IsNaN(ToolRules.Halve(float.NaN)), "Halve health");
Require(ToolRules.HealthAt(4000, 25) == 1000 && ToolRules.HealthAt(4000, 0) == 1 && ToolRules.HealthAt(4000, 150) == 4000 && float.IsNaN(ToolRules.HealthAt(0, 50)), "Health percentage");
Require(ToolRules.StepSpeed(1, -1) == .5f && ToolRules.StepSpeed(.5f, -1) == .25f && ToolRules.StepSpeed(.25f, -1) == .1f && ToolRules.StepSpeed(.1f, -1) == .1f, "Slower steps stop at x0.1");
Require(ToolRules.StepSpeed(1, 1) == 1.5f && ToolRules.StepSpeed(2, 1) == 3 && ToolRules.StepSpeed(3, 1) == 5 && ToolRules.StepSpeed(20, 1) == 50 && ToolRules.StepSpeed(50, 1) == 50, "Faster steps stop at x50");
Require(ToolRules.StepSpeed(.5f, 1) == 1 && ToolRules.StepSpeed(2, -1) == 1.5f && ToolRules.StepSpeed(7, 1) == 10 && ToolRules.StepSpeed(7, -1) == 5 && ToolRules.StepSpeed(float.NaN, 1) == 1.5f, "Steps back through normal; off-ladder goes to the next rung");
Require(ToolRules.SpeedFactor(1.01f) == 1 && ToolRules.SpeedFactor(500) == 50 && ToolRules.SpeedFactor(0) == .1f && ToolRules.SpeedFactor(float.NaN) == 1 && ToolRules.SpeedFactor(7) == 7, "Speed sliders");
Require(ToolRules.ScaleBlend(10, 2) == 5 && ToolRules.ScaleBlend(10, .5f) == 20 && ToolRules.ScaleBlend(0, 2) == 0 && ToolRules.ScaleBlend(10, 0) == 10 && ToolRules.ScaleBlend(-1, 2) == -1, "Blend frames");
Require(ToolRules.PlausibleClip(3, 6) && ToolRules.PlausibleClip(0, 0) && !ToolRules.PlausibleClip(7, 6) && !ToolRules.PlausibleClip(-1, 6) && !ToolRules.PlausibleClip(0, 500), "Bowgun clip");
Require(ToolRules.NoKnockback(7) == 39 && ToolRules.NoKnockback(0) == 39 && ToolRules.NoKnockback(5) == 39 && ToolRules.NoKnockback(1) == 1 &&
    ToolRules.NoKnockback(48) == 48 && ToolRules.NoKnockback(39) == 39 && ToolRules.NoKnockback(18) == 39, "No knockback");
{
            var (parsed, problems) = ScenarioText.Parse("# comment\n+0.00 place 1.5 -2.0 300.0 90\n+1.25 target Pink Rathian\n+x bad\n\n+0.50 inflict Sleep\n");
            var again = ScenarioText.Parse(ScenarioText.Format(parsed)).Steps;
            Require(parsed.Count == 3 && problems.Count == 1 && parsed[1] == new ScenarioText.Step(1.25f, "target Pink Rathian") && again.SequenceEqual(parsed)
                && ScenarioText.TryPlace("1.5 -2.0 300.0 90", out var place, out var yaw) && place == new System.Numerics.Vector3(1.5f, -2, 300) && yaw == 90
                && ScenarioText.Place(new(1.5f, -2, 300), 90) == "place 1.5 -2.0 300.0 90" && ScenarioText.Verb("target Pink Rathian") == "target"
                && ToolRules.AngleDifference(170, -170) == -20 && ToolRules.AngleDifference(10, 350) == 20, "Scenario text");
        }
        Require(ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_LOW") && ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_DOWN_LONG") && ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_FLY") && !ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_FLASH_FLY_G") && !ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_PARALYSE") && !ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_TRAP_FALL") && !ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_CLAW_GRAB_INITIATE") && !ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_RIDE_DOWN") && !ToolRules.MonsterReactionCancelled("ACTION::DAMAGE_AIR_IVY") && !ToolRules.MonsterReactionCancelled("Common::DAMAGE_LOW") && !ToolRules.MonsterReactionCancelled(null), "Monster no knockback reactions");
        Require(!ToolRules.SkipsFireSpeed("WP_12::AIM_WALK") && ToolRules.SkipsFireSpeed("WP_12::SHOOT_SIT_AIM") && !ToolRules.SkipsFireSpeed("WP_12::AIM_IDLE") && !ToolRules.SkipsFireSpeed(null) && ToolRules.MaxFireSpeed == 50 && ToolRules.SafeFireSpeed == 20, "Fire speed spares Wyvernsnipe only, up to x50");
        Require(ToolRules.HoldForGatling(1, .4, false) && !ToolRules.HoldForGatling(1, .2, false) && !ToolRules.HoldForGatling(1, 2, true)
    && !ToolRules.HoldForGatling(2, 2, false) && !ToolRules.HoldForGatling(0, 2, false), "HoldForGatling");
Require(ToolRules.SnipeHold("WP_12::SHOOT_SIT_AIM") && ToolRules.SnipeHold("WP_12::IDLE_TO_SIT_AIM") && ToolRules.SnipeHold("WP_12::SHOOT_SIT_AIM_END") && !ToolRules.SnipeHold("WP_12::SIT_AIM_IDLE") && !ToolRules.SnipeHold("WP_12::AIM_IDLE") && !ToolRules.SnipeHold(null), "SnipeHold");
Require(ToolRules.StandsUpFromSnipe("WP_12::SHOOT_SIT_AIM_END", "WP_12::IDLE") && ToolRules.StandsUpFromSnipe("WP_12::SIT_AIM_IDLE", "WP_12::SIT_AIM_TO_IDLE") && ToolRules.StandsUpFromSnipe("WP_12::SHOOT_SIT_AIM", "WP_12::SIT_AIM_TO_IDLE")
    && !ToolRules.StandsUpFromSnipe("WP_12::SIT_AIM_IDLE", "WP_12::IDLE") && !ToolRules.StandsUpFromSnipe("WP_12::AIM_IDLE", "WP_12::IDLE") && !ToolRules.StandsUpFromSnipe(null, "WP_12::IDLE")
    && ToolRules.StandsUpFromSnipe("WP_12::SHOOT_SIT_AIM", "WP_12::SHOOT_SIT_AIM_END") && ToolRules.StandsUpFromSnipe("WP_12::SHOOT_SIT_AIM_QUICK", "WP_12::SHOOT_SIT_AIM_END")
    && !ToolRules.StandsUpFromSnipe("WP_12::SHOOT_SIT_AIM_END", "WP_12::SHOOT_SIT_AIM_END") && !ToolRules.StandsUpFromSnipe("WP_12::SIT_AIM_IDLE", "WP_12::SHOOT_SIT_AIM"), "StandsUpFromSnipe");
Require(ToolRules.Sniping("WP_12::SHOOT_SIT_AIM") && ToolRules.Sniping("WP_12::SIT_AIM_IDLE") && ToolRules.Sniping("WP_12::SHOOT_SIT_AIM_QUICK") && !ToolRules.Sniping("WP_12::SHOOT_MIDDLE") && !ToolRules.Sniping("WP_12::AIM_IDLE") && !ToolRules.Sniping(null), "Auto fire holds the press through Wyvernsnipe");
        Require(ToolRules.TuneCandidates(1).SequenceEqual(ToolRules.TuneSpeeds) && ToolRules.TuneCandidates(2).SequenceEqual(new[] { 1f, 1.5f, 2, 2.5f, 3, 4, 5, 6, 7.5f, 10, 12.5f, 15, 20, 25 })
            && ToolRules.TuneCandidates(50).SequenceEqual(new[] { 1f }) && ToolRules.TuneCandidates(float.NaN).SequenceEqual(ToolRules.TuneSpeeds)
            && ToolRules.TuneCandidates(0.5f).All(f => f <= ToolRules.MaxFireSpeed), "Fire speed finder: speeds tried for each hunter speed");
        Require(ToolRules.BestTune(new[] { 5f, 10, 20, 29.5f, 30, 18 }) == 3 && ToolRules.BestTune(new[] { 5f, 29, 30 }) == 2 && ToolRules.BestTune(new[] { 0f, 0 }) is null && ToolRules.BestTune(Array.Empty<float>()) is null
            && ToolRules.TuneStops(new[] { 10f, 30, 20, 15 }) && !ToolRules.TuneStops(new[] { 10f, 30, 20, 25 }) && !ToolRules.TuneStops(new[] { 0f, 0, 0 }), "Fire speed finder: picks the lowest near-best speed, stops after two drops");
Require(ToolRules.CancelsReaction("Common::DAMAGE_SMASH_SUPER") && ToolRules.CancelsReaction("Common::DAMAGE_S_FRONT") && ToolRules.CancelsReaction("Common::DAMAGE_WIND_HIGH") && ToolRules.CancelsReaction("Common::DOWN_FACEUP_IDLE") && !ToolRules.CancelsReaction("Common::DAMAGE_CATCH") && !ToolRules.CancelsReaction("Common::DAMAGE_PARALYSE_S") && !ToolRules.CancelsReaction("Common::DAMAGE_S_IN_PARALYSE") && !ToolRules.CancelsReaction("Common::DAMAGE_STUN") && !ToolRules.CancelsReaction("WP_12::DAMAGE_GUARD_S") && !ToolRules.CancelsReaction("Common::IDLE") && !ToolRules.CancelsReaction(null), "No knockback reactions");
Require(ToolRules.CancelsAffliction("Common::DAMAGE_PARALYSE_S") && ToolRules.CancelsAffliction("Common::DAMAGE_S_IN_PARALYSE") && ToolRules.CancelsAffliction("Common::LAND_AIR_PARALYSE_L") && ToolRules.CancelsAffliction("Common::DAMAGE_SLEEP_DOWN") && ToolRules.CancelsAffliction("Common::DAMAGE_STUN") && ToolRules.CancelsAffliction("Common::DAMAGE_FLASH_STUN") && ToolRules.CancelsAffliction("Common::DOWN_FACEUP_TO_STUN") && ToolRules.CancelsAffliction("Common::WORM_TO_SLEEP") && !ToolRules.CancelsAffliction("Common::DAMAGE_CATCH") && !ToolRules.CancelsAffliction("Common::DAMAGE_S_FRONT") && !ToolRules.CancelsAffliction("Common::IDLE") && !ToolRules.CancelsAffliction("WP_12::DAMAGE_GUARD_S") && !ToolRules.CancelsAffliction(null), "No afflictions reactions");
Require(ToolRules.ValidHealthNumbers(500, 100000) && ToolRules.ValidHealthNumbers(1, 1) && !ToolRules.ValidHealthNumbers(0, 100) && !ToolRules.ValidHealthNumbers(200, 100) && !ToolRules.ValidHealthNumbers(5, 2e7f) && !ToolRules.ValidHealthNumbers(float.NaN, 100), "Health numbers");
Require(ToolRules.LowestRecoil(5, new byte[] { 5, 0, 11, 31 }) == 0 && ToolRules.LowestRecoil(31, new byte[] { 31, 29, 0 }) == 29 && ToolRules.LowestRecoil(10, new byte[] { 10, 0 }) == 10 && ToolRules.LowestRecoil(26, new byte[] { 26, 18, 0 }) == 18 && ToolRules.LowestRecoil(0, new byte[] { 0, 5 }) == 0 && ToolRules.FastestReload(5, new byte[] { 5, 1, 17 }) == 17 && ToolRules.FastestReload(5, new byte[] { 5, 1, 14, 14 }) == 14 && ToolRules.FastestReload(17, new byte[] { 17, 5 }) == 17 && ToolRules.FastestReload(99, new byte[] { 17 }) == 99, "Ammo table recoil and reload");
Require(ToolRules.KeepsNormalSpeed("SLINGER_MUSHI_AMI_MODE_LOOP") && !ToolRules.KeepsNormalSpeed("WALK") && !ToolRules.KeepsNormalSpeed(null), "Net at normal speed");
var shotBase = new ToolRules.BowgunShot(3, 5, 2, 0, float.NaN, float.NaN);
Require(ToolRules.ShotFired(shotBase, shotBase with { Loaded = 4 }) && !ToolRules.ShotFired(shotBase, shotBase with { Loaded = 6 }) &&
    !ToolRules.ShotFired(shotBase, shotBase with { Ammo = 4, Loaded = 1 }) && ToolRules.ShotFired(shotBase, shotBase with { Mines = 1 }) &&
    !ToolRules.ShotFired(ToolRules.BowgunShot.None, shotBase) &&
    ToolRules.ShotFired(shotBase with { Kind = 2, Snipe = 0 }, shotBase with { Kind = 2, Snipe = 3 }) &&
    !ToolRules.ShotFired(shotBase with { Kind = 2, Snipe = 80 }, shotBase with { Kind = 2, Snipe = 0 }) &&
    !ToolRules.ShotFired(shotBase with { Kind = 2, Snipe = 3 }, shotBase with { Kind = 2, Snipe = 4 }) &&
    ToolRules.HeartFiring(shotBase with { Kind = 1, Heart = 50 }, shotBase with { Kind = 1, Heart = 49 }) &&
    !ToolRules.HeartFiring(shotBase with { Kind = 1, Heart = 49 }, shotBase with { Kind = 1, Heart = 50 }), "Auto fire shots");
Require(ToolRules.PressTimeout(1) == 200 && ToolRules.PressTimeout(20) == 10 && ToolRules.PressTimeout(1000) == 1 && ToolRules.PressTimeout(float.NaN) == 200, "Auto fire timeout");
Require(ToolRules.FireSpeed(1.01f) == 1 && ToolRules.FireSpeed(.5f) == 1 && ToolRules.FireSpeed(80) == 50 && ToolRules.FireSpeed(float.NaN) == 1 && ToolRules.FireSpeed(3) == 3, "Fire speed");
Require(ToolRules.FlightSpeed(100) == 20 && ToolRules.FlightSpeed(0) == .25f && ToolRules.FlightSpeed(float.NaN) == 1 && ToolRules.FlightSpeed(4) == 4, "Flight speed");
Require(ToolRules.PlausibleSpeed(1) && !ToolRules.PlausibleSpeed(0) && !ToolRules.PlausibleSpeed(float.NaN) && !ToolRules.PlausibleSpeed(50), "Speed sanity");
Require(ToolRules.PlausibleVital(150) && !ToolRules.PlausibleVital(0) && !ToolRules.PlausibleVital(1e9f) && !ToolRules.PlausibleVital(float.NaN), "Vital sanity");
Require(ToolRules.FormatPosition(new Vector3(1234.56f, -7, 0.04f)) == "1234.6, -7.0, 0.0", "Position text");

// Status window opacity and saved settings.
bool Tenth(float value, float expected) => MathF.Abs(value - expected) < .0001f;
Require(Tenth(ToolRules.StepOpacity(.75f, 1, 0), .8f) && Tenth(ToolRules.StepOpacity(.75f, -1, 0), .7f) && Tenth(ToolRules.StepOpacity(.8f, 1, 0), .9f) &&
    ToolRules.StepOpacity(1, 1, 0) == 1 && Tenth(ToolRules.StepOpacity(.1f, -1, 0), 0) && ToolRules.StepOpacity(0, -1, 0) == 0, "Background opacity steps");
Require(ToolRules.StepOpacity(.3f, -1, ToolRules.MinContent) == ToolRules.MinContent && Tenth(ToolRules.StepOpacity(float.NaN, -1, 0), .9f), "Text opacity floor and bad value");
var bad = ToolRules.Sanitize(new WindowSettings { Background = 5, Content = 0, X = float.NaN, Y = 50 });
Require(bad.Background == 1 && bad.Content == ToolRules.MinContent && bad.X == 16 && bad.Y == 16, "Settings sanitized");
var kept = ToolRules.Sanitize(new WindowSettings { Background = .4f, Content = .8f, X = 300, Y = 200 });
Require(kept.Background == .4f && kept.Content == .8f && kept.X == 300 && kept.Y == 200, "Good settings kept");

Require(ToolRules.Smooth(0, 16) == 16 && Math.Abs(ToolRules.Smooth(16, 26) - 17) < 1e-9 && ToolRules.Smooth(16, double.NaN) == 16 && ToolRules.Smooth(16, -1) == 16, "Frame-time smoothing");

if (failures > 0) { Console.WriteLine($"{failures} check(s) failed."); return 1; }
Require(ToolRules.RepairAnsiUtf8("Vaal Hazak Fl\u00C3\u00A9au", 1252) == "Vaal Hazak Fl\u00E9au", "Accented name repaired");
Require(ToolRules.RepairAnsiUtf8("Rathalos", 1252) == "Rathalos" && ToolRules.RepairAnsiUtf8("Fl\u00E9au", 1252) == "Fl\u00E9au", "Plain and already-correct names kept");
Require(ToolRules.RepairAnsiUtf8("\u00C5\u201C", 1252) == "\u0153" && ToolRules.RepairAnsiUtf8("\u00C3\u008F", 1252) == "\u00CF", "1252 high bytes and pass-through bytes");
Require(ToolRules.RepairAnsiUtf8("\u0422\u0435", 1251) is not null, "Other code pages do not throw");
Require(ToolRules.PositionName("  ", 3) == "Position 3" && ToolRules.PositionName("Camp\tB", 1) == "CampB" && ToolRules.PositionName(new string('x', 60), 1).Length == 40, "Position names");
Require(ToolRules.ValidSavedPosition(new SavedPosition("A", 1, 2, 3)) && !ToolRules.ValidSavedPosition(new SavedPosition("A", float.NaN, 0, 0)) && !ToolRules.ValidSavedPosition(new SavedPosition("", 0, 0, 0)), "Saved position validation");
Require(ToolRules.PlausibleToolTime(0, 180) && ToolRules.PlausibleToolTime(90, 180) && !ToolRules.PlausibleToolTime(200, 180) && !ToolRules.PlausibleToolTime(0, 0) && !ToolRules.PlausibleToolTime(float.NaN, 180), "Mantle time plausibility");
Require(ToolRules.PlausibleFov(1.2f) && !ToolRules.PlausibleFov(0) && MathF.Abs(ToolRules.ScaleFov(1.2f, 1.5f) - 1.8f) < 1e-4f && ToolRules.ScaleFov(2f, 1.6f) == 2.6f, "Camera field of view");
Require(ToolRules.DamageFactor(float.NaN) == 1 && ToolRules.DamageFactor(-2) == 0 && ToolRules.DamageFactor(500) == 100 && ToolRules.DamageFactor(100) == 100 && ToolRules.ScaleDamage(40, 2) == 80 && ToolRules.ScaleDamage(40, 0) == 0 && float.IsNaN(ToolRules.ScaleDamage(float.NaN, 2)) && ToolRules.ScaleDamage(3e38f, 10) == 3e38f, "Damage factors");

// Controller menu rules (PadRules.cs).
var idle = new PadRules.Pad(0, 0, 0, 0, 0);
var both = PadRules.Merge([new PadRules.Pad(PadRules.A, 10, 200, 1000, 0), new PadRules.Pad(PadRules.B, 90, 0, 0, -30000)]);
Require(both.Buttons == (PadRules.A | PadRules.B) && both.LeftTrigger == 90 && both.RightTrigger == 200 && both.LY == -30000 && both.LX == 0, "Controllers merged");
Require(PadRules.Merge([idle, idle]) == idle, "Idle controllers merge to idle");
Require(PadRules.Held(new PadRules.Pad(0, 0, 0, 0, 20000), 0) == PadRules.StickUp, "Stick up past the threshold");
Require(PadRules.Held(new PadRules.Pad(0, 0, 0, 0, 14000), 0) == 0 && PadRules.Held(new PadRules.Pad(0, 0, 0, 0, 14000), PadRules.StickUp) == PadRules.StickUp, "Stick hysteresis");
Require(PadRules.Held(new PadRules.Pad(0, 0, 0, -20000, 0), 0) == PadRules.StickLeft && PadRules.Held(new PadRules.Pad(0, 0, 0, 0, -32768), 0) == PadRules.StickDown, "Stick left and full down");
Require(PadRules.Held(new PadRules.Pad(0, 31, 30, 0, 0), 0) == PadRules.LT, "Trigger threshold");
Require(PadRules.Held(new PadRules.Pad(0x0C00 | PadRules.A, 0, 0, 0, 0), 0) == PadRules.A, "Unused XInput bits ignored");
Require(PadRules.Pressed(PadRules.L3 | PadRules.R3, PadRules.L3, PadRules.L3 | PadRules.R3) && !PadRules.Pressed(PadRules.L3 | PadRules.R3, PadRules.L3 | PadRules.R3, PadRules.L3 | PadRules.R3) && !PadRules.Pressed(PadRules.L3, 0, PadRules.L3 | PadRules.R3), "L3+R3 chord edge");
Require(PadRules.ChordAction(false, false) == PadRules.Chord.Open && PadRules.ChordAction(true, false) == PadRules.Chord.TakePad && PadRules.ChordAction(true, true) == PadRules.Chord.Close, "Chord actions");
Require(PadRules.BackCloses(false, false) && !PadRules.BackCloses(true, false) && !PadRules.BackCloses(false, true), "B closes only with nothing to back out of");
Require(PadRules.GameButtons(PadRules.A | PadRules.B, true, 0) == 0 && PadRules.GameButtons(PadRules.A | PadRules.B, false, PadRules.B) == PadRules.A, "Game buttons blocked and latched");
Require(PadRules.Unlatch(PadRules.B | PadRules.LT, PadRules.LT) == PadRules.LT, "Released buttons unlatched");
if (failures > 0) { Console.WriteLine($"{failures} check(s) failed."); return 1; }
Console.WriteLine("PASS: flight directions, bounded turning, motor speeds and guards, teleport placement, freecam look, wheel speed and movement, hitbox decoding, health, speed, stamina and position rules, window opacity and settings, accented monster names, saved positions, mantle times, camera field of view, damage factors, controller menu rules.");
return 0;
