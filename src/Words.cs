using System.Globalization;
using System.Numerics;

namespace MiningLimits;

/// <summary>Everything the mod says, in one place. Plain ASCII: the game's fonts cover ASCII and a few punctuation marks only.</summary>
public static class Words
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>The resource's name in lower case (MachineData.Resource: 1 iron, 2 stone, 3 copper, 4 carbon).</summary>
    public static string Resource(int r) => r switch { 1 => "iron", 2 => "stone", 3 => "copper", 4 => "carbon", _ => "ore" };

    /// <summary>"a" or "an" before a word.</summary>
    public static string Article(string word) => word.Length > 0 && "aeiou".Contains(char.ToLowerInvariant(word[0])) ? "an" : "a";

    public static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"iron rock", "iron mine".</summary>
    public static string Thing(int resource, bool natural) => $"{Resource(resource)} {(natural ? "rock" : "mine")}";

    /// <summary>"Beep", "Beep and Ruka", "Beep, Ruka and Ana", "Beep, Ruka and 3 others".</summary>
    public static string Names(IReadOnlyList<string> names)
    {
        var n = names.Where(s => s.Length > 0).ToList();
        if (n.Count == 0) return "your miners";
        if (n.Count == 1) return n[0];
        if (n.Count <= 3) return string.Join(", ", n.Take(n.Count - 1)) + " and " + n[^1];
        return $"{n[0]}, {n[1]} and {n.Count - 2} others";
    }

    /// <summary>"under an hour", "5 hours", "1.5 days", "12 days".</summary>
    public static string Duration(double hours)
    {
        if (hours < 1) return "under an hour";
        if (hours < 36)
        {
            int h = (int)Math.Round(hours);
            return h == 1 ? "1 hour" : $"{h} hours";
        }
        double days = hours / 24;
        if (days >= 10) return $"{Math.Round(days).ToString("0", Inv)} days";
        double half = Math.Round(days * 2) / 2;
        return $"{half.ToString("0.#", Inv)} days";
    }

    /// <summary>"8 m" under 100 m, "150 m" (to 10 m) under a kilometre, else "2.3 km". World units are decimetres.</summary>
    public static string Distance(float units)
    {
        float m = units / 10;
        if (m < 99.5f) return Math.Max(1, MathF.Round(m)).ToString("0", Inv) + " m";
        if (m < 995) return (MathF.Round(m / 10) * 10).ToString("0", Inv) + " m";
        return (m / 1000).ToString("0.0", Inv) + " km";
    }

    static readonly string[] Points = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];

    /// <summary>The compass point from one place to another, as the world map shows it (+X east, +Z south).</summary>
    public static string Direction(Vector3 from, Vector3 to)
    {
        double east = to.X - from.X, north = -(to.Z - from.Z);
        if (Math.Abs(east) < 1e-3 && Math.Abs(north) < 1e-3) return "here";
        double angle = Math.Atan2(east, north) * 180 / Math.PI;          // 0 north, clockwise
        int i = (int)Math.Round(((angle % 360) + 360) % 360 / 45) % 8;
        return Points[i];
    }

    public static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    // ---- messages ----

    /// <summary>A rock ran dry and its miners moved: "Iron rock mined out. Beep moved to the next one, 14 m away."</summary>
    public static string MovedOn(int resource, IReadOnlyList<(string Name, float Units)> moved, IReadOnlyList<string> stopped)
    {
        string text = $"{Capital(Thing(resource, true))} mined out. ";
        var names = moved.Select(m => m.Name).ToList();
        bool one = moved.Select(m => m.Units).Distinct().Count() == 1;
        text += one ? $"{Names(names)} moved to the next one, {Distance(moved[0].Units)} away."
            : $"{Names(names)} moved to other {Resource(resource)} rocks nearby.";
        if (stopped.Count > 0) text += $" {Names(stopped)} stopped: the other rocks nearby have no free place.";
        return text;
    }

    /// <summary>
    /// A rock ran dry and nobody could move: what is nearest, and when this one has ore again. <paramref name="range"/>: how far the miners looked (world
    /// units). <paramref name="nearest"/>: distance and direction of the nearest rock of the same ore with ore among the placed ones, and whether it is inside
    /// one of the player's outposts (null: not asked); null for none.
    /// </summary>
    public static string NoWhereToGo(int resource, IReadOnlyList<string> stopped, bool moveOn, float range, (float Units, string Direction, bool? Inside)? nearest,
        double hoursToReopen)
    {
        string ore = Resource(resource);
        string text = $"{Capital(Thing(resource, true))} mined out. ";
        if (!moveOn) text += $"{Names(stopped)} stopped. ";
        else if (nearest is { } n)
            text += $"No {ore} rock within {Distance(range)} has ore; the nearest one that does is {Distance(n.Units)} {n.Direction}"
                + $"{(n.Inside == false ? " (outside your outposts)" : "")}. ";
        else text += $"No other {ore} rock with ore is known nearby. ";
        return text + $"This one has ore again in about {Duration(hoursToReopen)}.";
    }

    /// <summary>A rock ran dry; the rocks nearby that have ore have an enemy standing near them (Keep away from enemies).</summary>
    public static string EnemiesNear(int resource, IReadOnlyList<string> stopped, float distance, double hoursToReopen) =>
        $"{Capital(Thing(resource, true))} mined out. {Names(stopped)} stopped: there are enemies within {Distance(distance)} of the other "
        + $"{Resource(resource)} rocks nearby that have ore. Those with a job here move on once it is safe. This one has ore again in about {Duration(hoursToReopen)}.";

    /// <summary>A rock ran dry; the rocks nearby that have ore are outside the player's outposts (Only rocks inside your outposts).</summary>
    public static string OnlyOutside(int resource, IReadOnlyList<string> stopped, (float Units, string Direction)? nearestOutside, double hoursToReopen) =>
        $"{Capital(Thing(resource, true))} mined out. {Names(stopped)} stopped: no {Resource(resource)} rock inside your outposts has ore"
        + (nearestOutside is { } n ? $"; the nearest one outside is {Distance(n.Units)} {n.Direction}. " : ". ")
        + $"This one has ore again in about {Duration(hoursToReopen)}.";

    /// <summary>Miners who had stopped at a dry rock, with their jobs waiting on it, moved to a rock that now has ore and room (or is safe again).</summary>
    public static string BackToWork(int resource, IReadOnlyList<(string Name, float Units)> moved)
    {
        var names = moved.Select(m => m.Name).ToList();
        bool one = moved.Select(m => m.Units).Distinct().Count() == 1;
        return one ? $"{Names(names)} went back to mining: {Article(Resource(resource))} {Resource(resource)} rock {Distance(moved[0].Units)} from the dry one has ore and room."
            : $"{Names(names)} went back to mining at other {Resource(resource)} rocks near the dry one.";
    }

    /// <summary>A rock ran dry; the rocks nearby with ore have no free place for its miners.</summary>
    public static string NoFreePlace(int resource, IReadOnlyList<string> stopped, double hoursToReopen) =>
        $"{Capital(Thing(resource, true))} mined out. {Names(stopped)} stopped: the {Resource(resource)} rocks nearby that have ore have no free place. "
        + $"This one has ore again in about {Duration(hoursToReopen)}.";

    /// <summary>A built mine ran dry.</summary>
    public static string MineDry(int resource, double hoursToReopen) =>
        $"{Capital(Thing(resource, false))} ran dry. It has ore again in about {Duration(hoursToReopen)}.";

    /// <summary>A rock its miners had to leave has refilled enough to be worked.</summary>
    public static string HasOreAgain(int resource, bool natural, string miners, bool jobsReturn) =>
        $"The {Thing(resource, natural)} {(miners.Length > 0 ? miners : "you")} mined out has ore again."
        + (jobsReturn ? " Jobs there run again." : "");

    /// <summary>
    /// An order to work a mined-out rock: refused, with when it has ore again and where the next rock is (<paramref name="next"/>'s Outside: it is outside
    /// the player's outposts, said only with Only rocks inside your outposts on).
    /// </summary>
    public static string Refused(int resource, bool natural, double hoursToReopen, (float Units, string Direction, bool Outside)? next)
    {
        string text = $"This {Thing(resource, natural)} is mined out. It has ore again in about {Duration(hoursToReopen)}.";
        if (next is { } n) text += $" The nearest {Resource(resource)} rock with ore is {Distance(n.Units)} {n.Direction}{(n.Outside ? ", outside your outposts" : "")}.";
        return text;
    }

    // ---- the panel, the labels and F10 ----

    public static string Amount(double ore, double capacity) =>
        $"{Math.Floor(ore + 1e-6).ToString("0", Inv)}/{Math.Round(capacity).ToString("0", Inv)}";

    /// <summary>The Alt label: "Iron 64/80", "Iron: full", "Iron: mined out, 3 days"; " (outside)" after it for a rock outside the outposts.</summary>
    public static string Label(int resource, bool tracked, double ore, double capacity, bool closed, double hoursToReopen, bool outside = false)
    {
        string name = Capital(Resource(resource));
        string text = !tracked ? $"{name}: full" : closed ? $"{name}: mined out, {Duration(hoursToReopen)}" : $"{name} {Amount(ore, capacity)}";
        return outside ? text + " (outside)" : text;
    }

    /// <summary>The panel line's tooltip.</summary>
    public static string PanelTip(Options o, double ore, double capacity, bool closed, double hoursToReopen, double hoursToFull, double restLeft)
    {
        double perDay = capacity / Math.Max(0.1, o.RefillDays);
        string refill = $"It refills about {perDay.ToString("0.#", Inv)} ore a day"
            + (o.RefillWhileMined ? "." : ", starting half a day after the last ore was taken.");
        if (closed)
            return $"Mined out. It can be worked again at {Math.Max(1, Math.Ceiling(DepositMath.ReopenShare(o, capacity) * capacity)).ToString("0", Inv)} ore, "
                + $"in about {Duration(hoursToReopen)}. {refill}";
        if (hoursToFull <= 0) return $"Full. {refill}";
        string wait = restLeft > 0 ? $" Refilling starts in {Duration(restLeft)}." : "";
        return $"{refill}{wait} Full again in about {Duration(hoursToFull)} if left alone.";
    }
}
