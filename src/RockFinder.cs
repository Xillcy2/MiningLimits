using System.Globalization;
using System.Numerics;
using System.Reflection;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Production;

namespace MiningLimits;

/// <summary>
/// The rocks the game knows. The game's rock source (<c>FoliageResourceNodes</c>) places a zone's rocks the first time anything asks for that zone, which
/// means generating its foliage: costly, so the mod never asks for a zone itself. It reads only the zones already placed (around where the camera and
/// your characters have been), from the source's own table under its own lock. Another source (the tests' fakes) is asked with <c>Near</c>.
/// </summary>
public static class RockFinder
{
    /// <summary>The game's rock source's private table of placed zones and its lock (null when either is missing or of another type).</summary>
    static readonly FieldInfo? zonesField = Field("_zones", typeof(Dictionary<ZoneCoordinate, List<ResourceNode>>)), gateField = Field("_gate", typeof(Lock));

    static FieldInfo? Field(string name, Type type) =>
        typeof(FoliageResourceNodes).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) is { } f && f.FieldType == type ? f : null;

    /// <summary>Whether the source is read through its placed zones (true: the game's own source) or through <c>Near</c> (false).</summary>
    public static bool ReadsPlacedZones(IResourceNodes nodes) => nodes is FoliageResourceNodes && zonesField is not null && gateField is not null;

    /// <summary>The known rocks of <paramref name="resource"/> (0: any) within <paramref name="range"/> (X/Z) of <paramref name="at"/>. Any thread.</summary>
    public static List<ResourceNode> Known(IResourceNodes? nodes, int resource, Vector3 at, float range)
    {
        var found = new List<ResourceNode>();
        if (nodes is null) return found;
        bool Wanted(ResourceNode n) =>
            n.Record.Length > 0 && (resource == 0 || n.Resource == resource) && Vector2.DistanceSquared(new(n.Position.X, n.Position.Z), new(at.X, at.Z)) <= range * range;
        if (!ReadsPlacedZones(nodes))
        {
            foreach (var n in nodes.Near(resource, at.X, at.Z, range)) if (Wanted(n)) found.Add(n);
            return found;
        }
        var zones = (Dictionary<ZoneCoordinate, List<ResourceNode>>)zonesField!.GetValue(nodes)!;
        var gate = (Lock)gateField!.GetValue(nodes)!;
        var first = WorldLayout.ZoneOf(at.X - range, at.Z - range);
        var last = WorldLayout.ZoneOf(at.X + range, at.Z + range);
        using (gate.EnterScope())
        {
            for (int zx = first.X; zx <= last.X; zx++)
                for (int zy = first.Y; zy <= last.Y; zy++)
                    if (zones.TryGetValue(new ZoneCoordinate(zx, zy), out var list))
                        foreach (var n in list) if (Wanted(n)) found.Add(n);
        }
        return found;
    }

    /// <summary>The rock a natural site id names, as the game resolves it (its own zone, one unit around the id's position); null when not placed.</summary>
    public static ResourceNode? Of(IResourceNodes? nodes, string siteId)
    {
        if (nodes is null || !ProductionSystem.IsNatural(siteId) || ParseNatural(siteId) is not { } p) return null;
        foreach (var n in Known(nodes, 0, p.At, 2))
            if (n.Record == p.Record && ProductionSystem.NaturalId(n.Record, n.Position) == siteId) return n;
        return null;
    }

    /// <summary>The BUILDING record and the position a natural site id holds ("natural:&lt;record&gt;@x,y,z").</summary>
    public static (string Record, Vector3 At)? ParseNatural(string id)
    {
        const string Prefix = "natural:";
        int at = id.LastIndexOf('@');
        if (!id.StartsWith(Prefix, StringComparison.Ordinal) || at <= Prefix.Length) return null;
        var parts = id[(at + 1)..].Split(',');
        if (parts.Length != 3) return null;
        var f = new float[3];
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return null;
        return (id[Prefix.Length..at], new Vector3(f[0], f[1], f[2]));
    }

    /// <summary>The site id of a rock (the game's own <see cref="ProductionSystem.NaturalId"/>).</summary>
    public static string SiteOf(ResourceNode n) => ProductionSystem.NaturalId(n.Record, n.Position);

    /// <summary>Where a rock's label stands: the top of its mesh's bounds box, centred; without the mesh its bounds centre raised by its radius.</summary>
    public static Vector3 Top(ResourceNode n)
    {
        if (n.Shape is { } s && n.Transform != default)
        {
            var mid = (s.Min + s.Max) / 2;
            return Vector3.Transform(new Vector3(mid.X, s.Max.Y, mid.Z), n.Transform);
        }
        return (n.Centre ?? n.Position) + new Vector3(0, n.Radius * 0.8f, 0);
    }

    /// <summary>A rock's middle on the ground plane (its bounds centre; a rock's origin can lie off its pile).</summary>
    public static Vector3 Middle(ResourceNode n) => n.Centre ?? n.Position;
}
