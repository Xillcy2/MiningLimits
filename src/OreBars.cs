using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace MiningLimits;

/// <summary>
/// The ore bar over a miner: while one of the player's characters works a rock or built mine this mod limits, the game's floating task bar over it
/// reads "Iron rock: 63 of 100 ore left", filled by the share left (the engine's code-mod task bar, <c>CharacterCold.ModTaskBar</c>, docs/modding.md
/// "Task bars"; display only, not saved). Set once a second from the deposits' serial step. Only a bar this mod set is changed or cleared, so another
/// mod's bar (or a lockpicking or training bar) is left alone.
/// </summary>
internal static class OreBars
{
    /// <summary>The caption this mod last put over each character (slot), to tell its bars from others'.</summary>
    static readonly Dictionary<int, string> s_ours = [];

    /// <summary>The world <see cref="s_ours"/> belongs to: a new game or a load starts afresh (the table's slots then mean other characters).</summary>
    static readonly WeakReference<World?> s_world = new(null);

    /// <summary>Once a second (serial): a bar over each miner of a limited deposit, none over the rest of ours.</summary>
    internal static void Update(World world, Deposits deps)
    {
        if (!s_world.TryGetTarget(out var last) || !ReferenceEquals(last, world))
        {
            s_ours.Clear();
            s_world.SetTarget(world);
        }
        var table = world.Characters;
        var o = deps.Options;
        double now = world.GameHours;
        var shown = new Dictionary<int, (string Text, float Fill)>();
        if (o.OreBars)
        {
            for (int i = 0; i < table.HighWater; i++)
            {
                if (!table.Next[i].Alive || table.Next[i].Task != (byte)CharacterTask.Operate
                    || table.Cold(i) is not { IsPlayer: true, HaulSite: null, OperateSite: { } site }) continue;
                if (deps.OfSite(site) is not { } d || !deps.Applies(d)) continue;
                double cap = DepositMath.Capacity(o, d);
                double ore = Math.Max(0, DepositMath.OreAt(o, d, now));
                shown[i] = (Caption(d, ore, cap), cap > 0 ? (float)(ore / cap) : 0);
            }
        }

        foreach (var (slot, text) in s_ours.ToList())
        {
            if (shown.ContainsKey(slot)) continue;
            if (table.Cold(slot) is { } c && TextOf(c) == text) c.ModTaskBar = null;
            s_ours.Remove(slot);
        }

        foreach (var (slot, bar) in shown)
        {
            if (table.Cold(slot) is not { } c) continue;
            string? current = TextOf(c);
            // Someone else's bar (another mod's, or one set after ours): leave it and do not take the character over.
            if (current is not null && (!s_ours.TryGetValue(slot, out var mine) || current != mine)) continue;
            c.ModTaskBar = new TaskBar(bar.Text, bar.Fill);
            s_ours[slot] = bar.Text;
        }
    }

    /// <summary>"Iron rock: 63 of 100 ore left".</summary>
    internal static string Caption(Deposit d, double ore, double cap)
    {
        string thing = Words.Thing(d.Resource, d.Natural);
        return $"{char.ToUpperInvariant(thing[0])}{thing[1..]}: {(int)Math.Floor(ore + 1e-9)} of {(int)Math.Round(cap)} ore left";
    }

    /// <summary>The bar's caption over a character now, or null.</summary>
    internal static string? TextOf(CharacterCold c) => c.ModTaskBar?.Text;
}
