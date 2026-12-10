using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace MiningLimits;

/// <summary>A deposit as the interface shows it: a copy made in the simulation's serial step, read on any thread.</summary>
public sealed record DepositView(string Key, string Site, int Resource, bool Natural, Vector3 Position, Vector3 Label, double Ore, double Capacity,
    bool Closed, double HoursToReopen, double HoursToFull, double RestLeft);

/// <summary>
/// Every deposit's view and the settings it was made with, published together; with Only rocks inside your outposts on, the player's outposts as of the
/// last second (empty otherwise).
/// </summary>
public sealed record DepositsView(IReadOnlyDictionary<string, DepositView> BySite, IReadOnlyList<DepositView> All, Options Options, double GameHours, long Tick,
    IReadOnlyList<OutpostArea> Outposts)
{
    public static readonly DepositsView Empty = new(new Dictionary<string, DepositView>(), [], new Options(), 0, 0, []);
    public int ClosedCount => All.Count(v => v.Closed);
}

/// <summary>
/// The deposits of one world (made again for every new game and load), saved in the mod's sidecar file under "deposits". Everything here runs on the
/// simulation's serial steps (the slow world, the decision step), so it is a plain dictionary in insertion order: the same play gives the same order.
/// </summary>
public sealed class Deposits : ITickSystem, IModSaveData
{
    internal static volatile Deposits? Current;

    /// <summary>The settings this tick (copied in <see cref="Inputs"/>).</summary>
    internal Options Options = Options.Current;

    internal readonly IResourceNodes? Rocks;

    /// <summary>The world's production system (its auto-haul setting and haul range); null in some checks.</summary>
    internal readonly ProductionSystem? Production;

    /// <summary>Whether a BUILDING record is a wall piece or a gate (outposts' walls); null: walls are not known, an outpost is its radius.</summary>
    internal readonly Func<string, bool>? IsWall;

    /// <summary>The world's faction relations now (they are replaced when a save loads); null: no enemies are known.</summary>
    internal readonly Func<FactionRelations?>? Relations;

    readonly Dictionary<string, Deposit> byKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> keyOfSite = new(StringComparer.Ordinal);     // a built mine's site id -> its deposit (not saved: found again by place)
    readonly List<Deposit> ranDry = [];
    bool dirty = true;
    long publishedTick = long.MinValue;

    /// <summary>
    /// Characters sent to a rock by an order that has not reached them yet (the order runs next tick): slot -> the rock and the last tick it holds a place
    /// there. Without it two rocks running dry in the same tick (or the sweep after one) could send two miners to a rock's last free place.
    /// </summary>
    readonly Dictionary<int, (string Site, long Until)> claims = [];

    /// <summary>The player's outposts and the enemies' places, worked out at most once a tick.</summary>
    (long Tick, List<OutpostArea> Areas) outposts = (long.MinValue, []);
    (long Tick, List<Vector2> Places) enemies = (long.MinValue, []);
    IReadOnlyList<OutpostArea> publishedOutposts = [];

    /// <summary>What the interface reads.</summary>
    internal volatile DepositsView View = DepositsView.Empty;

    public Deposits(IResourceNodes? rocks, ProductionSystem? production = null, Func<string, bool>? isWall = null, Func<FactionRelations?>? relations = null) =>
        (Rocks, Production, IsWall, Relations) = (rocks, production, isWall, relations);

    /// <summary>The player's outposts this tick (serial steps).</summary>
    internal IReadOnlyList<OutpostArea> OutpostsNow(World world)
    {
        if (outposts.Tick != world.Tick) outposts = (world.Tick, Outposts.Of(world, IsWall));
        return outposts.Areas;
    }

    /// <summary>Where the player's enemies stand this tick (serial steps).</summary>
    internal IReadOnlyList<Vector2> EnemiesNow(World world)
    {
        if (enemies.Tick != world.Tick) enemies = (world.Tick, Enemies.Positions(world, Relations?.Invoke()));
        return enemies.Places;
    }

    /// <summary>Notes that an order sends <paramref name="slot"/> to <paramref name="site"/>: it holds a place there until the order has reached it.</summary>
    internal void Claim(World world, int slot, string site) => claims[slot] = (site, world.Tick + Rules.PublishTicks);

    /// <summary>The rock <paramref name="slot"/> was just sent to by an order that may not have reached it yet; null: none.</summary>
    internal string? ClaimOf(World world, int slot) => claims.TryGetValue(slot, out var c) && c.Until >= world.Tick ? c.Site : null;

    internal IReadOnlyCollection<Deposit> All => byKey.Values;

    /// <summary>Adds a deposit as a save would (the checks use it).</summary>
    internal void Track(Deposit d)
    {
        byKey[d.Key] = d;
        if (!d.Natural && d.Site.Length > 0) keyOfSite[d.Site] = d.Key;
        dirty = true;
    }

    /// <summary>Step 1 (serial): the settings for this tick.</summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        var next = Options.Current;
        if (!ReferenceEquals(next, Options)) { Options = next; dirty = true; }
    }

    /// <summary>
    /// Step 7 (serial, after the production system's): deals with the rocks that ran dry this tick, opens the ones refilled enough, forgets full ones
    /// nobody mines, and publishes the view.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (ranDry.Count > 0)
        {
            var dry = ranDry.ToList();
            ranDry.Clear();
            foreach (var d in dry)
                try { MinerMoves.RanDry(world, this, d); }
                catch (Exception e) { MiningLimitsMod.LogError($"ran dry ({d.Key}): {e.GetType().Name}: {e.Message}"); }
            dirty = true;
        }
        if (world.Tick % Rules.PublishTicks == 0)
        {
            foreach (var slot in claims.Where(c => c.Value.Until < world.Tick).Select(c => c.Key).ToList()) claims.Remove(slot);
            Refresh(world);
            try { MinerMoves.Sweep(world, this); }
            catch (Exception e) { MiningLimitsMod.LogError($"sweep: {e.GetType().Name}: {e.Message}"); }
            try { MinerMoves.Retry(world, this); }
            catch (Exception e) { MiningLimitsMod.LogError($"retry: {e.GetType().Name}: {e.Message}"); }
            try { OreBars.Update(world, this); }
            catch (Exception e) { MiningLimitsMod.LogError($"ore bars: {e.GetType().Name}: {e.Message}"); }
            try
            {
                IReadOnlyList<OutpostArea> areas = Options.OnlyInsideOutposts ? OutpostsNow(world) : [];
                if (!SameAreas(areas, publishedOutposts)) { publishedOutposts = [.. areas]; dirty = true; }
            }
            catch (Exception e) { MiningLimitsMod.Fault("outposts", e); }
        }
        if (dirty || world.Tick - publishedTick >= Rules.PublishTicks) Publish(world.GameHours, world.Tick);
    }

    /// <summary>Opens refilled deposits (with their message) and forgets full, idle ones.</summary>
    void Refresh(World world)
    {
        double now = world.GameHours;
        List<string>? forget = null;
        foreach (var d in byKey.Values.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            Settle(world, d);
            if (d.Closed && d.Natural) EnsureMachine(world, d);
            if (DepositMath.Forgettable(Options, d, now)) (forget ??= []).Add(d.Key);
        }
        if (forget is null) return;
        foreach (var key in forget) byKey.Remove(key);
        foreach (var site in keyOfSite.Where(p => forget.Contains(p.Value)).Select(p => p.Key).ToList()) keyOfSite.Remove(site);
        dirty = true;
    }

    /// <summary>
    /// Opens a mined-out deposit the moment it has refilled to the reopening share, whoever looks first (the job check, a machine's step, the periodic
    /// refresh), so it never reads as open in one place and mined out in another; the "has ore again" message goes with it. Serial steps only.
    /// </summary>
    internal void Settle(World world, Deposit d)
    {
        if (!DepositMath.Reopen(Options, d, world.GameHours)) return;
        dirty = true;
        if (d.Stranded && Options.Messages) world.Post(Words.HasOreAgain(d.Resource, d.Natural, d.Miners, MinerMoves.AnyJobOn(world, d.Site)));
        d.Stranded = false;
    }

    static readonly MethodInfo? SiteOf = AccessTools.Method(typeof(ProductionSystem), "Site", [typeof(World), typeof(string)]);

    /// <summary>
    /// A mined-out rock keeps a machine, so its panel takes the machine's path and says Mined out: the game saves no rock machines, so after a load a rock
    /// has none until someone works it (the job check makes one the same way, <c>Ensure</c>). Retried until the rock's zone is placed.
    /// </summary>
    void EnsureMachine(World world, Deposit d)
    {
        if (Production is not { } p || world.Machines.Find(d.Site) is not null || SiteOf?.Invoke(p, [world, d.Site]) is not Meitou.Simulation.Construction.BuildSite site) return;
        p.Ensure(world, site);
    }

    /// <summary>Makes the view the interface reads (serial step; the checks call it directly).</summary>
    internal void Publish(double now, long tick)
    {
        var o = Options;
        var all = new List<DepositView>(byKey.Count);
        var bySite = new Dictionary<string, DepositView>(StringComparer.Ordinal);
        foreach (var d in byKey.Values)
        {
            double cap = DepositMath.Capacity(o, d);
            bool closed = Applies(d) && DepositMath.ClosedAt(o, d, now);
            double rest = o.RefillWhileMined || double.IsNaN(d.LastMined) ? 0 : Math.Max(0, d.LastMined + Rules.RestHours - now);
            var v = new DepositView(d.Key, d.Site, d.Resource, d.Natural, d.Position, d.Label, DepositMath.OreAt(o, d, now), cap, closed,
                DepositMath.HoursToReopen(o, d, now), DepositMath.HoursUntil(o, d, now, 1), rest);
            all.Add(v);
            if (d.Site.Length > 0) bySite[d.Site] = v;
            bySite[d.Key] = v;
        }
        foreach (var (site, key) in keyOfSite) if (byKey.TryGetValue(key, out _) && !bySite.ContainsKey(site)) bySite[site] = bySite[key];
        View = new DepositsView(bySite, all, o, now, tick, o.OnlyInsideOutposts ? publishedOutposts : []);
        publishedTick = tick;
        dirty = false;
    }

    static bool SameAreas(IReadOnlyList<OutpostArea> a, IReadOnlyList<OutpostArea> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var (x, y) = (a[i], b[i]);
            if (x.Name != y.Name || x.Centre != y.Centre || x.Radius != y.Radius || (x.Walls is null) != (y.Walls is null)) return false;
            if (x.Walls is { } w && !w.AsSpan().SequenceEqual(y.Walls!)) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ which machines

    /// <summary>
    /// Whether a machine's output comes off a deposit under the settings: a resource that runs out (not water or farm ground), from a natural rock, or from a
    /// mine the player built (never a town's: their workers would empty them, and towns' mines are not the player's to manage).
    /// </summary>
    internal bool Limited(World world, Machine m)
    {
        var d = m.Data;
        if (d.Resource is 0 or MachineData.WaterResource or MachineData.GroundResource || m.Farm is not null) return false;
        if (!Options.Limits(d.Resource)) return false;
        if (ProductionSystem.IsNatural(m.Site)) return Options.NaturalRocks;
        if (!Options.BuiltMines || d.Function != MachineData.MineFunction || ProductionSystem.IsTownWork(m.Site)) return false;
        return world.Buildings.Find(m.Site) is { } site && site.Owner == world.Player.Faction;
    }

    /// <summary>Whether a tracked deposit is limited under today's settings (a resource switched off since it ran dry is open again).</summary>
    internal bool Applies(Deposit d) => Options.Limits(d.Resource) && (d.Natural ? Options.NaturalRocks : Options.BuiltMines);

    /// <summary>The deposit a limited machine draws on, made full the first time; its refill brought up to now.</summary>
    internal Deposit Of(World world, Machine m)
    {
        double now = world.GameHours;
        if (Find(m.Site, m.Data.Resource, m.Position, ProductionSystem.IsNatural(m.Site), site => world.Buildings.Find(site) is not null) is not { } d)
        {
            bool natural = ProductionSystem.IsNatural(m.Site);
            var rock = natural ? RockFinder.Of(Rocks, m.Site) : null;
            d = new Deposit
            {
                Key = natural ? m.Site : "mine:" + m.Site, Site = m.Site, Resource = m.Data.Resource, Natural = natural,
                Position = rock is { } r ? RockFinder.Middle(r) : m.Position, Label = rock is { } t ? RockFinder.Top(t) : m.Position + new Vector3(0, 30, 0),
                AtHours = now,
            };
            byKey[d.Key] = d;
            if (!natural) keyOfSite[m.Site] = d.Key;
            dirty = true;
        }
        d.Site = m.Site;
        if (d.Yield != m.Yield) { d.Yield = m.Yield; dirty = true; }
        DepositMath.Advance(Options, d, now);
        Settle(world, d);
        return d;
    }

    /// <summary>
    /// The deposit of a site, without making one: a rock's by its id, a built mine's by its site or (a mine built again where one was dismantled) the
    /// deposit of a mine of the same resource within <see cref="Rules.SameSpot"/> whose own site is gone (<paramref name="siteExists"/>). Two mines standing
    /// side by side keep a deposit each.
    /// </summary>
    internal Deposit? Find(string site, int resource, Vector3 at, bool natural, Func<string, bool> siteExists)
    {
        if (natural) return byKey.GetValueOrDefault(site);
        if (keyOfSite.TryGetValue(site, out var key) && byKey.TryGetValue(key, out var known)) return known;
        Deposit? best = null;
        float bestGap = Rules.SameSpot;
        foreach (var d in byKey.Values)
        {
            if (d.Natural || d.Resource != resource || d.Site == site || siteExists(d.Site)) continue;
            float gap = Words.Flat(d.Position, at);
            if (gap <= bestGap) (best, bestGap) = (d, gap);
        }
        if (best is not null) keyOfSite[site] = best.Key;
        return best;
    }

    /// <summary>The deposit of a site id seen before (rocks by id, built mines by the sites they were worked through).</summary>
    internal Deposit? OfSite(string site) =>
        byKey.TryGetValue(site, out var d) ? d : keyOfSite.TryGetValue(site, out var key) ? byKey.GetValueOrDefault(key) : null;

    /// <summary>Whether ore can be taken from a site now: untracked ones are full.</summary>
    internal bool Workable(World world, string site)
    {
        if (OfSite(site) is not { } d || !Applies(d)) return true;
        Settle(world, d);
        return DepositMath.Workable(Options, d, world.GameHours);
    }

    /// <summary>Whether a site's deposit is mined out now (the job check; serial).</summary>
    internal bool IsClosed(World world, string site) => !Workable(world, site);

    /// <summary>The machine made <paramref name="ore"/> from the deposit; one that runs dry is dealt with in this tick's slow-world step.</summary>
    internal void Took(World world, Deposit d, int ore)
    {
        if (DepositMath.Take(Options, d, world.GameHours, ore)) ranDry.Add(d);
        dirty = true;
    }

    // ------------------------------------------------------------------ saving

    /// <summary>The save data's format (version 2): every deposit's full state.</summary>
    public const int SaveVersion = 2;

    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        var items = byKey.Values.OrderBy(d => d.Key, StringComparer.Ordinal).ToList();
        w.Write(SaveVersion);
        w.Write(items.Count);
        foreach (var d in items)
        {
            w.Write(d.Key); w.Write(d.Site); w.Write(d.Resource); w.Write(d.Natural);
            w.Write(d.Position.X); w.Write(d.Position.Y); w.Write(d.Position.Z);
            w.Write(d.Label.X); w.Write(d.Label.Y); w.Write(d.Label.Z);
            w.Write(d.Yield); w.Write(d.Fill); w.Write(d.AtHours); w.Write(d.LastMined);
            w.Write(d.Closed); w.Write(d.Stranded); w.Write(d.Miners);
        }
    }

    /// <summary>Reads <see cref="SaveVersion"/>; save data in another format (an older Mining Limits', or unreadable) is left out and every rock starts full.</summary>
    public void Read(Stream stream)
    {
        byKey.Clear();
        keyOfSite.Clear();
        dirty = true;
        var read = new List<Deposit>();
        try
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            int version = r.ReadInt32();
            if (version != SaveVersion)
            {
                MiningLimitsMod.Log($"the save's Mining Limits data is in another format (version {version}): every rock starts full");
                return;
            }
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) read.Add(ReadDeposit(r));
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException or FormatException)
        {
            MiningLimitsMod.Log($"the save's Mining Limits data could not be read ({e.GetType().Name}): every rock starts full");
            return;
        }
        foreach (var d in read)
        {
            byKey[d.Key] = d;
            if (!d.Natural && d.Site.Length > 0) keyOfSite[d.Site] = d.Key;
        }
    }

    static Deposit ReadDeposit(BinaryReader r)
    {
        string key = r.ReadString(), site = r.ReadString();
        int resource = r.ReadInt32();
        bool natural = r.ReadBoolean();
        var position = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var label = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        return new Deposit
        {
            Key = key, Site = site, Resource = resource, Natural = natural, Position = position, Label = label,
            Yield = r.ReadSingle(), Fill = r.ReadDouble(), AtHours = r.ReadDouble(), LastMined = r.ReadDouble(),
            Closed = r.ReadBoolean(), Stranded = r.ReadBoolean(), Miners = r.ReadString(),
        };
    }
}
