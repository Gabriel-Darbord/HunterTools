using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SharpPluginLoader.Core.Entities;
using SharpPluginLoader.Core.MtTypes;
using SharpPluginLoader.Core.Rendering;

namespace HunterTools;

// Hitbox display: the active nodes of each entity's object-collision
// component (SharpPluginLoader's Entity.CollisionComponent, +0x6A8; the
// component a weapon registers its attack .col files on). Memory is read with
// ReadProcessMemory on the game thread (OnUpdate), so a node freed mid-walk is
// skipped instead of crashing, and the shapes are drawn in OnRender with
// SharpPluginLoader's primitives.
// Layouts, all from the SharpPluginLoader 2.0.0 source:
//   component +0x150 MtArray<Node> (length +0x8, data +0x18)
//   node +0x50 MtArray<Geometry>, +0xB1 IsActive
//   geometry +0x18 MtGeometry: type +0x8, shape data +0x20 (0.17.0: read in the
//   running game on 2026-12-11, capsule ends +0x20/+0x30 and radius +0x40, sphere
//   centre +0x20 and radius +0x2C; until then +0x10 was read, which gave no
//   shape at all: the user saw nothing, even for the hunter)
// Game test 2026-12-05 (Seliana): a sphere was drawn at the hunter's feet, so
// the shapes are in world space. The hunter's own shapes are now off by
// default (F9 menu). Each node and each geometry costs one read, the whole
// scan is capped at MaxReads per frame, and its time is measured.
public sealed partial class Plugin
{
    private const int MaxNodes = 128, MaxGeometries = 32, MaxPrimitives = 256, MaxReads = 600;
    private const int NodeBytes = 0xB8, GeometryHeaderBytes = 0x20, ShapeBytes = ShapeData + ToolRules.GeometryBytes, ShapeData = 0x20;
    private static readonly Vector4 MonsterColor = new(1, .15f, .1f, .35f), HunterColor = new(.2f, .5f, 1, .35f);

    private bool _hitboxes, _hunterHitboxes;
    private volatile (Shape Shape, bool Hunter)[] _shapes = [];
    private string _hitboxStats = "";
    private double _scanMs;

    private sealed class ScanBudget { public int Reads; public bool Spent => Reads >= MaxReads; }

    private void ToggleHitboxes()
    {
        _hitboxes = !_hitboxes;
        if (!_hitboxes) { _shapes = []; _hitboxStats = ""; _scanMs = 0; }
        Say(_hitboxes ? "Hitboxes on: active collision shapes of monsters (red)." : "Hitboxes off.");
    }

    private void ToggleHunterHitboxes()
    {
        _hunterHitboxes = !_hunterHitboxes;
        Say(_hunterHitboxes ? "Hunter hitboxes shown (blue)." : "Hunter hitboxes hidden.");
    }

    private void CollectHitboxes(Player? player)
    {
        if (!_hitboxes) return;
        var watch = Stopwatch.StartNew();
        var shapes = new List<(Shape, bool)>();
        var budget = new ScanBudget();
        int active = 0, far = 0, other = 0;
        // The hunter first: monsters can spend the whole read budget.
        if (_hunterHitboxes && player is not null) Collect(player.Instance, player.Position, true, shapes, budget, ref active, ref far, ref other);
        foreach (var monster in Monster.GetAllMonsters())
            if (monster.Instance != 0) Collect(monster.Instance, monster.Position, false, shapes, budget, ref active, ref far, ref other);
        _shapes = shapes.ToArray();
        _scanMs = watch.Elapsed.TotalMilliseconds;
        _hitboxStats = $"{shapes.Count} shapes, {active} active nodes" +
            (far > 0 ? $", {far} far" : "") + (other > 0 ? $", {other} other" : "") + (budget.Spent ? ", read cap hit" : "") + $", scan {_scanMs:0.0} ms";
    }

    private static void Collect(nint entity, Vector3 owner, bool hunter, List<(Shape, bool)> shapes, ScanBudget budget,
        ref int active, ref int far, ref int other)
    {
        budget.Reads += 2;
        if (budget.Spent || !TryReadPointer(entity + 0x6A8, out var component) || !TryReadArray(component + 0x150, MaxNodes, out var nodes)) return;
        Span<byte> node = stackalloc byte[NodeBytes], header = stackalloc byte[GeometryHeaderBytes];
        var shape = new byte[ShapeBytes];
        foreach (var address in nodes)
        {
            // One read gives IsActive (+0xB1) and the geometry array header (+0x50: length +0x8, data +0x18).
            if (++budget.Reads > MaxReads || !TryReadBytes(address, node)) return;
            if (node[0xB1] == 0) continue;
            active++;
            var count = BinaryPrimitives.ReadUInt32LittleEndian(node[0x58..]);
            var data = (nint)BinaryPrimitives.ReadInt64LittleEndian(node[0x68..]);
            if (count == 0 || count > MaxGeometries || data == 0) continue;
            var pointers = new byte[count * 8];
            if (++budget.Reads > MaxReads || !TryReadBytes(data, pointers)) return;
            foreach (var geometry in MemoryMarshal.Cast<byte, nint>(pointers))
            {
                // Geometry +0x18 -> MtGeometry; one read gives its type (+0x8) and shape data (+0x10).
                if (geometry == 0) continue;
                budget.Reads += 2;
                if (budget.Spent) return;
                if (!TryReadBytes(geometry, header)) continue;
                var geom = (nint)BinaryPrimitives.ReadInt64LittleEndian(header[0x18..]);
                if (geom == 0 || !TryReadBytes(geom, shape)) continue;
                if (!ToolRules.TryDecode(BinaryPrimitives.ReadInt32LittleEndian(shape.AsSpan(0x8)), shape.AsSpan(ShapeData), out var decoded)) { other++; continue; }
                if (ToolRules.NearOwner(decoded, owner)) shapes.Add((decoded, hunter)); else far++;
            }
        }
    }

    // MtArray: length (uint) at +0x8, pointer to the element pointers at +0x18.
    private static bool TryReadArray(nint array, int max, out nint[] items)
    {
        items = [];
        Span<byte> header = stackalloc byte[0x20];
        if (!TryReadBytes(array, header)) return false;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(header[0x8..]);
        if (count == 0) return true;
        var data = (nint)BinaryPrimitives.ReadInt64LittleEndian(header[0x18..]);
        if (count > max || data == 0) return false;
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
