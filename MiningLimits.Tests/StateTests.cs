using System.Numerics;
using MiningLimits;

namespace MiningLimits.Tests;

public class SettingsTests
{
    [Fact]
    public void The_page_defaults_to_the_mods_defaults()
    {
        Assert.Equal(new Options(), new SettingsPage().ToOptions());
    }

    [Fact]
    public void Limits_follow_the_resource_switches()
    {
        var o = new Options { Copper = false, Stone = true };
        Assert.Equal((true, true, false, true, false), (o.Limits(1), o.Limits(2), o.Limits(3), o.Limits(4), o.Limits(5)));
    }
}

public class SaveTests
{
    static Deposit Sample(string key, bool natural) => new()
    {
        Key = key, Site = natural ? key : "site-7", Resource = 3, Natural = natural, Position = new Vector3(1, 2, 3), Label = new Vector3(1, 30, 3), Yield = 0.7f,
        Fill = 0.31, AtHours = 120.5, LastMined = 119, Closed = true, Stranded = true, Miners = "Beep and Ruka",
    };

    [Fact]
    public void The_save_data_round_trips_every_field()
    {
        var a = new Deposits(null);
        a.Track(Sample("natural:rock@1,2,3", true));
        a.Track(Sample("mine:site-7", false));
        var bytes = new MemoryStream();
        a.Write(bytes);
        var b = new Deposits(null);
        bytes.Position = 0;
        b.Read(bytes);
        var got = b.All.OrderBy(d => d.Key).ToList();
        Assert.Equal(2, got.Count);
        foreach (var d in got)
        {
            var want = Sample(d.Key, d.Natural);
            Assert.Equal((want.Site, want.Resource, want.Position, want.Label, want.Yield, want.Fill, want.AtHours, want.LastMined, want.Closed, want.Stranded, want.Miners),
                (d.Site, d.Resource, d.Position, d.Label, d.Yield, d.Fill, d.AtHours, d.LastMined, d.Closed, d.Stranded, d.Miners));
        }
        Assert.Same(got.Single(d => !d.Natural), b.OfSite("site-7"));
    }

    [Theory]
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 })]                                   // an older Mining Limits' format (version 1), no deposits
    [InlineData(new byte[] { 1, 0, 0, 0, 1, 0, 0, 0, 3, (byte)'a', (byte)'b', (byte)'c' })]  // version 1 with a deposit
    [InlineData(new byte[] { 9, 0, 0, 0, 0, 0, 0, 0 })]                                   // a format this version does not know
    [InlineData(new byte[] { 2, 0, 0, 0, 5, 0, 0, 0, 1, (byte)'x' })]                       // this format, cut short
    [InlineData(new byte[] { 2, 0 })]
    [InlineData(new byte[0])]
    public void Save_data_in_another_format_or_unreadable_starts_fresh(byte[] data)
    {
        var lines = new List<string>();
        MiningLimitsMod.CheckLog = line => { lock (lines) lines.Add(line); };
        try
        {
            var d = new Deposits(null);
            d.Track(new Deposit { Key = "natural:rock@1,2,3", Site = "natural:rock@1,2,3", Resource = 1, Natural = true, Fill = 0.2 });
            d.Read(new MemoryStream(data));
            Assert.Empty(d.All);
            lock (lines) Assert.Single(lines, l => l.Contains("Mining Limits data") && l.EndsWith("every rock starts full"));     // one line
        }
        finally { MiningLimitsMod.CheckLog = null; }
    }

    [Fact]
    public void A_rebuilt_mine_keeps_the_spots_deposit_but_two_standing_mines_keep_their_own()
    {
        var deps = new Deposits(null);
        deps.Track(new Deposit { Key = "mine:site-7", Site = "site-7", Resource = 1, Natural = false, Position = new Vector3(100, 0, 100), Fill = 0.2 });
        bool standing = true;
        Assert.Null(deps.Find("site-8", 1, new Vector3(150, 0, 160), natural: false, _ => standing));                    // its mine still stands: a mine of its own
        standing = false;                                                                                              // dismantled
        Assert.Same(deps.OfSite("site-7"), deps.Find("site-8", 1, new Vector3(150, 0, 160), natural: false, _ => standing));   // 7.8 m away: the same spot
        Assert.Same(deps.OfSite("site-7"), deps.OfSite("site-8"));
        Assert.Null(deps.Find("site-9", 1, new Vector3(400, 0, 100), natural: false, _ => false));                       // 30 m: another spot
        Assert.Null(deps.Find("site-10", 3, new Vector3(100, 0, 100), natural: false, _ => false));                      // another resource
    }
}
