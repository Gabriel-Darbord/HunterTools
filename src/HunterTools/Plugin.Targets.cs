using System.Diagnostics;
using System.Numerics;
using SharpPluginLoader.Core;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.MtTypes;

namespace HunterTools;

// Target selection and facing (0.18.2).
//
// Game target: the large monster the game itself targets, shown at the top
// right of the HUD and followed by the target camera; pinning a monster on the
// map and switching focus both change it (watched in the running game on
// 2026-12-11). It is +0x148 of a game singleton (HunterPie legacy, MIT, reads the
// same field: MONSTER_TARGETED_OFFSET + 0x148). The singleton's address is not
// written down: it is taken from one of the 215 instructions that load it,
// mov rcx,[rip+disp32] at MonsterHunterWorld.exe+0x249F4F (game build 421810),
// whose bytes are checked first; a mismatch disables the button. The monster
// read there is used only if it is one of SharpPluginLoader's living monsters.
//
// Facing: yaw only, as flight does (Model.Rotation, quaternion about the up axis).
public sealed partial class Plugin
{
    private const int GameTargetRva = 0x249F4F, GameTargetField = 0x148;
    private const string GameTargetBytes = "488B0D2A99DC04";
    private nint? _gameTargetSlot;

    private nint GameTargetSlot()
    {
        if (_gameTargetSlot is { } known) return known;
        nint slot = 0;
        try
        {
            var image = Process.GetCurrentProcess().MainModule!.BaseAddress;
            var at = image + GameTargetRva;
            var expected = Convert.FromHexString(GameTargetBytes);
            var actual = new byte[expected.Length];
            if (TryReadBytes(at, actual) && actual.AsSpan().SequenceEqual(expected))
                slot = at + 7 + BitConverter.ToInt32(actual, 3);
            else Log.Info("[HunterTools] Game target unavailable: instruction bytes differ (other game version).");
        }
        catch (Exception error) { Log.Error($"[HunterTools] Game target: {error.Message}"); }
        _gameTargetSlot = slot;
        return slot;
    }

    private Monster? GameTarget(Player player)
    {
        var slot = GameTargetSlot();
        if (slot == 0 || !TryReadPointer(slot, out var singleton) || !TryReadPointer(singleton + GameTargetField, out var monster)) return null;
        return Monsters(player).FirstOrDefault(m => m.Instance == monster);
    }

    private void SelectGameTarget(Player player)
    {
        if (GameTargetSlot() == 0) { Say("Game target unavailable (other game version)."); return; }
        if (GameTarget(player) is not { } monster) { Say("The game targets no monster (pin one on the map or focus one)."); return; }
        _target = monster.Instance;
        Say($"Target: {MonsterName(monster)} (game target).");
        RecTarget(monster);
    }

    private void SelectNearest(Player player)
    {
        var monsters = Monsters(player);
        if (monsters.Length == 0) { _target = 0; Say("No monster here."); return; }
        _target = monsters[0].Instance;
        Say($"Target: {MonsterName(monsters[0])} (nearest).");
        RecTarget(monsters[0]);
    }

    private void PreviousTarget(Player player)
    {
        var monsters = Monsters(player);
        if (monsters.Length == 0) { _target = 0; Say("No monster here."); return; }
        var at = Array.FindIndex(monsters, m => m.Instance == _target);
        var previous = monsters[at <= 0 ? monsters.Length - 1 : at - 1];   // wraps; none selected starts at the farthest
        _target = previous.Instance;
        Say($"Target: {MonsterName(previous)}.");
        RecTarget(previous);
    }

    private static MtQuaternion Facing(Vector3 from, Vector3 to)
    {
        var yaw = MathF.Atan2(to.X - from.X, to.Z - from.Z);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        return new MtQuaternion(q.X, q.Y, q.Z, q.W);
    }

    private void TurnHunterToTarget(Player player)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster here."); return; }
        if (_flight.Active) { Say("Not while flying."); return; }
        player.Rotation = Facing(player.Position, monster.Position);
        Say($"You face {MonsterName(monster)}.");
        RecTarget(monster);
        Rec("turn me");
    }

    private void TurnTargetToHunter(Player player)
    {
        if (TargetMonster(player) is not { } monster) { Say("No monster here."); return; }
        monster.Rotation = Facing(monster.Position, player.Position);
        Say($"{MonsterName(monster)} faces you.");
        RecTarget(monster);
        Rec("turn monster");
    }
}
