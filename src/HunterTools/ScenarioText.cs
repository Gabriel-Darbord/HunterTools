using System.Globalization;
using System.Numerics;

namespace HunterTools;

// Scenario text: one step per line, "+<seconds> <verb> <arguments>", numbers
// with a dot whatever the system language. Lines starting with # are comments.
public static class ScenarioText
{
    public readonly record struct Step(float Delay, string Line);

    public static string Verb(string line) { var at = line.IndexOf(' '); return at < 0 ? line : line[..at]; }

    public static string Place(Vector3 position, float yaw) =>
        string.Create(CultureInfo.InvariantCulture, $"place {position.X:0.0} {position.Y:0.0} {position.Z:0.0} {yaw:0}");

    public static bool TryNumber(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    public static bool TryPlace(string arguments, out Vector3 position, out float yaw)
    {
        position = default; yaw = 0;
        var parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || !TryNumber(parts[0], out var x) || !TryNumber(parts[1], out var y) || !TryNumber(parts[2], out var z) || !TryNumber(parts[3], out yaw)) return false;
        position = new(x, y, z);
        return true;
    }

    public static string Format(IEnumerable<Step> steps) =>
        string.Concat(steps.Select(s => string.Create(CultureInfo.InvariantCulture, $"+{s.Delay:0.00} {s.Line}\n")));

    public static (List<Step> Steps, List<string> Problems) Parse(string text)
    {
        var steps = new List<Step>();
        var problems = new List<string>();
        int number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            float delay = 0;
            if (line.StartsWith('+'))
            {
                var at = line.IndexOf(' ');
                if (at < 0 || !TryNumber(line[1..at], out delay) || delay < 0 || delay > 3600) { problems.Add($"line {number}: bad wait \"{line}\""); continue; }
                line = line[(at + 1)..].Trim();
            }
            if (line.Length == 0) { problems.Add($"line {number}: no step"); continue; }
            steps.Add(new(delay, line));
        }
        return (steps, problems);
    }
}
