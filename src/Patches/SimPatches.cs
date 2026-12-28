using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace MiningLimits.Patches;

/// <summary>
/// <c>ProductionSystem.ProduceStep</c> (private; serial slow-world step): one operator's (or an unattended machine's, or a town worker's) work on a producer.
/// A mined-out deposit gives nothing ("nothing to work with"); otherwise the ore it made comes off the deposit.
/// </summary>
static class ProducePatch
{
    internal static MethodInfo? Target => AccessTools.Method(typeof(ProductionSystem), "ProduceStep",
        [typeof(World), typeof(Machine), typeof(float), typeof(float), typeof(int?)]);   // the last one (0.53.0): the worker's faction, for the economy

    internal static void Install(Harmony h) =>
        h.Patch(Target, prefix: new HarmonyMethod(typeof(ProducePatch), nameof(Prefix)), postfix: new HarmonyMethod(typeof(ProducePatch), nameof(Postfix)));

    static bool Prefix(World world, Machine m, ref bool __result, out (Deposit? Dep, int Before) __state)
    {
        __state = (null, 0);
        try
        {
            if (Deposits.Current is not { } deps || m.Output is not { } output || !deps.Limited(world, m)) return true;
            var dep = deps.Of(world, m);
            if (!DepositMath.Workable(deps.Options, dep, world.GameHours))
            {
                m.Status = 0;       // "nothing to work with"; the panel says Mined out
                __result = false;
                return false;
            }
            __state = (dep, output.Count);
        }
        catch (Exception e) { MiningLimitsMod.Fault("produce", e); }
        return true;
    }

    static void Postfix(World world, Machine m, (Deposit? Dep, int Before) __state)
    {
        try
        {
            if (__state.Dep is not { } dep || m.Output is not { } output || Deposits.Current is not { } deps) return;
            int made = output.Count - __state.Before;
            if (made > 0) deps.Took(world, dep, made);
        }
        catch (Exception e) { MiningLimitsMod.Fault("produce", e); }
    }
}

/// <summary>
/// <c>ProductionSystem.Blocked</c> (private; the decision step): whether a job of a character's list cannot run. A job on a mined-out rock is blocked, as one on a
/// machine with a full output is, so the character skips it for its next job and comes back by itself once the rock has ore (the decision step asks again
/// every 10 ticks). Patched here rather than <c>HasWork</c>, which is small enough to be inlined into this method.
/// </summary>
static class JobPatch
{
    /// <summary>Private <c>JobStuck? ProductionSystem.Blocked(World world, int slot, CharacterCold cold, PermaJob job, Vector3 at)</c>: null, the job can
    /// run; a value (its kind None: no cause to show), the job is skipped. (It returned a bool before the newest Meitou.)</summary>
    internal static MethodInfo? Target =>
        AccessTools.Method(typeof(ProductionSystem), "Blocked", [typeof(World), typeof(int), typeof(CharacterCold), typeof(PermaJob), typeof(Vector3)]);

    internal static void Install(Harmony h) => h.Patch(Target, postfix: new HarmonyMethod(typeof(JobPatch), nameof(Postfix)));

    static void Postfix(World world, PermaJob job, ref JobStuck? __result)
    {
        if (__result is not null || job.Type != TaskType.OperateMachinery || job.Site is not { } site || Deposits.Current is not { } deps) return;
        try { if (deps.IsClosed(world, site)) __result = default(JobStuck); }   // skipped, with no cause shown (as a job with nothing to do)
        catch (Exception e) { MiningLimitsMod.Fault("jobs", e); }
    }
}

/// <summary>
/// The production system's order check (<c>IOrderOwner.CanRun</c>, an explicit interface method; "a pure read"): an order to work a mined-out rock is refused
/// with when it has ore again and where the nearest rock with ore is, said once, like the game's "is already in use". The order waits and starts by itself
/// once the rock has ore. It reads the published view only, so it is safe from any thread.
/// </summary>
static class OrderPatch
{
    internal static MethodInfo? Target
    {
        get
        {
            var map = typeof(ProductionSystem).GetInterfaceMap(typeof(IOrderOwner));
            int i = Array.FindIndex(map.InterfaceMethods, m => m.Name == nameof(IOrderOwner.CanRun));
            return i < 0 ? null : map.TargetMethods[i];
        }
    }

    internal static void Install(Harmony h) => h.Patch(Target, postfix: new HarmonyMethod(typeof(OrderPatch), nameof(Postfix)));

    static void Postfix(OrderEntry order, ref OrderCheck __result)
    {
        if (!__result.CanRun || order.Row != TaskType.OperateMachinery || order.Site is not { } site || Deposits.Current is not { } deps) return;
        try
        {
            var view = deps.View;
            if (!view.BySite.TryGetValue(site, out var v) || !v.Closed) return;
            // The nearest rock with ore within the search distance; with Only rocks inside your outposts on, the nearest inside one, else the nearest
            // outside one said as outside. The published view only (this check may run off the simulation thread).
            (float Gap, string Direction)? inside = null, outside = null;
            bool rule = view.Options.OnlyInsideOutposts;
            foreach (var n in RockFinder.Known(deps.Rocks, v.Resource, v.Position, view.Options.MoveRangeUnits))
            {
                string s = RockFinder.SiteOf(n);
                if (s == v.Key || view.BySite.TryGetValue(s, out var other) && (other.Closed || other.Ore < 1)) continue;
                var at = RockFinder.Middle(n);
                float gap = Words.Flat(v.Position, at);
                if (!rule || Outposts.Inside(view.Outposts, at)) { if (inside is null || gap < inside.Value.Gap) inside = (gap, Words.Direction(v.Position, at)); }
                else if (outside is null || gap < outside.Value.Gap) outside = (gap, Words.Direction(v.Position, at));
            }
            (float, string, bool)? next = inside is { } i ? (i.Gap, i.Direction, false) : outside is { } o ? (o.Gap, o.Direction, true) : null;
            __result = OrderCheck.Blocked(Words.Refused(v.Resource, v.Natural, v.HoursToReopen, next), posted: true);
        }
        catch (Exception e) { MiningLimitsMod.Fault("orders", e); }
    }
}
