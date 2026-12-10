using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;

namespace MiningLimits;

/// <summary>What the search for a dry rock's next rock found.</summary>
internal sealed class NextRocks
{
    /// <summary>The rocks the miners may take, nearest first, each with its free places.</summary>
    public readonly List<(string Site, float Gap, int Room)> Free = [];

    /// <summary>Rocks in range with ore, whatever else (none: the field is dry).</summary>
    public int WithOre;

    /// <summary>Rocks with ore the miners may take, but every place taken.</summary>
    public int Full;

    /// <summary>Rocks with ore left out because an enemy stands near them.</summary>
    public int Guarded;

    /// <summary>Rocks with ore left out because they are outside the player's outposts; the nearest of them.</summary>
    public int Outside;
    public (float Units, string Direction)? NearestOutside;

    /// <summary>The first rock with a free place, taking the place (null: none left).</summary>
    public (string Site, float Gap)? Take()
    {
        int i = Free.FindIndex(r => r.Room > 0);
        if (i < 0) return null;
        var (site, gap, room) = Free[i];
        Free[i] = (site, gap, room - 1);
        return (site, gap);
    }
}

/// <summary>
/// What happens to the miners of a rock that ran dry (the slow-world step of the tick it ran dry in). Without the mod's help they would stand at it
/// forever: the game ends an operator's task only when the machine goes away. Each of the player's characters working it, or holding a job on it,
/// moves to the nearest rock of the same ore within the search distance that has ore and a free place (jobs are pointed at the new rock, an ordered
/// miner gets the order again there); one that cannot move stops. With Only rocks inside your outposts on, only rocks inside one of the player's outposts
/// are taken; with Keep away from enemies, no rock an enemy stands near. Then one message says what happened. Stopped miners whose jobs wait on the dry
/// rock move as soon as a rock they may take has ore and room (<see cref="Retry"/>).
/// </summary>
static class MinerMoves
{
    static MethodInfo? endTask;
    static bool lookedForEnd;

    /// <summary>The production system's own way of ending an operator's task (private <c>ProductionSystem.End(World, int)</c>); null when renamed.</summary>
    static MethodInfo? EndTask
    {
        get
        {
            if (!lookedForEnd)
            {
                lookedForEnd = true;
                endTask = AccessTools.Method(typeof(ProductionSystem), "End", [typeof(World), typeof(int)]);
                if (endTask is null) MiningLimitsMod.LogError("ProductionSystem.End not found: miners at a dry rock stop through the task system instead");
            }
            return endTask;
        }
    }

    /// <summary>Ends the character's operate task as the production system does when a machine goes (it then stands idle and decides again).</summary>
    internal static void Stop(World world, int slot)
    {
        if (EndTask is { } end) { end.Invoke(null, [world, slot]); return; }
        TaskStart.End(world, slot, TaskEnd.Done);
        if (world.Characters.Cold(slot) is { } cold) { cold.OperateSite = null; cold.Operating = false; }
    }

    static bool IsMiningJob(PermaJob j, string site) => j.Type == TaskType.OperateMachinery && j.Site == site;

    /// <summary>Whether one of the player's characters has a job on the site (they go back by themselves once it has ore).</summary>
    internal static bool AnyJobOn(World world, string site)
    {
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
            if (table.Next[i].Alive && table.Cold(i) is { IsPlayer: true } c && c.Jobs.Any(j => IsMiningJob(j, site))) return true;
        return false;
    }

    /// <summary>How many of the player's characters work each site, hold a job on it, or were just ordered to it (each character once per site).</summary>
    static Dictionary<string, int> Assignments(World world, Deposits deps)
    {
        var table = world.Characters;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var mine = new List<string>(4);
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true } c) continue;
            mine.Clear();
            if (table.Next[i].Task == (byte)CharacterTask.Operate && c.OperateSite is { } working) mine.Add(working);
            foreach (var j in c.Jobs) if (j.Type == TaskType.OperateMachinery && j.Site is { } job && !mine.Contains(job)) mine.Add(job);
            if (deps.ClaimOf(world, i) is { } claimed && !mine.Contains(claimed)) mine.Add(claimed);
            foreach (var site in mine) counts[site] = counts.GetValueOrDefault(site) + 1;
        }
        return counts;
    }

    /// <summary>How many may work a rock at once: its machine's, else its record's, else <paramref name="fallback"/>.</summary>
    static int MaxOperators(World world, Deposits deps, string site, string record, int fallback) =>
        Math.Max(1, world.Machines.Find(site)?.Data.MaxOperators ?? deps.Production?.Data(record)?.MaxOperators ?? fallback);

    /// <summary>
    /// The rocks of the same ore within the search distance that have ore now, sorted into those the miners may take (nearest first, with their free places)
    /// and those they may not (outside the player's outposts, an enemy near), as the settings say.
    /// </summary>
    internal static NextRocks Find(World world, Deposits deps, Deposit dry, int maxOperators)
    {
        var o = deps.Options;
        var found = new NextRocks();
        IReadOnlyList<OutpostArea>? areas = o.OnlyInsideOutposts ? deps.OutpostsNow(world) : null;
        IReadOnlyList<Vector2>? enemies = o.EnemyDistance > 0 ? deps.EnemiesNow(world) : null;
        float nearestOutside = float.MaxValue;
        Dictionary<string, int>? assigned = null;
        foreach (var n in RockFinder.Known(deps.Rocks, dry.Resource, dry.Position, o.MoveRangeUnits))
        {
            string site = RockFinder.SiteOf(n);
            if (site == dry.Key || !deps.Workable(world, site)) continue;
            found.WithOre++;
            var at = RockFinder.Middle(n);
            float gap = Words.Flat(dry.Position, at);
            if (areas is not null && !Outposts.Inside(areas, at))
            {
                found.Outside++;
                if (gap < nearestOutside) (nearestOutside, found.NearestOutside) = (gap, (gap, Words.Direction(dry.Position, at)));
                continue;
            }
            if (enemies is not null && Enemies.Near(enemies, at, o.EnemyDistanceUnits)) { found.Guarded++; continue; }
            assigned ??= Assignments(world, deps);
            int room = MaxOperators(world, deps, site, n.Record, maxOperators) - assigned.GetValueOrDefault(site);
            if (room > 0) found.Free.Add((site, gap, room));
            else found.Full++;
        }
        found.Free.Sort((a, b) => a.Gap != b.Gap ? a.Gap.CompareTo(b.Gap) : string.CompareOrdinal(a.Site, b.Site));
        return found;
    }

    /// <summary>
    /// The nearest rock of the same ore with ore among the placed ones (any distance up to <see cref="Rules.KnownRadius"/>), for the messages; whether it is
    /// inside one of <paramref name="areas"/> (null: not asked).
    /// </summary>
    internal static (float Units, string Direction, bool? Inside)? NearestWithOre(World world, Deposits deps, int resource, Vector3 from, string except,
        IReadOnlyList<OutpostArea>? areas)
    {
        (float Gap, Vector3 At)? best = null;
        foreach (var n in RockFinder.Known(deps.Rocks, resource, from, Rules.KnownRadius))
        {
            string site = RockFinder.SiteOf(n);
            if (site == except || !deps.Workable(world, site)) continue;
            var at = RockFinder.Middle(n);
            float gap = Words.Flat(from, at);
            if (best is null || gap < best.Value.Gap) best = (gap, at);
        }
        return best is { } b ? (b.Gap, Words.Direction(from, b.At), areas is null ? null : Outposts.Inside(areas, b.At)) : null;
    }

    /// <summary>The player's characters working <paramref name="site"/> or holding a job on it.</summary>
    static List<int> PeopleOn(World world, string site, bool jobsOnly)
    {
        var table = world.Characters;
        var people = new List<int>();
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true } c) continue;
            bool working = !jobsOnly && Working(world, i, site);
            if (working || c.Jobs.Any(j => IsMiningJob(j, site))) people.Add(i);
        }
        return people;
    }

    internal static void RanDry(World world, Deposits deps, Deposit dry)
    {
        var o = deps.Options;
        var table = world.Characters;
        var people = PeopleOn(world, dry.Site, jobsOnly: false);
        double reopen = DepositMath.HoursToReopen(o, dry, world.GameHours);
        if (!dry.Natural)
        {
            foreach (int slot in people) if (Working(world, slot, dry.Site)) Stop(world, slot);
            if (o.Messages && people.Count > 0) world.Post(Words.MineDry(dry.Resource, reopen));
            dry.Stranded = people.Count > 0;
            dry.Miners = Words.Names([.. people.Select(s => table.Cold(s)!.Name)]);
            return;
        }
        if (people.Count == 0) return;     // nobody of yours: a rock no one is assigned to says nothing

        TakeLeftovers(world, deps, dry, people);
        int maxOperators = world.Machines.Find(dry.Site)?.Data.MaxOperators ?? 1;
        var next = o.MoveOn ? Find(world, deps, dry, Math.Max(1, maxOperators)) : new NextRocks();
        var moved = new List<(string Name, float Units)>();
        var stopped = new List<string>();
        foreach (int slot in people)
        {
            var cold = table.Cold(slot)!;
            if (next.Take() is not { } pick)
            {
                if (Working(world, slot, dry.Site) && cold.HaulSite is null) Stop(world, slot);     // one carrying ore to storage finishes the trip (the sweep)
                stopped.Add(cold.Name);
                continue;
            }
            MoveTo(world, deps, slot, cold, dry.Site, pick.Site);
            moved.Add((cold.Name, pick.Gap));
        }
        dry.Stranded = moved.Count == 0;
        dry.Miners = Words.Names(stopped.Count > 0 ? stopped : [.. moved.Select(m => m.Name)]);
        if (!o.Messages) return;
        if (moved.Count > 0) { world.Post(Words.MovedOn(dry.Resource, moved, stopped)); return; }
        if (!o.MoveOn) { world.Post(Words.NoWhereToGo(dry.Resource, stopped, false, 0, null, reopen)); return; }
        if (next.Full > 0) { world.Post(Words.NoFreePlace(dry.Resource, stopped, reopen)); return; }
        if (next.Guarded > 0) { world.Post(Words.EnemiesNear(dry.Resource, stopped, o.EnemyDistanceUnits, reopen)); return; }
        if (next.Outside > 0) { world.Post(Words.OnlyOutside(dry.Resource, stopped, next.NearestOutside, reopen)); return; }
        var areas = o.OnlyInsideOutposts ? deps.OutpostsNow(world) : null;
        world.Post(Words.NoWhereToGo(dry.Resource, stopped, true, o.MoveRangeUnits, NearestWithOre(world, deps, dry.Resource, dry.Position, dry.Key, areas), reopen));
    }

    /// <summary>
    /// Once a second: the miners who stopped at a dry rock and kept their job on it (no rock nearby had ore, room, or was safe or inside the outposts when it
    /// ran dry) move as soon as one does, as at the moment it ran dry. Silent until someone moves.
    /// </summary>
    internal static void Retry(World world, Deposits deps)
    {
        var o = deps.Options;
        if (!o.MoveOn) return;
        foreach (var dry in deps.All.Where(d => d.Natural && d.Stranded && d.Closed && deps.Applies(d)).OrderBy(d => d.Key, StringComparer.Ordinal).ToList())
        {
            if (!DepositMath.ClosedAt(o, dry, world.GameHours)) continue;              // reopens this second: their jobs bring them back
            var people = PeopleOn(world, dry.Site, jobsOnly: true);
            if (people.Count == 0) continue;
            var next = Find(world, deps, dry, Math.Max(1, world.Machines.Find(dry.Site)?.Data.MaxOperators ?? 1));
            if (next.Free.Count == 0) continue;
            var moved = new List<(string Name, float Units)>();
            foreach (int slot in people)
            {
                if (next.Take() is not { } pick) break;
                var cold = world.Characters.Cold(slot)!;
                MoveTo(world, deps, slot, cold, dry.Site, pick.Site);
                moved.Add((cold.Name, pick.Gap));
            }
            if (moved.Count > 0 && o.Messages) world.Post(Words.BackToWork(dry.Resource, moved));
        }
    }

    /// <summary>
    /// With auto-haul on and a storage of yours in haul range that takes the ore, the first miner at the rock takes what is left in its output (haulers only
    /// empty a full output, so up to a batch would wait in the dry rock for ever); at the next rock auto-haul carries it to the storage.
    /// </summary>
    static void TakeLeftovers(World world, Deposits deps, Deposit dry, List<int> people)
    {
        if (deps.Production is not { Settings.AutoHaul: true } || world.Machines.Find(dry.Site) is not { Output: { Count: > 0 } output }) return;
        int taker = people.FirstOrDefault(s => Working(world, s, dry.Site) && world.Characters.Cold(s)!.HaulSite is null, -1);
        if (taker < 0 || !HasStorageFor(world, output.Recipe.Item, dry.Position)) return;
        world.Commands.Enqueue(new TakeFromMachine(world.Characters.IdOf(taker), dry.Site, -2) { Tick = world.Tick + 1 });
    }

    /// <summary>A storage of the player's within the haul range that takes <paramref name="item"/>.</summary>
    static bool HasStorageFor(World world, string item, Vector3 at)
    {
        foreach (var m in world.Machines.All)
            if (m.Data.IsStorage && m.Storage is not null && m.Data.Accepts(item, FcsRecordType.Item) && InHaulRange(m.Position, at)
                && world.Buildings.Find(m.Site) is { } site && site.Owner == world.Player.Faction) return true;
        return false;
    }

    /// <summary>
    /// Whether a storage at <paramref name="store"/> is within the haul range of a machine at <paramref name="at"/>: the original's storage finder, a 3D
    /// distance under <see cref="ConstructionSystem.SourceRangeSquared"/> (about 650 m; the game's own InFinderRange).
    /// </summary>
    static bool InHaulRange(Vector3 store, Vector3 at) => Vector3.DistanceSquared(store, at) < ConstructionSystem.SourceRangeSquared;

    /// <summary>
    /// Once a second: any of the player's characters on an operate task at a mined-out rock (one back from a haul trip, one whose job or order started there
    /// after a load, a rock that ran dry while it carried ore) moves to the next rock as at the moment it ran dry, or stops. No message.
    /// </summary>
    internal static void Sweep(World world, Deposits deps)
    {
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Next[i].Task != (byte)CharacterTask.Operate || table.Cold(i) is not { IsPlayer: true, HaulSite: null } cold) continue;
            if (cold.OperateSite is not { } site || deps.OfSite(site) is not { } d || deps.Workable(world, site)) continue;
            if (deps.ClaimOf(world, i) is not null) continue;      // already ordered to the next rock this second (the order reaches it next tick)
            if (deps.Options.MoveOn && d.Natural && Find(world, deps, d, Math.Max(1, world.Machines.Find(site)?.Data.MaxOperators ?? 1)).Take() is { } pick)
                MoveTo(world, deps, i, cold, site, pick.Site);
            else Stop(world, i);
        }
    }

    static bool Working(World world, int slot, string site) =>
        world.Characters.Next[slot].Task == (byte)CharacterTask.Operate && world.Characters.Cold(slot)?.OperateSite == site;

    /// <summary>
    /// Points the character's jobs on the dry rock at <paramref name="to"/> (unless it has a job there already) and, if it was working the dry rock, sends it
    /// over: a job's task is ended so the decision step starts the job at its new rock; an order is given again for the new rock (and holds a place there
    /// until it has reached the character).
    /// </summary>
    static void MoveTo(World world, Deposits deps, int slot, CharacterCold cold, string from, string to)
    {
        bool hasThere = cold.Jobs.Any(j => IsMiningJob(j, to));
        bool changed = false;
        for (int k = 0; k < cold.Jobs.Count; k++)
            if (IsMiningJob(cold.Jobs[k], from) && !hasThere)
            {
                cold.Jobs[k] = cold.Jobs[k] with { Site = to };
                hasThere = changed = true;
            }
        if (Working(world, slot, from) && cold.HaulSite is null)          // one carrying ore to storage finishes the trip first (the sweep sends it on)
        {
            if (cold.Running is { Source: TaskSource.Job }) Stop(world, slot);
            else
            {
                world.Commands.Enqueue(new OperateOrder([world.Characters.IdOf(slot)], to) { Tick = world.Tick + 1 });
                deps.Claim(world, slot, to);
            }
        }
        if (changed) DecisionSystem.Request(cold);
    }
}
