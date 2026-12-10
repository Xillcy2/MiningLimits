using System.Numerics;
using System.Reflection;
using Meitou.Modding;
using MiningLimits;

namespace MiningLimits.Tests;

public class GeometryTests
{
    [Fact]
    public void The_hull_drops_inner_and_collinear_points()
    {
        var hull = Geometry.Hull([new(0, 0), new(10, 0), new(5, 0), new(10, 10), new(0, 10), new(5, 5), new(0, 5)]);
        Assert.Equal(4, hull.Length);
        Assert.Equal(new HashSet<Vector2> { new(0, 0), new(10, 0), new(10, 10), new(0, 10) }, hull.ToHashSet());
    }

    [Fact]
    public void A_line_or_a_dot_is_no_ring()
    {
        Assert.True(Geometry.Hull([new(0, 0), new(10, 0), new(20, 0)]).Length < 3);
        Assert.True(Geometry.Hull([new(3, 3), new(3, 3), new(3, 3)]).Length < 3);
        Assert.False(Geometry.InHull([new(0, 0), new(10, 0)], new(5, 0), 100));
    }

    [Theory]
    [InlineData(5, 5, 0, true)]
    [InlineData(10, 5, 0, true)]        // on the edge
    [InlineData(10.5f, 5, 0, false)]
    [InlineData(10.5f, 5, 1, true)]     // within the margin
    [InlineData(12, 5, 1, false)]
    [InlineData(-1, -1, 1, true)]       // corner: the margin squares the corners off (each wall line moves out), it does not round them
    [InlineData(-1.5f, -1.5f, 1, false)]
    public void Inside_the_hull_with_a_margin(float x, float y, float margin, bool inside)
    {
        var hull = Geometry.Hull([new(0, 0), new(10, 0), new(10, 10), new(0, 10)]);
        Assert.Equal(inside, Geometry.InHull(hull, new Vector2(x, y), margin));
    }

    [Fact]
    public void An_outpost_is_its_walls_when_they_go_round_it_else_its_radius()
    {
        var walls = Geometry.Hull([new(-100, -100), new(100, -100), new(100, 100), new(-100, 100)]);
        var walled = new OutpostArea("Walled", Vector2.Zero, 1250, walls);
        Assert.True(walled.Contains(new Vector3(90, 50, 90)));
        Assert.True(walled.Contains(new Vector3(100 + Rules.WallMargin - 1, 0, 0)));        // just outside the line through the pieces: still in
        Assert.False(walled.Contains(new Vector3(100 + Rules.WallMargin + 1, 0, 0)));       // outside the walls, though well inside the radius
        var open = new OutpostArea("Open", Vector2.Zero, 1250, null);
        Assert.True(open.Contains(new Vector3(1200, 0, 0)));
        Assert.False(open.Contains(new Vector3(1000, 0, 1000)));
        Assert.True(Outposts.Inside([walled, open with { Centre = new Vector2(5000, 0) }], new Vector3(5600, 0, 0)));
        Assert.False(Outposts.Inside([], new Vector3(0, 0, 0)));
    }

    [Fact]
    public void Enemies_count_only_close_by_and_only_when_switched_on()
    {
        Vector2[] enemies = [new(100, 100)];
        Assert.True(Enemies.Near(enemies, new Vector3(100, 5, 600), 500));
        Assert.False(Enemies.Near(enemies, new Vector3(100, 5, 601), 500));
        Assert.False(Enemies.Near(enemies, new Vector3(100, 5, 100), 0));
        Assert.False(Enemies.Near([], new Vector3(100, 5, 100), 500));
    }
}

public class SettingsLayoutTests
{
    static List<PropertyInfo> Marked() => [.. typeof(SettingsPage).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetCustomAttribute<SettingAttribute>() is not null).OrderBy(p => p.MetadataToken)];

    [Fact]
    public void Every_setting_keeps_its_id_and_maps_to_the_option_of_its_name()
    {
        // The game keeps the player's values under these property names: renaming one loses the player's choice.
        string[] ids = ["OrePerRock", "RefillDays", "ReopenPercent", "RefillWhileMined", "RicherRocksHoldMore", "MoveOn", "MoveRange", "OnlyInsideOutposts",
            "EnemyDistance", "Messages", "OreLabels", "OreBars", "NaturalRocks", "BuiltMines", "Iron", "Copper", "Carbon", "Stone"];
        Assert.Equal(ids, Marked().Select(p => p.Name));
        foreach (var p in Marked())
        {
            Assert.True(p.CanRead && p.CanWrite, p.Name);
            Assert.Equal(p.PropertyType, typeof(Options).GetProperty(p.Name)?.PropertyType);
        }
        Assert.Equal(ids.Order(), typeof(SettingsPage).GetProperties().Where(p => p.CanWrite).Select(p => p.Name).Order());
    }

    [Fact]
    public void The_sections_and_the_rows_that_hide()
    {
        var rows = Marked().Select(p => (p.Name, About: p.GetCustomAttribute<SettingAttribute>()!)).ToList();
        Assert.All(rows.Take(5), r => Assert.Equal("", r.About.SubGroup));
        Assert.All(rows.Skip(5).Take(4), r => Assert.Equal(SettingsPage.Miners, r.About.SubGroup));
        Assert.All(rows.Skip(9).Take(3), r => Assert.Equal(SettingsPage.Display, r.About.SubGroup));
        Assert.All(rows.Skip(12), r => Assert.Equal(SettingsPage.WhatRunsOut, r.About.SubGroup));
        Assert.Equal(["MoveRange", "OnlyInsideOutposts", "EnemyDistance"], rows.Where(r => r.About.VisibleWhen.Length > 0).Select(r => r.Name));
        foreach (var (name, about) in rows.Where(r => r.About.VisibleWhen.Length > 0))
        {
            var p = typeof(SettingsPage).GetProperty(about.VisibleWhen);
            Assert.True(p is { PropertyType: var t, GetMethod.IsPublic: true } && t == typeof(bool), $"{name}: {about.VisibleWhen}");
        }
    }

    [Fact]
    public void The_page_forwards_to_the_options()
    {
        var page = new SettingsPage { OnlyInsideOutposts = true, MoveRange = 75, EnemyDistance = 0 };
        var o = page.ToOptions();
        Assert.Equal((true, 75, 0), (o.OnlyInsideOutposts, o.MoveRange, o.EnemyDistance));
        Assert.True(page.MoveRowsShown);
        page.MoveOn = false;
        Assert.False(page.MoveRowsShown);
    }

    [Fact]
    public void The_distances_are_kept_in_range()
    {
        Assert.Equal(Rules.MaxMoveRange * 10f, new Options { MoveRange = 9999 }.MoveRangeUnits);
        Assert.Equal(0f, new Options { EnemyDistance = -5 }.EnemyDistanceUnits);
        Assert.Equal(1500f, new Options().MoveRangeUnits);
        Assert.Equal(500f, new Options().EnemyDistanceUnits);
    }
}
