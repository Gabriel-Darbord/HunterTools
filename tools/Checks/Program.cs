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

if (failures > 0) { Console.WriteLine($"{failures} check(s) failed."); return 1; }
Console.WriteLine("PASS: flight directions, bounded turning, motor speeds and guards, teleport placement, freecam look, wheel speed and movement.");
return 0;
