using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Simulation;

namespace MiningLimits;

/// <summary>
/// One of the player's outposts as an area: its centre and radius (<c>PlayerTown</c>: the game sizes it to 20 m past its farthest building that is
/// not a wall, at least 125 m, once it has a house, gate or refinery building, and reads 250 m until then; the mod sizes such an outpost by the same
/// rule), and, when the outpost's wall pieces and gates go round its centre, the ring they make (their convex hull on the ground). A point is inside the
/// outpost when it is inside that ring, or, with no ring, within the radius.
/// </summary>
public sealed record OutpostArea(string Name, Vector2 Centre, float Radius, Vector2[]? Walls)
{
    public bool Contains(Vector2 p) => Walls is { } ring ? Geometry.InHull(ring, p, Rules.WallMargin) : Vector2.DistanceSquared(Centre, p) <= Radius * Radius;

    public bool Contains(Vector3 p) => Contains(new Vector2(p.X, p.Z));
}

/// <summary>The player's outposts (simulation thread, serial steps).</summary>
public static class Outposts
{
    /// <summary>
    /// The player's outposts now. <paramref name="isWall"/> says whether a BUILDING record is a wall piece or a gate (null: walls are not looked at, every
    /// outpost is its radius). Each wall piece of yours counts for the nearest outpost whose radius plus <see cref="Rules.WallReach"/> holds it.
    /// </summary>
    internal static List<OutpostArea> Of(World world, Func<string, bool>? isWall)
    {
        var list = new List<OutpostArea>();
        int me = world.Player.Faction;
        var towns = world.Buildings.Towns.Where(t => t.Owner == me).ToList();
        if (towns.Count == 0) return list;
        var centres = towns.Select(t => new Vector2(t.Position.X, t.Position.Z)).ToArray();
        var walls = new List<Vector2>?[towns.Count];
        if (isWall is not null)
            foreach (var s in world.Buildings.All)
            {
                if (s.Owner != me || !isWall(s.Record)) continue;
                var p = new Vector2(s.Position.X, s.Position.Z);
                int best = -1;
                float bestGap = float.MaxValue;
                for (int i = 0; i < towns.Count; i++)
                {
                    float gap = Vector2.Distance(centres[i], p);
                    if (gap <= towns[i].Radius + Rules.WallReach && gap < bestGap) (best, bestGap) = (i, gap);
                }
                if (best >= 0) (walls[best] ??= []).Add(p);
            }
        for (int i = 0; i < towns.Count; i++)
        {
            Vector2[]? ring = null;
            if (walls[i] is { Count: >= 3 } points && Geometry.Hull(points) is { Length: >= 3 } hull && Geometry.InHull(hull, centres[i], 0)) ring = hull;
            float radius = towns[i].Override > 1 ? towns[i].Radius : SizedRadius(world, towns[i].Number, centres[i], isWall);
            list.Add(new OutpostArea(towns[i].Name, centres[i], radius, ring));
        }
        return list;
    }

    /// <summary>The game's sizing of an outpost (<c>TownRefit</c>): 20 m past its farthest building that is not a wall piece, 125 m to 2 km.</summary>
    public const float SizeMargin = 200, SizeStart = 1250, SizeMin = 1000, SizeMax = 20000;

    /// <summary>The radius by <see cref="SizeMargin"/> and the rest, for an outpost the game has not sized (its <c>Override</c> unset: no house, gate or
    /// refinery building yet, as an outpost of mines and storage).</summary>
    static float SizedRadius(World world, int number, Vector2 centre, Func<string, bool>? isWall)
    {
        float radius = SizeStart;
        int me = world.Player.Faction;
        foreach (var s in world.Buildings.All)
        {
            if (s.Owner != me || s.Town != number || isWall?.Invoke(s.Record) == true) continue;
            radius = MathF.Max(radius, Vector2.Distance(centre, new Vector2(s.Position.X, s.Position.Z)) + SizeMargin);
        }
        return Math.Clamp(radius, SizeMin, SizeMax);
    }

    /// <summary>Whether a point is inside any of the areas.</summary>
    public static bool Inside(IReadOnlyList<OutpostArea> areas, Vector3 at)
    {
        foreach (var a in areas) if (a.Contains(at)) return true;
        return false;
    }

    /// <summary>
    /// Whether a BUILDING record makes a wall: a piece that links together, or a wall gate (the game's own test for a town's wall, <c>IsWallPiece</c>, and
    /// its gates). Read from the game's records once per record.
    /// </summary>
    internal static Func<string, bool> WallTest(GameDatabase db)
    {
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        return record =>
        {
            if (!known.TryGetValue(record, out bool wall))
                known[record] = wall = db.Find(record) is { } r && (r.GetBool("links together") || r.GetBool("is wall gate"));
            return wall;
        };
    }
}

/// <summary>Who could hurt a miner that walks over (simulation thread, serial steps).</summary>
public static class Enemies
{
    /// <summary>
    /// Where the player's enemies stand now (on the ground): every character that is up and free (not knocked out, dead, caged or carried) whose faction
    /// attacks the player's on sight, as the game's own attack-on-sight test reads the relations (hostile and not listed to coexist). Empty without
    /// relations.
    /// </summary>
    internal static List<Vector2> Positions(World world, FactionRelations? relations)
    {
        var list = new List<Vector2>();
        int me = world.Player.Faction;
        if (relations is null || !relations.Contains(me)) return list;
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: false } c || c.Faction == me || !Hostile(relations, c.Faction, me)) continue;
            if (c.Medical is { Incapacitated: true } || c.IsImprisoned || c.CarriedBy != CharacterId.None) continue;
            var p = table.Next[i].Position;
            list.Add(new Vector2(p.X, p.Z));
        }
        return list;
    }

    /// <summary>Whether a character of faction <paramref name="theirs"/> attacks one of <paramref name="mine"/> on sight.</summary>
    public static bool Hostile(FactionRelations relations, int theirs, int mine) =>
        relations.Contains(theirs) && relations.IsHostile(theirs, mine) && !relations.Coexists(theirs, mine);

    /// <summary>Whether any of <paramref name="enemies"/> stands within <paramref name="range"/> (X/Z) of <paramref name="at"/>.</summary>
    public static bool Near(IReadOnlyList<Vector2> enemies, Vector3 at, float range)
    {
        if (range <= 0) return false;
        var p = new Vector2(at.X, at.Z);
        float r2 = range * range;
        foreach (var e in enemies) if (Vector2.DistanceSquared(e, p) <= r2) return true;
        return false;
    }
}

/// <summary>Plane geometry on the ground (X/Z as a <see cref="Vector2"/>).</summary>
public static class Geometry
{
    static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    /// <summary>The convex hull, counter-clockwise (+X right, +Y up), without repeated or collinear points; fewer than 3 points for a line or a dot.</summary>
    public static Vector2[] Hull(IEnumerable<Vector2> points)
    {
        var p = points.Distinct().OrderBy(v => v.X).ThenBy(v => v.Y).ToList();
        if (p.Count < 3) return [.. p];
        var hull = new Vector2[p.Count * 2];
        int k = 0;
        for (int i = 0; i < p.Count; i++)
        {
            while (k >= 2 && Cross(hull[k - 2], hull[k - 1], p[i]) <= 0) k--;
            hull[k++] = p[i];
        }
        for (int i = p.Count - 2, lower = k + 1; i >= 0; i--)
        {
            while (k >= lower && Cross(hull[k - 2], hull[k - 1], p[i]) <= 0) k--;
            hull[k++] = p[i];
        }
        return hull[..(k - 1)];
    }

    /// <summary>Whether <paramref name="p"/> is inside a counter-clockwise convex hull, or no more than <paramref name="margin"/> outside it.</summary>
    public static bool InHull(Vector2[] hull, Vector2 p, float margin)
    {
        if (hull.Length < 3) return false;
        for (int i = 0; i < hull.Length; i++)
        {
            var a = hull[i];
            var b = hull[(i + 1) % hull.Length];
            float length = Vector2.Distance(a, b);
            if (length <= 0) continue;
            if (Cross(a, b, p) / length < -margin) return false;      // the signed distance to the edge's line, positive inside
        }
        return true;
    }
}
