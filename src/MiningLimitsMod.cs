using System.Collections.Concurrent;
using System.Numerics;
using HarmonyLib;
using Meitou.Modding;
using Meitou.Simulation;
using MiningLimits.Patches;

namespace MiningLimits;

/// <summary>
/// Mining Limits: each ore rock holds a set amount and refills over game days. A rock that runs dry is closed until it has refilled a quarter; its miners
/// move to the next rock of the field (within a set distance, inside the player's outposts only if asked, never to one an enemy stands near) or stop and
/// go on once they can; the rock's panel, Alt labels and messages say how much is left and where to go next. Built mines optional (the player's only).
/// Counts are kept per rock and saved with the game.
/// </summary>
public sealed class MiningLimitsMod : IMod
{
    internal static ModContext? Context;
    static readonly ConcurrentDictionary<string, bool> faulted = new(StringComparer.Ordinal);

    public void Initialize(ModContext c)
    {
        Context = c;
        Options.Current = SettingsPage.Register(c, out string settings);

        if (ProducePatch.Target is null) { c.LogError("ProductionSystem.ProduceStep not found: mod off"); return; }
        Ui.Find();
        c.AddSystem("deposits", build =>
        {
            var data = build.Data;
            return Deposits.Current = new Deposits(data.ResourceNodes, build.Find<Meitou.Simulation.Production.ProductionSystem>(), Outposts.WallTest(data.Db), () => data.Relations);
        }, SystemAnchor.End);

        var on = new List<string>();
        var off = new List<string>();
        void Part(string name, Func<object?> target, Action<Harmony> install, bool required = false)
        {
            if (target() is null) { off.Add($"{name} (not found)"); if (required) throw new InvalidOperationException($"{name} not found"); return; }
            try { install(c.Harmony); on.Add(name); }
            catch (Exception e)
            {
                off.Add($"{name} ({e.GetType().Name})");
                c.LogError($"{name}: {e.Message}");
                if (required) throw;
            }
        }
        Part("ore", () => ProducePatch.Target, ProducePatch.Install, required: true);
        Part("jobs skip dry rocks", () => JobPatch.Target, JobPatch.Install);
        Part("orders on dry rocks", () => OrderPatch.Target, OrderPatch.Install);
        Part("panel line", () => Ui.AddRichnessLine is null || Ui.AddMachineLines is null || Ui.HudLineConstructor is null ? null : Ui.AddRichnessLine, PanelPatch.Install);
        Part("Alt labels", () => Ui.AddItemLabels is null || Ui.HighlightFocus is null || Ui.Project is null || Ui.LabelsPlayer is null ? null : Ui.AddItemLabels, LabelsPatch.Install);

        c.AddDebugCommand("Mining limits: rock at screen centre", ctx => Describe(ctx.Target));
        c.Log($"ready: {Options.Current.Describe()}; {settings}; "
            + $"parts on [{string.Join(", ", on)}]{(off.Count > 0 ? $" off [{string.Join(", ", off)}]" : "")}");
    }

    /// <summary>Where log lines go outside the game (the offline checks); the game's log otherwise.</summary>
    internal static Action<string>? CheckLog;

    internal static void Log(string line) { if (Context is { } c) c.Log(line); else CheckLog?.Invoke(line); }

    internal static void LogError(string line) { if (Context is { } c) c.LogError(line); else CheckLog?.Invoke("ERROR " + line); }

    /// <summary>Logs a part's first error (the next ones of that part are dropped so a fault each frame does not flood the log).</summary>
    internal static void Fault(string part, Exception e)
    {
        if (faulted.TryAdd(part, true)) LogError($"{part}: {e.GetType().Name}: {e.Message} (further errors of this part are not logged)");
    }

    /// <summary>The F10 row: the tracked deposit nearest the camera target, and totals (the published view; window thread).</summary>
    internal static string Describe(Vector3 target)
    {
        if (Deposits.Current is not { } deps) return "Mining limits: no world yet";
        var view = deps.View;
        var best = view.All.OrderBy(v => Words.Flat(v.Position, target)).FirstOrDefault();
        string totals = $"{view.All.Count} tracked, {view.ClosedCount} mined out";
        if (best is null || Words.Flat(best.Position, target) > 300) return $"Mining limits: no mined rock within 30 m of the screen centre ({totals})";
        string state = best.Closed ? $"mined out, has ore again in {Words.Duration(best.HoursToReopen)}"
            : $"{Words.Amount(best.Ore, best.Capacity)} left{(best.HoursToFull > 0 ? $", full in {Words.Duration(best.HoursToFull)}" : "")}";
        string where = !view.Options.OnlyInsideOutposts ? ""
            : view.Outposts.FirstOrDefault(a => a.Contains(best.Position)) is { } area ? $", inside {area.Name}{(area.Walls is null ? "" : " (inside its walls)")}"
            : $", outside your outposts ({view.Outposts.Count} known)";
        return $"Mining limits: {Words.Thing(best.Resource, best.Natural)} {state}{where} ({totals})";
    }
}
