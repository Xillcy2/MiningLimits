using MiningLimits;

namespace MiningLimits.Tests;

public class DepositMathTests
{
    static readonly Options Plain = new() { OrePerRock = 100, RefillDays = 10, ReopenPercent = 25, RicherRocksHoldMore = false };

    static Deposit Rock(double fill = 1, double at = 0, double lastMined = double.NaN, float yield = 1, bool closed = false) =>
        new() { Key = "natural:r@0,0,0", Site = "natural:r@0,0,0", Resource = 1, Natural = true, Fill = fill, AtHours = at, LastMined = lastMined, Yield = yield, Closed = closed };

    [Fact]
    public void Richness_scales_the_size_within_a_quarter_and_three_times()
    {
        var o = Plain with { RicherRocksHoldMore = true };
        Assert.Equal(80, DepositMath.Capacity(o, 0.8f), 4);
        Assert.Equal(25, DepositMath.Capacity(o, 0.1f), 6);     // floor
        Assert.Equal(300, DepositMath.Capacity(o, 5f), 6);      // ceiling
        Assert.Equal(100, DepositMath.Capacity(o, float.NaN), 6);
        Assert.Equal(100, DepositMath.Capacity(Plain, 0.1f), 6);
    }

    [Fact]
    public void A_rock_refills_only_half_a_day_after_the_last_ore_unless_set_to_refill_while_mined()
    {
        var d = Rock(fill: 0.5, at: 100, lastMined: 100);
        Assert.Equal(0.5, DepositMath.FillAt(Plain, d, 100 + Rules.RestHours), 9);           // resting
        Assert.Equal(0.5 + 24.0 / 240, DepositMath.FillAt(Plain, d, 100 + Rules.RestHours + 24), 9);
        var always = Plain with { RefillWhileMined = true };
        Assert.Equal(0.5 + 12.0 / 240, DepositMath.FillAt(always, d, 112), 9);
        Assert.Equal(1, DepositMath.FillAt(Plain, d, 10_000), 9);                             // capped at full
    }

    [Fact]
    public void Advancing_keeps_the_rest_rule()
    {
        var d = Rock(fill: 0.5, at: 100, lastMined: 100);
        DepositMath.Advance(Plain, d, 106);          // half way through the rest: nothing gained, clock moves
        Assert.Equal((0.5, 106.0), (d.Fill, d.AtHours));
        Assert.Equal(0.5 + 24.0 / 240, DepositMath.FillAt(Plain, d, 136), 9);
    }

    [Fact]
    public void Taking_the_last_ore_closes_the_rock_until_a_quarter_refills()
    {
        var d = Rock(fill: 1.5 / 100, at: 0);
        Assert.False(DepositMath.Take(Plain, d, 0, 0));
        Assert.True(DepositMath.Take(Plain, d, 1, 1));            // 0.5 ore left: below one
        Assert.True(d.Closed);
        Assert.False(DepositMath.Workable(Plain, d, 1));
        double open = DepositMath.HoursToReopen(Plain, d, 1);
        Assert.Equal(Rules.RestHours + (0.25 - 0.005) * 240, open, 6);
        Assert.True(DepositMath.ClosedAt(Plain, d, 1 + open - 0.01));
        Assert.False(DepositMath.ClosedAt(Plain, d, 1 + open + 0.01));
        Assert.False(DepositMath.Reopen(Plain, d, 1 + open - 0.01));
        Assert.True(DepositMath.Reopen(Plain, d, 1 + open + 0.01));
        Assert.False(d.Closed);
        Assert.True(DepositMath.Workable(Plain, d, 1 + open + 0.01));
    }

    [Fact]
    public void Reopening_at_zero_means_one_ore()
    {
        var o = Plain with { ReopenPercent = 0 };
        var d = Rock(fill: 0, at: 0, lastMined: 0, closed: true);
        Assert.Equal(Rules.RestHours + 0.01 * 240, DepositMath.HoursToReopen(o, d, 0), 6);
    }

    [Fact]
    public void A_full_idle_rock_is_forgotten_but_not_a_resting_or_closed_one()
    {
        Assert.True(DepositMath.Forgettable(Plain, Rock(), 0));
        Assert.False(DepositMath.Forgettable(Plain, Rock(fill: 1, at: 10, lastMined: 10), 15));     // still resting
        Assert.True(DepositMath.Forgettable(Plain, Rock(fill: 1, at: 10, lastMined: 10), 23));
        Assert.False(DepositMath.Forgettable(Plain, Rock(fill: 0.9), 0));
    }

    [Fact]
    public void A_changed_ore_per_rock_keeps_each_rocks_share()
    {
        var d = Rock(fill: 0.4);
        Assert.Equal(40, DepositMath.OreAt(Plain, d, 0), 6);
        Assert.Equal(200, DepositMath.OreAt(Plain with { OrePerRock = 500 }, d, 0), 6);
    }

    [Fact]
    public void Hours_until_full_counts_the_rest_first()
    {
        var d = Rock(fill: 0.5, at: 0, lastMined: 0);
        Assert.Equal(12 + 120, DepositMath.HoursUntil(Plain, d, 0, 1), 6);
        Assert.Equal(0, DepositMath.HoursUntil(Plain, Rock(), 0, 1));
    }
}
