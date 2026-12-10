using System.Numerics;

namespace MiningLimits;

/// <summary>Fixed rules (not settings). World units are decimetres: 10 to a metre.</summary>
public static class Rules
{
    /// <summary>Game hours after the last ore was taken before a rock starts refilling (unless Refills while being mined is on).</summary>
    public const double RestHours = 12;

    /// <summary>How far (metres, X/Z) a rock's miners look for the next rock of the same ore by default: 150 m, about one field of rocks (the setting).</summary>
    public const int DefaultMoveRange = 150, MinMoveRange = 25, MaxMoveRange = 500;

    /// <summary>Miners don't move to a rock with an enemy this close to it (metres; the setting, 0 = off).</summary>
    public const int DefaultEnemyDistance = 50, MaxEnemyDistance = 200;

    /// <summary>
    /// Wall pieces and gates of yours this far beyond an outpost's radius still count as its walls (an outpost's radius leaves its walls out, so they can
    /// stand outside it): 100 m.
    /// </summary>
    public const float WallReach = 1000;

    /// <summary>A rock this close outside the line through an outpost's wall pieces still counts as inside its walls (the line runs through the pieces'
    /// middles and cuts the corners): 4 m.</summary>
    public const float WallMargin = 40;

    /// <summary>How far the messages look for the nearest rock with ore, among the rocks the game has placed (around where you have been): 3 km.</summary>
    public const float KnownRadius = 30000;

    /// <summary>How far from the camera's focus the Alt labels show rocks: 150 m.</summary>
    public const float LabelRadius = 1500;

    /// <summary>A rebuilt mine within 15 m of a tracked one of the same resource keeps its ore.</summary>
    public const float SameSpot = 150;

    /// <summary>A rock's size factor from its richness is kept between these.</summary>
    public const double MinRichness = 0.25, MaxRichness = 3;

    /// <summary>The Alt labels and the panel use a snapshot made at most this many ticks ago (30 ticks: one second).</summary>
    public const int PublishTicks = 30;
}

/// <summary>
/// One rock's (or built mine's) ore. Kept as a share of full (<see cref="Fill"/>, as of <see cref="AtHours"/>), so a change of Ore per rock keeps each rock's share.
/// Simulation thread only; the interface reads <see cref="DepositView"/> copies.
/// </summary>
public sealed class Deposit
{
    /// <summary>A rock's site id; for a built mine "mine:" and the first site id seen at its spot.</summary>
    public required string Key { get; init; }

    /// <summary>The site the deposit was last worked through (a rebuilt mine gets a new site id).</summary>
    public string Site { get; set; } = "";

    public int Resource { get; init; }
    public bool Natural { get; init; }
    public Vector3 Position { get; init; }

    /// <summary>Where its Alt label stands (the rock's top).</summary>
    public Vector3 Label { get; set; }

    /// <summary>The rock's richness (its machine's yield); NaN until seen.</summary>
    public float Yield { get; set; } = float.NaN;

    public double Fill { get; set; } = 1;
    public double AtHours { get; set; }

    /// <summary>When ore was last taken; NaN: never.</summary>
    public double LastMined { get; set; } = double.NaN;

    /// <summary>Ran dry and not yet refilled to the reopening share.</summary>
    public bool Closed { get; set; }

    /// <summary>Its miners had nowhere to go when it ran dry: a message when it has ore again.</summary>
    public bool Stranded { get; set; }

    /// <summary>Who was mining it when it ran dry (names, for the "has ore again" message).</summary>
    public string Miners { get; set; } = "";
}

/// <summary>The arithmetic of a deposit, pure: no world, no clock but the game hours given.</summary>
public static class DepositMath
{
    public static double RichnessFactor(float yield, bool richer) =>
        richer && float.IsFinite(yield) ? Math.Clamp(yield, Rules.MinRichness, Rules.MaxRichness) : 1;

    /// <summary>Ore a deposit holds when full: at least 1.</summary>
    public static double Capacity(Options o, float yield) => Math.Max(1, o.OrePerRock * RichnessFactor(yield, o.RicherRocksHoldMore));

    public static double Capacity(Options o, Deposit d) => Capacity(o, d.Yield);

    /// <summary>The share of full refilled per game hour.</summary>
    public static double PerHour(Options o) => 1 / (Math.Max(0.1, o.RefillDays) * 24);

    /// <summary>From when the deposit refills: its last update, or with the rest rule half a day after the last ore was taken.</summary>
    public static double RefillFrom(Options o, Deposit d) =>
        o.RefillWhileMined || double.IsNaN(d.LastMined) ? d.AtHours : Math.Max(d.AtHours, d.LastMined + Rules.RestHours);

    /// <summary>The share of full the deposit holds at game hour <paramref name="now"/>.</summary>
    public static double FillAt(Options o, Deposit d, double now) => Math.Clamp(d.Fill + Math.Max(0, now - RefillFrom(o, d)) * PerHour(o), 0, 1);

    public static double OreAt(Options o, Deposit d, double now) => FillAt(o, d, now) * Capacity(o, d);

    /// <summary>The share a mined-out deposit opens again at: the setting, or with 0 one ore.</summary>
    public static double ReopenShare(Options o, double capacity) =>
        o.ReopenPercent <= 0 ? Math.Min(1, 1 / capacity) : Math.Min(1, o.ReopenPercent / 100.0);

    /// <summary>Whether the deposit is still mined out at <paramref name="now"/>.</summary>
    public static bool ClosedAt(Options o, Deposit d, double now) => d.Closed && FillAt(o, d, now) < ReopenShare(o, Capacity(o, d)) - 1e-9;

    /// <summary>Whether ore can be taken now: not mined out and at least one ore in it.</summary>
    public static bool Workable(Options o, Deposit d, double now) => !ClosedAt(o, d, now) && OreAt(o, d, now) >= 1 - 1e-9;

    /// <summary>Game hours from <paramref name="now"/> until the deposit holds <paramref name="share"/> of full, if nobody mines it meanwhile.</summary>
    public static double HoursUntil(Options o, Deposit d, double now, double share)
    {
        double fill = FillAt(o, d, now);
        if (fill >= share - 1e-9) return 0;
        double wait = Math.Max(0, RefillFrom(o, d) - now);
        return wait + (share - fill) / PerHour(o);
    }

    /// <summary>Hours until a mined-out deposit opens again (0 when open).</summary>
    public static double HoursToReopen(Options o, Deposit d, double now) =>
        ClosedAt(o, d, now) ? HoursUntil(o, d, now, ReopenShare(o, Capacity(o, d))) : 0;

    /// <summary>Brings the deposit's refill up to <paramref name="now"/> (the rest rule is kept: the time before refilling starts adds nothing).</summary>
    public static void Advance(Options o, Deposit d, double now)
    {
        if (now <= d.AtHours) return;
        d.Fill = FillAt(o, d, now);
        d.AtHours = now;
    }

    /// <summary>
    /// Takes <paramref name="ore"/> out at <paramref name="now"/>. True when this takes the deposit below one ore: it is then mined out
    /// (<see cref="Deposit.Closed"/>) until it refills to the reopening share.
    /// </summary>
    public static bool Take(Options o, Deposit d, double now, int ore)
    {
        Advance(o, d, now);
        double capacity = Capacity(o, d);
        d.Fill = Math.Max(0, d.Fill - ore / capacity);
        d.LastMined = now;
        if (d.Fill * capacity >= 1 - 1e-9 || d.Closed) return false;
        d.Closed = true;
        return true;
    }

    /// <summary>
    /// Clears <see cref="Deposit.Closed"/> once the deposit has refilled to the reopening share. True when it opened now.
    /// </summary>
    public static bool Reopen(Options o, Deposit d, double now)
    {
        if (!d.Closed || ClosedAt(o, d, now)) return false;
        Advance(o, d, now);
        d.Closed = false;
        return true;
    }

    /// <summary>A full, open deposit nobody is mining any more (rest over) can be forgotten: an untracked rock reads as full.</summary>
    public static bool Forgettable(Options o, Deposit d, double now) =>
        !d.Closed && FillAt(o, d, now) >= 1 - 1e-9 && (double.IsNaN(d.LastMined) || now - d.LastMined >= Rules.RestHours);
}
