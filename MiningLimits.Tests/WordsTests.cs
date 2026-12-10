using System.Numerics;
using MiningLimits;

namespace MiningLimits.Tests;

public class WordsTests
{
    [Theory]
    [InlineData(0.4, "under an hour")]
    [InlineData(1.2, "1 hour")]
    [InlineData(5.4, "5 hours")]
    [InlineData(35, "35 hours")]
    [InlineData(36, "1.5 days")]
    [InlineData(70.8, "3 days")]
    [InlineData(84, "3.5 days")]
    [InlineData(250, "10 days")]
    public void Durations_read_naturally(double hours, string text) => Assert.Equal(text, Words.Duration(hours));

    [Theory]
    [InlineData(140f, "14 m")]
    [InlineData(4f, "1 m")]
    [InlineData(1480f, "150 m")]
    [InlineData(6400f, "640 m")]
    [InlineData(23000f, "2.3 km")]
    public void Distances_are_in_metres(float units, string text) => Assert.Equal(text, Words.Distance(units));

    [Theory]
    [InlineData(0, -10, "north")]
    [InlineData(10, -10, "north-east")]
    [InlineData(10, 0, "east")]
    [InlineData(0, 10, "south")]
    [InlineData(-10, 10, "south-west")]
    [InlineData(-10, 0, "west")]
    public void Directions_follow_the_map(float east, float z, string text) => Assert.Equal(text, Words.Direction(Vector3.Zero, new Vector3(east, 0, z)));

    [Fact]
    public void Names_are_listed_and_shortened()
    {
        Assert.Equal("Beep", Words.Names(["Beep"]));
        Assert.Equal("Beep and Ruka", Words.Names(["Beep", "Ruka"]));
        Assert.Equal("Beep, Ruka and Ana", Words.Names(["Beep", "Ruka", "Ana"]));
        Assert.Equal("Beep, Ruka and 3 others", Words.Names(["Beep", "Ruka", "Ana", "Bo", "Cy"]));
        Assert.Equal("your miners", Words.Names([]));
    }

    [Fact]
    public void Messages_say_who_moved_where()
    {
        Assert.Equal("Iron rock mined out. Beep moved to the next one, 14 m away.", Words.MovedOn(1, [("Beep", 140f)], []));
        Assert.Equal("Copper rock mined out. Beep and Ruka moved to other copper rocks nearby. Ana stopped: the other rocks nearby have no free place.",
            Words.MovedOn(3, [("Beep", 140f), ("Ruka", 300f)], ["Ana"]));
        Assert.Equal("Iron rock mined out. No iron rock within 150 m has ore; the nearest one that does is 640 m north-east. This one has ore again in about 3 days.",
            Words.NoWhereToGo(1, ["Beep"], moveOn: true, 1500f, (6400f, "north-east", null), 70.8));
        Assert.Equal("Iron rock mined out. Beep stopped. This one has ore again in about 3 days.", Words.NoWhereToGo(1, ["Beep"], moveOn: false, 0, null, 70.8));
        Assert.Equal("This iron rock is mined out. It has ore again in about 5 hours. The nearest iron rock with ore is 14 m east.",
            Words.Refused(1, true, 5, (140f, "east", false)));
        Assert.Equal("The iron rock Beep mined out has ore again. Jobs there run again.", Words.HasOreAgain(1, true, "Beep", jobsReturn: true));
        Assert.Equal("Iron rock mined out. Beep stopped: the iron rocks nearby that have ore have no free place. This one has ore again in about 3 days.",
            Words.NoFreePlace(1, ["Beep"], 70.8));
    }

    [Fact]
    public void Messages_say_why_miners_stopped_and_when_they_went_back()
    {
        Assert.Equal("Iron rock mined out. No iron rock within 300 m has ore; the nearest one that does is 640 m north-east (outside your outposts). "
            + "This one has ore again in about 3 days.", Words.NoWhereToGo(1, ["Beep"], moveOn: true, 3000f, (6400f, "north-east", false), 70.8));
        Assert.Equal("Iron rock mined out. No iron rock within 150 m has ore; the nearest one that does is 640 m north-east. This one has ore again in about 3 days.",
            Words.NoWhereToGo(1, ["Beep"], moveOn: true, 1500f, (6400f, "north-east", true), 70.8));
        Assert.Equal("Iron rock mined out. Beep stopped: there are enemies within 50 m of the other iron rocks nearby that have ore. Those with a job here move on "
            + "once it is safe. This one has ore again in about 3 days.", Words.EnemiesNear(1, ["Beep"], 500f, 70.8));
        Assert.Equal("Copper rock mined out. Beep and Ruka stopped: no copper rock inside your outposts has ore; the nearest one outside is 14 m east. "
            + "This one has ore again in about 3 days.", Words.OnlyOutside(3, ["Beep", "Ruka"], (140f, "east"), 70.8));
        Assert.Equal("Iron rock mined out. Beep stopped: no iron rock inside your outposts has ore. This one has ore again in about 3 days.",
            Words.OnlyOutside(1, ["Beep"], null, 70.8));
        Assert.Equal("Beep went back to mining: an iron rock 14 m from the dry one has ore and room.", Words.BackToWork(1, [("Beep", 140f)]));
        Assert.Equal("Beep went back to mining: a copper rock 9 m from the dry one has ore and room.", Words.BackToWork(3, [("Beep", 90f)]));
        Assert.Equal("Beep and Ruka went back to mining at other iron rocks near the dry one.", Words.BackToWork(1, [("Beep", 90f), ("Ruka", 140f)]));
        Assert.Equal("This iron rock is mined out. It has ore again in about 5 hours. The nearest iron rock with ore is 14 m east, outside your outposts.",
            Words.Refused(1, true, 5, (140f, "east", true)));
    }

    [Fact]
    public void Labels_and_amounts()
    {
        Assert.Equal("Iron 64/80", Words.Label(1, tracked: true, 64.9, 80, closed: false, 0));
        Assert.Equal("Copper: full", Words.Label(3, tracked: false, 0, 0, closed: false, 0));
        Assert.Equal("Iron: mined out, 3 days", Words.Label(1, tracked: true, 0, 80, closed: true, 70.8));
        Assert.Equal("Iron 64/80 (outside)", Words.Label(1, tracked: true, 64.9, 80, closed: false, 0, outside: true));
    }

    [Fact]
    public void The_messages_use_only_characters_the_game_font_has()
    {
        string all = Words.MovedOn(1, [("Beep", 140f), ("Ruka", 300f)], ["Ana"]) + Words.NoWhereToGo(1, ["Beep"], true, 1500f, (6400f, "north-east", false), 70.8)
            + Words.Refused(1, true, 5, (140f, "east", true)) + Words.HasOreAgain(1, true, "Beep", true) + Words.MineDry(4, 30) + Words.NoFreePlace(3, ["Ana"], 5)
            + Words.EnemiesNear(1, ["Beep"], 500f, 3) + Words.OnlyOutside(3, ["Ana"], (140f, "east"), 3) + Words.BackToWork(1, [("Beep", 90f)])
            + new Options { OnlyInsideOutposts = true }.Describe() + new SettingsPage().GetType().GetProperties()
                .SelectMany(p => p.GetCustomAttributes(typeof(Meitou.Modding.SettingAttribute), false).Cast<Meitou.Modding.SettingAttribute>())
                .Aggregate("", (a, x) => a + x.Label + x.Hint)
            + Words.PanelTip(new Options(), 30, 80, true, 70, 200, 0) + Words.PanelTip(new Options(), 30, 80, false, 0, 200, 5);
        Assert.All(all, ch => Assert.True(ch is >= ' ' and <= '~', $"'{ch}' (U+{(int)ch:X4})"));
    }
}
