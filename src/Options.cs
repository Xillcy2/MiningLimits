using Meitou.Modding;

namespace MiningLimits;

/// <summary>
/// The settings as the mod reads them: one immutable copy, replaced as a whole when the player changes a setting (window thread), so a reader never sees
/// half a change. The tick system copies <see cref="Current"/> once a tick in its serial Inputs step and the simulation reads that copy.
/// </summary>
public sealed record Options
{
    internal static volatile Options Current = new();

    /// <summary>Ore a rock holds at 100% richness (see <see cref="RicherRocksHoldMore"/>).</summary>
    public int OrePerRock { get; init; } = 100;

    /// <summary>Game days for an empty rock to fill up again.</summary>
    public double RefillDays { get; init; } = 10;

    /// <summary>A mined-out rock opens again at this share of full (0: as soon as it holds one ore).</summary>
    public int ReopenPercent { get; init; } = 25;

    /// <summary>Off: a rock starts refilling <see cref="Rules.RestHours"/> after the last ore was taken. On: it refills all the time.</summary>
    public bool RefillWhileMined { get; init; }

    /// <summary>A rock holds <see cref="OrePerRock"/> x its richness (the panel's Iron Quality), between a quarter and three times.</summary>
    public bool RicherRocksHoldMore { get; init; } = true;

    /// <summary>When a rock runs dry its miners take the nearest rock of the same ore within <see cref="MoveRange"/> that has ore and room.</summary>
    public bool MoveOn { get; init; } = true;

    /// <summary>How far (metres, on the ground) a dry rock's miners look for the next rock.</summary>
    public int MoveRange { get; init; } = Rules.DefaultMoveRange;

    /// <summary>Miners move only to rocks inside one of the player's outposts (<see cref="Outposts"/>); otherwise they stop.</summary>
    public bool OnlyInsideOutposts { get; init; }

    /// <summary>Miners don't move to a rock with an enemy standing within this many metres of it (0: off).</summary>
    public int EnemyDistance { get; init; } = Rules.DefaultEnemyDistance;

    public bool Messages { get; init; } = true;

    /// <summary>While Alt (the game's Highlight key) is held, rocks near the camera show the ore they have left.</summary>
    public bool OreLabels { get; init; } = true;

    /// <summary>A bar over each of the player's miners shows how much ore their rock has left (the game's floating task bar).</summary>
    public bool OreBars { get; init; } = true;

    public bool NaturalRocks { get; init; } = true;
    public bool BuiltMines { get; init; }
    public bool Iron { get; init; } = true;
    public bool Copper { get; init; } = true;
    public bool Carbon { get; init; } = true;
    public bool Stone { get; init; }

    /// <summary><see cref="MoveRange"/> in world units (decimetres).</summary>
    public float MoveRangeUnits => Math.Clamp(MoveRange, Rules.MinMoveRange, Rules.MaxMoveRange) * 10f;

    /// <summary><see cref="EnemyDistance"/> in world units (decimetres); 0 when off.</summary>
    public float EnemyDistanceUnits => Math.Clamp(EnemyDistance, 0, Rules.MaxEnemyDistance) * 10f;

    /// <summary>Whether a resource (MachineData.Resource: 1 iron, 2 stone, 3 copper, 4 carbon) runs out.</summary>
    public bool Limits(int resource) => resource switch { 1 => Iron, 2 => Stone, 3 => Copper, 4 => Carbon, _ => false };

    /// <summary>For the log.</summary>
    public string Describe()
    {
        var kinds = new[] { (Iron, "iron"), (Copper, "copper"), (Carbon, "carbon"), (Stone, "stone") }.Where(k => k.Item1).Select(k => k.Item2).ToList();
        string where = NaturalRocks && BuiltMines ? "rocks and built mines" : NaturalRocks ? "rocks" : BuiltMines ? "built mines" : "nothing";
        string move = !MoveOn ? "off"
            : $"within {Words.Distance(MoveRangeUnits)}{(OnlyInsideOutposts ? ", inside outposts only" : "")}"
              + (EnemyDistance > 0 ? $", not within {Words.Distance(EnemyDistanceUnits)} of enemies" : ", enemies ignored");
        return $"{OrePerRock} ore per rock{(RicherRocksHoldMore ? " (x richness)" : "")}, full again in {RefillDays:0.#} days"
            + $"{(RefillWhileMined ? " (also while mined)" : " (once left alone)")}, reopens at {ReopenPercent}%; {where}; "
            + $"{(kinds.Count > 0 ? string.Join(", ", kinds) : "no resources")}; move on {move}, messages {Words.OnOff(Messages)}, "
            + $"Alt labels {Words.OnOff(OreLabels)}, ore bars {Words.OnOff(OreBars)}";
    }
}

/// <summary>
/// Mining Limits' group on the game's Settings &gt; Mod settings page (<c>ModContext.AddSettings</c>), with its sections and the rows that hide while
/// Miners move to the next rock is off. The game sets these on the window thread and keeps the player's values in meitou.user.json under the PROPERTY
/// NAME: renaming one loses the player's value. The rows show in the order declared here.
/// </summary>
public sealed class SettingsPage
{
    /// <summary>The sections (the rows above the first stand in the mod's own group).</summary>
    public const string Miners = "When a rock runs dry", Display = "Messages and labels", WhatRunsOut = "What runs out";

    [Setting("Ore per rock", Min = 10, Max = 2000, Step = 10,
        Hint = "How much ore a rock holds at 100% richness. Rocks already mined keep their share when you change it.")]
    public int OrePerRock { get; set; } = 100;

    [Setting("Refill time (days)", Min = 0.5, Max = 60, Step = 0.5, Hint = "Game days for an empty rock to fill up again.")]
    public double RefillDays { get; set; } = 10;

    [Setting("Reopens at (% full)", Min = 0, Max = 100, Step = 5,
        Hint = "A mined-out rock can be worked again once it has refilled this far. 0: as soon as it holds one ore (miners then come back for every single ore).")]
    public int ReopenPercent { get; set; } = 25;

    [Setting("Refills while being mined",
        Hint = "Off: a rock starts refilling half a day after the last ore was taken, so even one miner empties it. On: it refills all the time.")]
    public bool RefillWhileMined { get; set; }

    [Setting("Richer rocks hold more", Hint = "A rock holds the amount above times its quality (Iron Quality 80: 80%), from a quarter to three times.")]
    public bool RicherRocksHoldMore { get; set; } = true;

    [Setting("Miners move to the next rock", SubGroup = Miners,
        Hint = "When a rock runs dry, its miners (orders and jobs) take the nearest rock of the same ore that has ore and a free place. Off: they stop.")]
    public bool MoveOn { get; set; } = true;

    [Setting("Look for the next rock within (m)", Min = Rules.MinMoveRange, Max = Rules.MaxMoveRange, Step = 25, SubGroup = Miners, VisibleWhen = nameof(MoveRowsShown),
        Hint = "How far from the dry rock its miners look for the next one. Further means a longer walk through open ground.")]
    public int MoveRange { get; set; } = Rules.DefaultMoveRange;

    [Setting("Only rocks inside your outposts", SubGroup = Miners, VisibleWhen = nameof(MoveRowsShown),
        Hint = "Miners only move to rocks inside one of your outposts: inside its walls when walls go round it, else within the outpost's area. "
            + "With no such rock with ore they stop and wait for theirs to refill.")]
    public bool OnlyInsideOutposts { get; set; }

    [Setting("Keep away from enemies (m)", Min = 0, Max = Rules.MaxEnemyDistance, Step = 10, SubGroup = Miners, VisibleWhen = nameof(MoveRowsShown),
        Hint = "Miners don't move to a rock with an enemy standing this close to it (fogmen, raiders, hostile animals). 0: off.")]
    public int EnemyDistance { get; set; } = Rules.DefaultEnemyDistance;

    [Setting("Messages", SubGroup = Display,
        Hint = "A message when a rock runs dry (who moved where, or why they stopped) and when one you had to leave has ore again.")]
    public bool Messages { get; set; } = true;

    [Setting("Ore labels with Alt", SubGroup = Display,
        Hint = "While Alt is held, rocks near the camera show how much ore they have left, as the game labels items on the ground.")]
    public bool OreLabels { get; set; } = true;

    [Setting("Ore bar over miners", SubGroup = Display, Hint = "A bar over each of your miners shows how much ore their rock has left.")]
    public bool OreBars { get; set; } = true;

    [Setting("Natural rocks", SubGroup = WhatRunsOut, Hint = "Limit the iron, copper and stone rocks found in the world.")]
    public bool NaturalRocks { get; set; } = true;

    [Setting("Built mines", SubGroup = WhatRunsOut,
        Hint = "Also limit the mines you build on resource spots (yours only: towns' mines never run dry). A rebuilt mine keeps the spot's ore.")]
    public bool BuiltMines { get; set; }

    [Setting("Iron runs out", SubGroup = WhatRunsOut)] public bool Iron { get; set; } = true;
    [Setting("Copper runs out", SubGroup = WhatRunsOut)] public bool Copper { get; set; } = true;
    [Setting("Carbon runs out", SubGroup = WhatRunsOut, Hint = "Carbon comes from built mines only.")] public bool Carbon { get; set; } = true;
    [Setting("Stone runs out", SubGroup = WhatRunsOut)] public bool Stone { get; set; }

    /// <summary>The rows about where miners move are shown while they move at all.</summary>
    public bool MoveRowsShown => MoveOn;

    public Options ToOptions() => new()
    {
        OrePerRock = OrePerRock, RefillDays = RefillDays, ReopenPercent = ReopenPercent, RefillWhileMined = RefillWhileMined,
        RicherRocksHoldMore = RicherRocksHoldMore, MoveOn = MoveOn, MoveRange = MoveRange, OnlyInsideOutposts = OnlyInsideOutposts,
        EnemyDistance = EnemyDistance, Messages = Messages, OreLabels = OreLabels, OreBars = OreBars, NaturalRocks = NaturalRocks, BuiltMines = BuiltMines,
        Iron = Iron, Copper = Copper, Carbon = Carbon, Stone = Stone,
    };

    /// <summary>
    /// Registers the page (the game sets the player's saved values before AddSettings returns) and keeps <see cref="Options.Current"/> in step with it;
    /// the settings to start with. Should the game refuse the page, the defaults (and a log line). <paramref name="how"/> is for the ready line.
    /// </summary>
    public static Options Register(ModContext c, out string how)
    {
        var page = new SettingsPage();
        try
        {
            c.AddSettings(page).Changed += _ => Changed(page);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            c.LogError($"the Mod settings page refused the settings ({e.Message}): using the defaults");
            how = "default settings (the Mod settings page refused them)";
            return new Options();
        }
        how = "settings on the Mod settings page";
        return page.ToOptions();
    }

    static void Changed(SettingsPage page)
    {
        Options.Current = page.ToOptions();
        MiningLimitsMod.Log($"settings changed: {Options.Current.Describe()}");
    }
}
