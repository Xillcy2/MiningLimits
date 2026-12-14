using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Production;

namespace MiningLimits.Patches;

/// <summary>
/// The game's internal interface members the panel line and the Alt labels use, reached by name (internal types of the game). The player interface is split
/// into parts, each its own class held by <c>PlayerInterface</c> (internal lazy properties): the richness and machine lines are <c>ProductionWindows</c>',
/// the Alt labels and HighlightFocus <c>GroundItemPicks</c>', the rocks <c>FurnitureUse</c>'s, EditorOpen <c>CharacterEditorPanel</c>'s. Window thread.
/// </summary>
static class Ui
{
    internal static Type? Interface, HudLine;
    internal static MethodInfo? AddRichnessLine, AddMachineLines, AddItemLabels, Project, Ray, Hidden;
    internal static FieldInfo? HighlightFocus, Painter, Height;
    internal static PropertyInfo? Rocks, EditorOpen, StandardPixels;
    /// <summary>The labels part's interface (its primary constructor parameter, found by type: the compiler names the field).</summary>
    internal static FieldInfo? LabelsPlayer;
    internal static PropertyInfo? Furniture, CharacterEditor;
    /// <summary>The <c>HudLine</c> constructor the panel line is made with.</summary>
    internal static ConstructorInfo? HudLineConstructor;

    internal static void Find()
    {
        var game = typeof(UiPainter).Assembly;
        Interface = game.GetType("Meitou.Game.PlayerInterface");
        if (Interface is null) return;
        HudLine = AccessTools.Inner(Interface, "HudLine");
        var production = game.GetType("Meitou.Game.Ui.ProductionWindows");   // PlayerInterface.Production
        var labels = game.GetType("Meitou.Game.Ui.GroundItemPicks");         // PlayerInterface.GroundItemPicks
        Furniture = AccessTools.Property(Interface, "Furniture");             // internal FurnitureUse
        CharacterEditor = AccessTools.Property(Interface, "CharacterEditor"); // internal CharacterEditorPanel
        if (production is not null && HudLine is not null)
        {
            var lines = typeof(List<>).MakeGenericType(HudLine);
            // internal static AddRichnessLine(RichnessView rich, List<HudLine> stats)
            AddRichnessLine = AccessTools.Method(production, "AddRichnessLine", [typeof(RichnessView), lines]);
            // internal AddMachineLines(MachineSnapshot m, List<HudLine> stats, List<HudLine> extended, ref string status, ref bool bad, RichnessView? rich,
            // TurretPanelView? gun, bool own)
            AddMachineLines = AccessTools.Method(production, "AddMachineLines", [typeof(MachineSnapshot), lines, lines, typeof(string).MakeByRefType(),
                typeof(bool).MakeByRefType(), typeof(RichnessView?), typeof(TurretPanelView?), typeof(bool)]);
            // HudLine(string Label, string Value, string LabelColour, string ValueColour, string Tooltip, string Action, float ButtonWidth,
            // IReadOnlyList<(string, string)> TooltipRows)
            HudLineConstructor = AccessTools.Constructor(HudLine, [typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string),
                typeof(float), typeof(IReadOnlyList<(string, string)>)]);
        }
        AddItemLabels = labels is null ? null : AccessTools.Method(labels, "AddItemLabels", [typeof(List<UiControl>)]);
        HighlightFocus = labels is null ? null : AccessTools.Field(labels, "HighlightFocus");   // public Vector3?: the camera's focus while Alt is held
        LabelsPlayer = labels?.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault(f => f.FieldType == Interface);
        Project = AccessTools.Method(Interface, "Project", [typeof(Vector3)]);
        Ray = AccessTools.Method(Interface, "Ray", [typeof(Vector2)]);
        Hidden = AccessTools.Method(Interface, "Hidden", [typeof((Vector3, Vector3)), typeof(float), typeof(bool)]);   // internal: behind a building (its bool drawn = false)
        Painter = AccessTools.Field(Interface, "UiPainter");                  // internal
        Height = AccessTools.Field(Interface, "Height");
        StandardPixels = AccessTools.Property(Interface, "StandardPixels") is { PropertyType: var pixels } sp && pixels == typeof(float) ? sp : null;   // internal
        Rocks = Furniture is null ? null : AccessTools.Property(Furniture.PropertyType, "Rocks");                   // public Func<IResourceNodes?>
        EditorOpen = CharacterEditor is null ? null : AccessTools.Property(CharacterEditor.PropertyType, "EditorOpen");
    }

    /// <summary>A stats line (the panel's internal <c>HudLine</c>): label, value, their colours and a tooltip; the other fields their defaults.</summary>
    internal static object? Line(string label, string value, string? labelColour, string? valueColour, string? tooltip)
    {
        if (HudLineConstructor is not { } make) return null;
        var given = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Label"] = label, ["Value"] = value, ["LabelColour"] = labelColour, ["ValueColour"] = valueColour, ["Tooltip"] = tooltip,
        };
        var args = make.GetParameters().Select(p => given.TryGetValue(p.Name ?? "", out var v) ? v : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        return make.Invoke(args);
    }

    internal static string MainColour => MyGuiColours.Named("Main", "afa68b");
    internal static string BadBrightColour => MyGuiColours.Named("BadBright", "bf4834");

    /// <summary>The richness line's ramp (red to green, as the game colours Iron Quality), as hex.</summary>
    internal static string Ramp(double share)
    {
        static int B(double v) => (int)(Math.Clamp(v, 0, 1) * 255 + 0.5);
        return string.Create(CultureInfo.InvariantCulture, $"{B(0.8 - share):x2}{B(0.8 * share):x2}{B(0.1):x2}");
    }
}

/// <summary>
/// The selected rock's (or built mine's) stats panel: an "Ore left: 64/80" line under the game's richness line, with a tooltip on its refill, and the status
/// word "Mined out" while it is. Reads the published view (window thread).
/// </summary>
static class PanelPatch
{
    internal static void Install(Harmony h)
    {
        h.Patch(Ui.AddRichnessLine, postfix: new HarmonyMethod(typeof(PanelPatch), nameof(AfterRichness)));
        h.Patch(Ui.AddMachineLines, postfix: new HarmonyMethod(typeof(PanelPatch), nameof(AfterMachine)));
    }

    /// <summary>Whether the panel's building is one whose ore runs out under the settings.</summary>
    internal static bool Shown(Options o, string instance, int resource) =>
        o.Limits(resource) && (ProductionSystem.IsNatural(instance) ? o.NaturalRocks : o.BuiltMines && !ProductionSystem.IsTownWork(instance));

    static void AfterRichness(RichnessView rich, object stats)
    {
        try
        {
            if (Deposits.Current is not { } deps || stats is not IList list) return;
            var view = deps.View;
            var o = view.Options;
            if (!Shown(o, rich.Instance, rich.Resource)) return;
            view.BySite.TryGetValue(rich.Instance, out var v);
            double cap = v?.Capacity ?? DepositMath.Capacity(o, rich.Yield), ore = v?.Ore ?? cap;
            bool closed = v?.Closed ?? false;
            string tip = Words.PanelTip(o, ore, cap, closed, v?.HoursToReopen ?? 0, v?.HoursToFull ?? 0, v?.RestLeft ?? 0);
            string colour = closed ? Ui.BadBrightColour : Ui.Ramp(cap > 0 ? ore / cap : 0);
            if (Ui.Line("Ore left:", closed ? "Mined out" : Words.Amount(ore, cap), Ui.MainColour, colour, tip) is { } line) list.Add(line);
        }
        catch (Exception e) { MiningLimitsMod.Fault("panel", e); }
    }

    static void AfterMachine(ref string status, ref bool bad, RichnessView? rich)
    {
        try
        {
            if (rich is not { } r || Deposits.Current is not { } deps) return;
            if (deps.View.BySite.TryGetValue(r.Instance, out var v) && v.Closed && Shown(deps.View.Options, r.Instance, r.Resource))
                (status, bad) = ("Mined out", true);
        }
        catch (Exception e) { MiningLimitsMod.Fault("panel", e); }
    }
}

/// <summary>
/// While Alt (the game's Highlight key) is held, each rock of a limited ore within <see cref="Rules.LabelRadius"/> of the camera's focus, and each tracked built
/// mine, gets a label in the style of the game's ground-item labels (<c>Kenshi_GenericTextBoxFlatSmallSkin</c>, <c>Kenshi_StandardFont_Medium</c>): "Iron 64/80",
/// "Iron: full", "Iron: mined out, 3 days", tinted by how much is left. Runs after the game's item labels and keeps clear of them. Window thread.
/// </summary>
static class LabelsPatch
{
    internal static void Install(Harmony h) => h.Patch(Ui.AddItemLabels, postfix: new HarmonyMethod(typeof(LabelsPatch), nameof(After)));

    /// <summary>The font the labels are drawn and measured in (the game's ground-item labels').</summary>
    const string LabelFont = "Kenshi_StandardFont_Medium";

    /// <summary>The plate and text colour for a share of full: green while half full or more, then yellow, orange, and red when mined out.</summary>
    internal static string Tint(double share, bool closed, bool tracked) =>
        closed ? "0.85 0.32 0.24" : !tracked || share >= 0.5 ? "0.66 0.72 0.45" : share >= 0.25 ? "0.86 0.78 0.42" : "0.9 0.56 0.32";

    static void After(object __instance, List<UiControl> controls)
    {
        try
        {
            // __instance is the labels part (GroundItemPicks); the interface holding it has the rest.
            if (Ui.LabelsPlayer?.GetValue(__instance) is not { } ui) return;
            object? editor = Ui.CharacterEditor?.GetValue(ui), furniture = Ui.Furniture?.GetValue(ui);
            if (Deposits.Current is not { } deps || Ui.HighlightFocus?.GetValue(__instance) is not Vector3 focus) return;
            var view = deps.View;
            var o = view.Options;
            if (!o.OreLabels || editor is not null && Ui.EditorOpen?.GetValue(editor) is true) return;
            var nodes = (furniture is null ? null : Ui.Rocks?.GetValue(furniture) as Func<IResourceNodes?>)?.Invoke();
            var painter = Ui.Painter?.GetValue(ui) as UiPainter;
            int height = Ui.Height?.GetValue(ui) is int ht ? ht : 1080;
            float scale = height / 1080f, h = height * 0.0259259f, em = 20 * 50f / 72f * scale;
            float pixels = Ui.StandardPixels?.GetValue(ui) is float px ? px : 0;

            var wanted = new List<(string Text, Vector3 Top, string Tint)>();
            if (o.NaturalRocks)
                foreach (var n in RockFinder.Known(nodes, 0, focus, Rules.LabelRadius))
                {
                    if (!o.Limits(n.Resource)) continue;
                    view.BySite.TryGetValue(RockFinder.SiteOf(n), out var v);
                    wanted.Add(Entry(n.Resource, v, RockFinder.Top(n), Outside(view, RockFinder.Middle(n))));
                }
            if (o.BuiltMines)
                foreach (var v in view.All)
                    if (!v.Natural && o.Limits(v.Resource) && Words.Flat(v.Position, focus) <= Rules.LabelRadius) wanted.Add(Entry(v.Resource, v, v.Label, false));
            if (wanted.Count == 0) return;

            // The game's own labels drawn this frame: ours keep clear of them.
            var placed = controls.Where(c => c.Name.StartsWith("itemlabel-", StringComparison.Ordinal) && !c.Name.StartsWith("itemlabel-text-", StringComparison.Ordinal))
                .Select(c => c.Bounds).ToList();
            var near = new List<(string Text, string Tint, Vector2 At, float Distance)>();
            foreach (var (text, top, tint) in wanted)
            {
                if (Ui.Project?.Invoke(ui, [top]) is not Vector2 at) continue;
                float distance = 0;
                if (Ui.Ray?.Invoke(ui, [at]) is ValueTuple<Vector3, Vector3> ray)
                {
                    distance = Vector3.Distance(ray.Item1, top);
                    if (Ui.Hidden?.Invoke(ui, [ray, distance, false]) is true) continue;
                }
                near.Add((text, tint, at, distance));
            }
            near.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            var ours = new List<(UiRect Rect, string Text, string Tint)>();
            foreach (var (text, tint, at, _) in near)
            {
                // The label's text measured as the game measures its own item labels (GroundItemPicks.LabelTextWidth): in the font it is drawn in.
                float w = (painter is null ? text.Length * em * 0.5f : MathF.Ceiling(painter.MeasureText(LabelFont, text, height, 0, pixels, 1f).Width)) + em;
                var rect = new UiRect(at.X - w / 2, at.Y - 6 * scale - h, w, h);
                for (bool moved = true; moved;)
                {
                    moved = false;
                    foreach (var other in placed.Concat(ours.Select(x => x.Rect)))
                        if (rect.Intersect(other) is { Width: > 0, Height: > 0 }) { rect = rect with { Y = other.Y - h - 1 }; moved = true; }
                }
                ours.Add((rect, text, tint));
            }
            // Far to near, so the nearer labels lie on top.
            for (int i = ours.Count - 1; i >= 0; i--)
            {
                var (rect, text, tint) = ours[i];
                controls.Add(new UiControl($"mininglimits-label-{i}", "Widget", rect, "", "", "Kenshi_GenericTextBoxFlatSmallSkin", true,
                    new Dictionary<string, string> { ["Colour"] = tint }, Vector4.Zero, Pickable: false));
                controls.Add(new UiControl($"mininglimits-label-text-{i}", "TextBox", rect, text, "", "", true,
                    new Dictionary<string, string> { ["FontName"] = LabelFont, ["TextAlign"] = "Center", ["TextColour"] = tint },
                    Vector4.Zero, Pickable: false, TextScale: 1));
            }
        }
        catch (Exception e) { MiningLimitsMod.Fault("labels", e); }
    }

    /// <summary>With Only rocks inside your outposts on: whether a rock is outside them (its miners would not move to it).</summary>
    static bool Outside(DepositsView view, Vector3 at) => view.Options.OnlyInsideOutposts && view.Options.MoveOn && !Outposts.Inside(view.Outposts, at);

    static (string, Vector3, string) Entry(int resource, DepositView? v, Vector3 top, bool outside)
    {
        bool tracked = v is not null;
        double share = v is { Capacity: > 0 } t ? t.Ore / t.Capacity : 1;
        bool closed = v?.Closed ?? false;
        return (Words.Label(resource, tracked, v?.Ore ?? 0, v?.Capacity ?? 0, closed, v?.HoursToReopen ?? 0, outside), top, Tint(share, closed, tracked));
    }
}
