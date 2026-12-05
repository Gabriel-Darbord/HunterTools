using System.Numerics;
using System.Text.Json;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Named saved positions, per map (SharpPluginLoader's Area.CurrentStage),
// kept in %APPDATA%\HunterTools\positions.json. Ctrl+K / Ctrl+L stay the quick
// slot; the list lives in the F9 menu. Teleporting uses the same MoveHunter as
// Ctrl+L.
public sealed partial class Plugin
{
    private const int MaxPositionsPerMap = 50;
    private static readonly string PositionsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HunterTools", "positions.json");
    private Dictionary<string, List<SavedPosition>> _positions = new();
    private volatile SavedPosition[] _mapPositions = [];
    private volatile int _stage = -1;
    private bool _positionsLoaded;

    private static int CurrentStageId()
    {
        try { return SingletonManager.GetSingleton("sMhArea") is null ? -1 : (int)Area.CurrentStage; }
        catch { return -1; }
    }

    private void LoadPositions()
    {
        _positionsLoaded = true;
        try
        {
            if (File.Exists(PositionsPath) &&
                JsonSerializer.Deserialize<Dictionary<string, List<SavedPosition>>>(File.ReadAllText(PositionsPath)) is { } loaded)
                _positions = loaded.ToDictionary(p => p.Key, p => p.Value.Where(ToolRules.ValidSavedPosition).Take(MaxPositionsPerMap).ToList());
        }
        catch (Exception error) { Log.Error($"[HunterTools] Saved positions not read: {error.Message}"); }
    }

    private void SavePositions()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionsPath)!);
            var temporary = PositionsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_positions, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, PositionsPath, true);
        }
        catch (Exception error) { Log.Error($"[HunterTools] Saved positions not written: {error.Message}"); }
    }

    // Game thread, every frame: keeps the current map's list ready for the menu.
    private void UpdatePositions()
    {
        if (!_positionsLoaded) LoadPositions();
        var stage = CurrentStageId();
        _stage = stage;
        _mapPositions = stage >= 0 && _positions.TryGetValue(stage.ToString(), out var list) ? list.ToArray() : [];
    }

    private void SavePositionNamed(Player player, string name)
    {
        var stage = CurrentStageId();
        if (stage < 0) { Say("No map: position not saved."); return; }
        var list = _positions.TryGetValue(stage.ToString(), out var found) ? found : _positions[stage.ToString()] = [];
        if (list.Count >= MaxPositionsPerMap) { Say($"This map already has {MaxPositionsPerMap} positions."); return; }
        var p = player.Position;
        name = ToolRules.PositionName(name, list.Count + 1);
        var saved = new SavedPosition(name, p.X, p.Y, p.Z);
        if (!ToolRules.ValidSavedPosition(saved)) { Say("Position unavailable."); return; }
        list.Add(saved);
        SavePositions();
        Say($"Saved \"{name}\".");
    }

    private void GoToPosition(Player player, int index)
    {
        var list = _mapPositions;
        if (index < 0 || index >= list.Length) return;
        var p = list[index];
        MoveHunter(player, new Vector3(p.X, p.Y, p.Z));
        Say($"Teleported to \"{p.Name}\".");
    }

    private void DeletePosition(int index)
    {
        var stage = _stage;
        if (stage < 0 || !_positions.TryGetValue(stage.ToString(), out var list) || index < 0 || index >= list.Count) return;
        var name = list[index].Name;
        list.RemoveAt(index);
        if (list.Count == 0) _positions.Remove(stage.ToString());
        SavePositions();
        Say($"Deleted \"{name}\".");
    }
}
