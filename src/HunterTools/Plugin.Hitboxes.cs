using System.Numerics;
using System.Runtime.InteropServices;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.MtTypes;
using SharpPluginLoader.Core.Rendering;

namespace HunterTools;

// Hitbox display: the active nodes of each entity's object-collision
// component (SharpPluginLoader's Entity.CollisionComponent, +0x6A8; the
// component a weapon registers its attack .col files on). Every pointer is
// read with ReadProcessMemory on the game thread (OnUpdate), so a node freed
// mid-walk is skipped instead of crashing, and the shapes found are drawn in
// OnRender with SharpPluginLoader's primitives.
// Layouts, all from the SharpPluginLoader 2.0.0 source:
//   component +0x150 MtArray<Node> (length +0x8, data +0x18)
//   node +0x50 MtArray<Geometry>, +0xB1 IsActive
//   geometry +0x18 MtGeometry: type +0x8, shape data +0x10
// Not yet seen in game: whether these shapes are in world space. Shapes more
// than 100 m from their owner are counted as "far" and not drawn, so the
// status line shows it if they are not.
public sealed partial class Plugin
{
    private const int MaxNodes = 128, MaxGeometries = 32, MaxPrimitives = 256;
    private static readonly Vector4 MonsterColor = new(1, .15f, .1f, .35f), HunterColor = new(.2f, .5f, 1, .35f);

    private bool _hitboxes;
    private volatile (Shape Shape, bool Hunter)[] _shapes = [];
    private string _hitboxStats = "";

    private void ToggleHitboxes()
    {
        _hitboxes = !_hitboxes;
        if (!_hitboxes) { _shapes = []; _hitboxStats = ""; }
        Say(_hitboxes ? "Hitboxes on: active collision shapes, monsters red, hunter blue." : "Hitboxes off.");
    }

    private void CollectHitboxes(Player? player)
    {
        if (!_hitboxes) return;
        var shapes = new List<(Shape, bool)>();
        int active = 0, far = 0, other = 0;
        foreach (var monster in Monster.GetAllMonsters())
            if (monster.Instance != 0) Collect(monster.Instance, monster.Position, false, shapes, ref active, ref far, ref other);
        if (player is not null) Collect(player.Instance, player.Position, true, shapes, ref active, ref far, ref other);
        _shapes = shapes.ToArray();
        _hitboxStats = $"{shapes.Count} shapes in {active} active nodes" +
            (far > 0 ? $", {far} far (not drawn)" : "") + (other > 0 ? $", {other} other types" : "");
    }

    private static void Collect(nint entity, Vector3 owner, bool hunter, List<(Shape, bool)> shapes, ref int active, ref int far, ref int other)
    {
        if (!TryReadPointer(entity + 0x6A8, out var component) || !TryReadArray(component + 0x150, MaxNodes, out var nodes)) return;
        Span<byte> flag = stackalloc byte[1], type = stackalloc byte[4];
        var data = new byte[ToolRules.GeometryBytes];
        foreach (var node in nodes)
        {
            if (!TryReadBytes(node + 0xB1, flag) || flag[0] == 0 || !TryReadArray(node + 0x50, MaxGeometries, out var geometries)) continue;
            active++;
            foreach (var geometry in geometries)
            {
                if (!TryReadPointer(geometry + 0x18, out var geom) || !TryReadBytes(geom + 0x8, type) || !TryReadBytes(geom + 0x10, data)) continue;
                if (!ToolRules.TryDecode(BitConverter.ToInt32(type), data, out var shape)) { other++; continue; }
                if (ToolRules.NearOwner(shape, owner)) shapes.Add((shape, hunter)); else far++;
            }
        }
    }

    // MtArray: length (uint) at +0x8, pointer to the element pointers at +0x18.
    private static bool TryReadArray(nint array, int max, out nint[] items)
    {
        items = [];
        Span<byte> length = stackalloc byte[4];
        if (!TryReadBytes(array + 0x8, length)) return false;
        var count = BitConverter.ToUInt32(length);
        if (count == 0) return true;
        if (count > max || !TryReadPointer(array + 0x18, out var data)) return false;
        var bytes = new byte[count * 8];
        if (!TryReadBytes(data, bytes)) return false;
        items = MemoryMarshal.Cast<byte, nint>(bytes).ToArray().Where(p => p != 0).ToArray();
        return true;
    }

    // SharpPluginLoader draws the primitives queued here right after OnRender
    // returns, then empties the queue; its buffers hold 2048 of each kind for
    // all plugins together, so this plugin queues at most 256 per frame.
    public void OnRender()
    {
        var shapes = _shapes;
        int used = 0;
        foreach (var (shape, hunter) in shapes)
        {
            var color = hunter ? HunterColor : MonsterColor;
            switch (shape.Kind)
            {
                case ShapeKind.Sphere: Primitives.RenderSphere(shape.A, shape.Radius, color); used++; break;
                case ShapeKind.Capsule: Primitives.RenderCapsule(new MtCapsule { Point1 = shape.A, Point2 = shape.B, Radius = shape.Radius }, color); used++; break;
                case ShapeKind.Obb: Primitives.RenderObb(MemoryMarshal.Read<MtObb>(shape.Raw), color); used++; break;
                case ShapeKind.Box:
                    if (used + 12 > MaxPrimitives) return;
                    foreach (var (from, to) in ToolRules.BoxEdges(shape.A, shape.B)) Primitives.RenderLine(from, to, color);
                    used += 12; break;
            }
            if (used >= MaxPrimitives) return;
        }
    }
}
