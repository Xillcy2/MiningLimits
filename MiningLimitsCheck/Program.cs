using System.Collections;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using MiningLimits;
using MiningLimits.Patches;

// Offline checks of Mining Limits against the real game DLLs of the game it is built against, Meitou 0.23.1 (no game window, no GPU):
//   hooks  every patch applies to the game's methods (Harmony refuses a patch whose parameters don't match), the panel line is drawn and the game reads
//          the settings page
//   sim    scenarios on a real simulation world (the game's ProductionSystem, movement, jobs and orders) with three rocks: a miner empties a rock and moves on,
//          by order and by job; with Move on off it stops and its job comes back when the rock refills; an order on a mined-out rock is refused; a whole
//          field dry points to the nearest rock with ore; towns' mines are never limited; the same play gives the same world (state hash) on 1 and 4 threads;
//          (2.1) only rocks inside your outposts (its radius, or its walls when they go round it), keep away from enemies, stopped job miners going back to work.
// Usage: MiningLimitsCheck [hooks|sim|all]
static class Program
{
    static int failures;
    static readonly List<string> logs = [];

    static void Check(string what, bool ok, string? detail = null)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(ok || detail is null ? "" : $"  [{detail}]")}");
        if (!ok) failures++;
    }

    static int Main(string[] args)
    {
        MiningLimitsMod.CheckLog = line => { lock (logs) logs.Add(line); };
        string mode = args.FirstOrDefault() ?? "all";
        if (mode is "hooks" or "all") Hooks();
        if (mode is "sim" or "all") Sim.Run(Check);
        foreach (var line in logs.Where(l => l.StartsWith("ERROR", StringComparison.Ordinal)).Distinct()) Console.WriteLine($"  log  {line}");
        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    static string GameDir() =>
        typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "GameDir").Value!;

    static void Hooks()
    {
        Console.WriteLine($"hooks ({GameDir()})");
        Assembly.LoadFrom(Path.Combine(GameDir(), "MeitouClient.dll"));
        Ui.Find();
        foreach (var (name, member) in new (string, object?)[]
        {
            ("PlayerInterface", Ui.Interface), ("HudLine", Ui.HudLine), ("AddRichnessLine", Ui.AddRichnessLine), ("AddMachineLines", Ui.AddMachineLines),
            ("AddItemLabels", Ui.AddItemLabels), ("Project", Ui.Project), ("Ray", Ui.Ray), ("Hidden", Ui.Hidden), ("HighlightFocus", Ui.HighlightFocus),
            ("UiPainter", Ui.Painter), ("Height", Ui.Height), ("StandardPixels", Ui.StandardPixels), ("Rocks", Ui.Rocks), ("EditorOpen", Ui.EditorOpen),
            ("HudLine's constructor", Ui.HudLineConstructor),
            ("ProduceStep", ProducePatch.Target), ("Blocked", JobPatch.Target), ("IOrderOwner.CanRun", OrderPatch.Target),
            ("ProductionSystem.End", AccessTools.Method(typeof(ProductionSystem), "End", [typeof(World), typeof(int)])),
            ("ProductionSystem.Site", AccessTools.Method(typeof(ProductionSystem), "Site", [typeof(World), typeof(string)])),
            ("GroundItemPicks' PlayerInterface", Ui.LabelsPlayer), ("PlayerInterface.Furniture", Ui.Furniture), ("PlayerInterface.CharacterEditor", Ui.CharacterEditor),
        })
            Check($"found {name}", member is not null);

        // The game's rock source is read through its placed zones (private fields, found by name: a miss would fall back to Near, which places zones).
        var foliage = (IResourceNodes)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FoliageResourceNodes));
        Check("found FoliageResourceNodes' placed zones and their lock", RockFinder.ReadsPlacedZones(foliage));

        var h = new Harmony("mininglimits.check.hooks");
        foreach (var (name, install) in new (string, Action<Harmony>)[]
            { ("ore", ProducePatch.Install), ("jobs", JobPatch.Install), ("orders", OrderPatch.Install), ("panel", PanelPatch.Install), ("labels", LabelsPatch.Install) })
        {
            try { install(h); Check($"patch {name} applies", true); }
            catch (Exception e) { Check($"patch {name} applies", false, e.InnerException?.Message ?? e.Message); }
        }

        // The panel: the game's own AddRichnessLine (patched) on a rock mined out, one half full and one nobody touched.
        Options.Current = new Options();
        var deps = Deposits.Current = new Deposits(null);
        deps.Inputs(null!, []);
        string dry = "natural:rock@1,2,3", half = "natural:rock@9,2,3", fresh = "natural:rock@20,2,3";
        deps.Track(new Deposit { Key = dry, Site = dry, Resource = 1, Natural = true, Yield = 0.8f, Fill = 0, AtHours = 100, LastMined = 100, Closed = true });
        deps.Track(new Deposit { Key = half, Site = half, Resource = 3, Natural = true, Yield = 1.2f, Fill = 0.5, AtHours = 100, LastMined = 90 });
        deps.Publish(100, 1);
        (string Label, string Value, string Colour, string Tip)[] Lines(string instance, int resource, float yield)
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(Ui.HudLine!))!;
            Ui.AddRichnessLine!.Invoke(null, [new RichnessView(instance, resource, yield), list]);
            return [.. list.Cast<object>().Select(l => (Get(l, "Label"), Get(l, "Value"), Get(l, "ValueColour"), Get(l, "Tooltip")))];
        }
        var a = Lines(dry, 1, 0.8f);
        Check("panel: the game's richness line, then ours", a.Length == 2 && a[0].Label == "Iron Quality:" && a[1].Label == "Ore left:", string.Join(" | ", a.Select(x => x.Label)));
        Check("panel: a dry rock reads Mined out, with when it reopens", a.Length == 2 && a[1].Value == "Mined out" && a[1].Tip.Contains("in about 3 days"), a.LastOrDefault().Tip);
        var b = Lines(half, 3, 1.2f);
        Check("panel: a half full copper rock (richness 120%) 60/120", b.Length == 2 && b[1].Value == "60/120", b.LastOrDefault().Value);
        Check("panel: its tooltip says the rest left and when it is full (2 h + 5 days)",
            b.Length == 2 && b[1].Tip.Contains("Refilling starts in 2 hours.") && b[1].Tip.Contains("Full again in about 5 days"), b.LastOrDefault().Tip);
        var c = Lines(fresh, 1, 0.5f);
        Check("panel: an untouched rock is full (50%: 50 ore)", c.Length == 2 && c[1].Value == "50/50", c.LastOrDefault().Value);
        Options.Current = new Options { Iron = false };
        deps.Inputs(null!, []);
        deps.Publish(100, 2);
        Check("panel: no line for a resource that does not run out", Lines(fresh, 1, 0.5f).Length == 1);
        var after = typeof(PanelPatch).GetMethod("AfterMachine", BindingFlags.NonPublic | BindingFlags.Static)!;
        Options.Current = new Options();
        deps.Inputs(null!, []);
        deps.Publish(100, 3);
        object?[] call = ["No workers", true, (RichnessView?)new RichnessView(dry, 1, 0.8f)];
        after.Invoke(null, call);
        Check("panel: status Mined out on a dry rock", (string)call[0]! == "Mined out" && (bool)call[1]!, (string)call[0]!);
        call = ["Working", false, (RichnessView?)new RichnessView(half, 3, 1.2f)];
        after.Invoke(null, call);
        Check("panel: status left alone on an open rock", (string)call[0]! == "Working");
        h.UnpatchAll(h.Id);
        Deposits.Current = null;
        SettingsPages(Check);
    }

    /// <summary>
    /// The settings page as the game reads it: the game's own settings group (internal constructor) is made from it, so a page the game would refuse fails
    /// here. Its rows carry their sections and the miners' rows hide with Miners move to the next rock off.
    /// </summary>
    static void SettingsPages(Action<string, bool, string?> check)
    {
        var groupType = typeof(Meitou.Modding.ModSettingsGroup);
        var page = new SettingsPage();
        var group = Activator.CreateInstance(groupType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, ["MiningLimits", "Mining Limits", page], null)!;
        var rows = ((Meitou.Modding.ModSettingsGroup)group).Settings;
        string[] keys = ["OrePerRock", "RefillDays", "ReopenPercent", "RefillWhileMined", "RicherRocksHoldMore", "MoveOn", "MoveRange", "OnlyInsideOutposts",
            "EnemyDistance", "Messages", "OreLabels", "OreBars", "NaturalRocks", "BuiltMines", "Iron", "Copper", "Carbon", "Stone"];
        check("settings: the game reads the page, its 18 keys (the players' saved values) in order", rows.Select(r => r.Key).SequenceEqual(keys),
            string.Join(",", rows.Select(r => r.Key)));
        var outposts = rows.First(r => r.Key == nameof(SettingsPage.OnlyInsideOutposts));
        check("settings: Only rocks inside your outposts sits in the section about dry rocks", outposts.SubGroup == SettingsPage.Miners, outposts.SubGroup);
        check("settings: the rock rows stand in the mod's own group, the ores in What runs out",
            rows.Take(5).All(r => r.SubGroup.Length == 0) && rows.Skip(12).All(r => r.SubGroup == SettingsPage.WhatRunsOut), string.Join(",", rows.Select(r => r.SubGroup)));
        bool before = outposts.Visible;
        page.MoveOn = false;
        check("settings: the miners' rows hide while Miners move to the next rock is off", before && !outposts.Visible, $"{before} {outposts.Visible}");
        check("settings: the defaults are the mod's", page.ToOptions() with { MoveOn = true } == new Options(), null);
    }

    static string Get(object o, string property) => o.GetType().GetProperty(property)?.GetValue(o) as string ?? "";
}

/// <summary>Scenarios on a real simulation world: the game's systems with the mod's tick system and its simulation patches applied for real.</summary>
static class Sim
{
    const int PlayerFaction = 2;
    const FcsRecordType ItemType = FcsRecordType.Item, BuildingType = FcsRecordType.Building, FunctionType = FcsRecordType.BuildingFunctionality;
    static readonly Vector3 At = new(1000, 300, 2000);
    static readonly Vector3 PosA = At + new Vector3(0, 0, 60), PosB = At + new Vector3(90, 0, 60), PosC = At + new Vector3(6000, 0, 60);
    const string Rock = "rock-t", Ore = "ore-t", Mine = "mine-t", Store = "store-t", Wall = "wall-t";
    const int EnemyFaction = 5;
    static string A => ProductionSystem.NaturalId(Rock, PosA);
    static string B => ProductionSystem.NaturalId(Rock, PosB);
    static string C => ProductionSystem.NaturalId(Rock, PosC);

    sealed class Rocks(params ResourceNode[] nodes) : IResourceNodes
    {
        public IReadOnlyList<ResourceNode> Near(int resource, float x, float z, float range) =>
            [.. nodes.Where(n => (resource == 0 || n.Resource == resource) && Vector2.Distance(new(n.Position.X, n.Position.Z), new(x, z)) <= range)];
    }

    /// <summary>A new site id in the zone of <paramref name="at"/>.</summary>
    static string NewId(World world, Vector3 at) => world.Buildings.NewId(Meitou.Data.World.WorldLayout.ZoneOf(at.X, at.Z));

    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };

    /// <summary>Raw iron; an iron rock (is foliage, 2 operators) and a built iron mine sharing an ore functionality at production mult 6.</summary>
    static GameDatabase Database()
    {
        var ore = Rec(Ore, ItemType, "Raw Iron");
        ore.Floats["weight kg"] = 1;
        ore.Ints["stackable"] = 100;
        var fn = Rec("fn-t", FunctionType, "Ore mine");
        fn.Ints["function"] = MachineData.MineFunction;
        fn.Ints["world resource mining"] = 1;
        fn.Ints["stat used"] = (int)StatsEnumerated.Labouring;
        fn.Floats["production mult"] = 6;
        fn.References["produces"] = [new FcsReference(Ore, 50, 0, 0)];
        var rock = Rec(Rock, BuildingType, "Iron Resource");
        rock.Bools["is foliage"] = true;
        rock.Ints["max operators"] = 2;
        rock.References["functionality"] = [new FcsReference("fn-t", 0, 0, 0)];
        var mine = Rec(Mine, BuildingType, "Iron Mine");
        mine.Ints["max operators"] = 2;
        mine.References["functionality"] = [new FcsReference("fn-t", 0, 0, 0)];
        var storeFn = Rec("storefn-t", FunctionType, "Ore storage");
        storeFn.Ints["function"] = MachineData.ResourceStorageFunction;
        var store = Rec(Store, BuildingType, "Ore Storage");
        store.Bools["has inventory"] = true;
        store.Ints["storage size width"] = 8;
        store.Ints["storage size height"] = 8;
        store.Floats["stackable bonus mult"] = 10;
        store.References["limit inventory"] = [new FcsReference(Ore, 0, 0, 0)];
        store.References["functionality"] = [new FcsReference("storefn-t", 0, 0, 0)];
        var wall = Rec(Wall, BuildingType, "Wall");
        wall.Bools["links together"] = true;
        var file = new FcsFile();
        file.Records.AddRange([ore, fn, rock, mine, storeFn, store, wall]);
        var db = new GameDatabase();
        db.Apply(file, "check.mod");
        return db;
    }

    static readonly BodyPartTemplate Head = new() { StringId = "32-t", Name = "Head", Type = BodyPartType.Head, Collapses = true, Vital = true, Severance = true, CollapsePart = 1, AffectsSkills = 0.6f, KoMult = 2 };
    static readonly BodyPartTemplate Chest = new() { StringId = "101-t", Name = "Chest", Type = BodyPartType.Torso, Collapses = true, Vital = true, CollapsePart = 1, KoMult = 1 };
    static readonly BodyPartTemplate Stomach = new() { StringId = "100-t", Name = "Stomach", Type = BodyPartType.Torso, Collapses = true, Vital = true, Severance = true, CollapsePart = 1, AffectsMoveSpeed = 0.3f, KoMult = 1 };
    static readonly BodyPartTemplate LeftArm = new() { StringId = "28-t", Name = "Left Arm", Type = BodyPartType.Arm, Collapses = true, Severance = true, CollapsePart = 4, AffectsSkills = 0.25f, KoMult = 0.5f };
    static readonly BodyPartTemplate RightArm = new() { StringId = "29-t", Name = "Right Arm", Type = BodyPartType.Arm, Collapses = true, Severance = true, CollapsePart = 2, AffectsSkills = 1, KoMult = 0.5f };
    static readonly BodyPartTemplate LeftLeg = new() { StringId = "30-t", Name = "Left Leg", Type = BodyPartType.Leg, Collapses = true, Severance = true, CollapsePart = 32, KoMult = 0.5f };
    static readonly BodyPartTemplate RightLeg = new() { StringId = "31-t", Name = "Right Leg", Type = BodyPartType.Leg, Collapses = true, Severance = true, CollapsePart = 16, KoMult = 0.5f };
    static readonly RaceData Human = new()
    {
        StringId = "17-t", Name = "Greenlander", StatMultipliers = RaceData.BuildStatMap([4, 12, 13], [0]),
        Anatomy = [new AnatomyEntry(RightLeg, 80, 100), new AnatomyEntry(LeftArm, 80, 100), new AnatomyEntry(LeftLeg, 80, 100), new AnatomyEntry(Head, 80, 100),
            new AnatomyEntry(Stomach, 140, 100), new AnatomyEntry(RightArm, 40, 100), new AnatomyEntry(Chest, 140, 100)],
    };

    sealed class Rig : IDisposable
    {
        public World World { get; }
        public ProductionSystem Production { get; }
        public Deposits Deposits { get; }
        public ItemFactory Items { get; }
        public GameDatabase Db { get; }

        public Rig(Options options, int threads = 1, bool walls = true, FactionRelations? relations = null)
        {
            Options.Current = options;
            Db = Database();
            Items = new ItemFactory(Db, GameConstants.Default);
            var walk = new OpenGroundWalkability((_, _) => 300);
            var rocks = new Rocks(new ResourceNode(PosA, 1, 25, Rock), new ResourceNode(PosB, 1, 25, Rock), new ResourceNode(PosC, 1, 25, Rock));
            Production = new ProductionSystem(Db, GameConstants.Default, BodyOptions.Default, Items, null, null, rocks);
            Deposits = global::MiningLimits.Deposits.Current = new Deposits(rocks, Production, walls ? Outposts.WallTest(Db) : null,
                relations is null ? null : () => relations);
            World = new World(new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
                [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), Production, Deposits]);
            World.Player.Faction = PlayerFaction;
            World.Research.Set(Db, []);
        }

        public CharacterId Add(string name, Vector3 at)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Labouring] = 100 / 1.8f;     // skill factor 1
            var cold = new CharacterCold { Name = name, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50), Inventory = new Inventory(), IsPlayer = true, Faction = PlayerFaction };
            // In a squad, as every character of a real game is: a character with no squad runs no chooser, so it takes no job or order
            // (OrderStep.Runs; the game's own ProductionTests do the same).
            var squad = PlayerSquad();
            cold.SquadId = squad.Id;
            var id = World.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;
        }

        int _squad = -1;

        /// <summary>The player characters' squad, made with the first of them.</summary>
        Squad PlayerSquad()
        {
            if (World.Squads.Find(_squad) is { } squad) return squad;
            squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = PlayerFaction };
            World.Squads.Add(squad);
            _squad = squad.Id;
            return squad;
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;

        /// <summary>A character of another faction standing still (no AI runs here).</summary>
        public CharacterId AddStranger(string name, Vector3 at, int faction)
        {
            var cold = new CharacterCold { Name = name, Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50), Inventory = new Inventory(), Faction = faction };
            return World.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 0, WalkSpeed = 0, Task = (byte)CharacterTask.Idle }, cold, 0);
        }

        /// <summary>An outpost of the player's (radius 0: not sized by the game, so the mod sizes it: 125 m with no building).</summary>
        public PlayerTown Outpost(Vector3 at, float radius = 0)
        {
            var t = World.Buildings.AddTown(at, PlayerFaction);
            t.Override = radius;
            return t;
        }

        /// <summary>A wall piece of the player's (no machine).</summary>
        public void WallPiece(Vector3 at, int town = 0) =>
            World.Buildings.Add(new BuildSite { Id = NewId(World, at), Record = Wall, Position = at, Owner = PlayerFaction, Materials = [], Complete = true, Town = town });

        /// <summary>A complete building of the player's.</summary>
        public BuildSite Build(string record, Vector3 at)
        {
            var s = new BuildSite { Id = NewId(World, at), Record = record, Position = at, Owner = PlayerFaction, Materials = [], Complete = true };
            World.Buildings.Add(s);
            Production.Ensure(World, s);
            return s;
        }

        public int Carried(CharacterId id, string item) => Cold(id).Inventory!.All().Where(i => i.Record == item).Sum(i => i.Quantity);
        public bool WorksAt(CharacterId id, string site) => Cold(id).Operating && Cold(id).OperateSite == site;
        public bool AtTask(CharacterId id, string site) => World.Characters.Next[id.Slot].Task == (byte)CharacterTask.Operate && Cold(id).OperateSite == site;

        public bool RunUntil(Func<bool> done, int max)
        {
            for (int i = 0; i < max; i++) { if (done()) return true; World.RunTick(); }
            return done();
        }

        public List<string> Messages = [];
        public void Collect() => Messages.AddRange(World.TakeMessages());
        public void Order(CharacterId id, string site) => World.Commands.Enqueue(new OperateOrder([id], site) { Tick = World.Tick });
        public void Job(CharacterId id, string site) => World.Commands.Enqueue(new AddJob([id], TaskType.OperateMachinery, site) { Tick = World.Tick });
        public void Dispose() => World.Dispose();
    }

    static readonly Options Small = new() { OrePerRock = 10, RicherRocksHoldMore = false, RefillDays = 1, ReopenPercent = 25 };

    static Harmony? harmony;

    internal static void Run(Action<string, bool, string?> check)
    {
        Console.WriteLine("sim");
        harmony = new Harmony("mininglimits.check.sim");
        ProducePatch.Install(harmony);
        JobPatch.Install(harmony);
        OrderPatch.Install(harmony);
        try
        {
            ByOrder(check);
            ByJob(check);
            StopAndReturn(check);
            FieldDry(check);
            Leftovers(check);
            NoFreePlace(check);
            SwitchedOff(check);
            Sweep(check);
            MachineAfterLoad(check);
            TownMines(check);
            OutpostRadius(check);
            OutpostWalls(check);
            EnemiesNear(check);
            BackToWork(check);
            Determinism(check);
        }
        finally { harmony.UnpatchAll(harmony.Id); Deposits.Current = null; }
    }

    static void ByOrder(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        var beep = rig.Add("Beep", At);
        rig.Order(beep, A);
        bool working = rig.RunUntil(() => rig.WorksAt(beep, A), 3000);
        check("order: Beep reaches rock A and mines", working, null);
        // The ore bar over a miner (the engine's code-mod task bar).
        bool bar = rig.RunUntil(() => OreBars.TextOf(rig.Cold(beep)) is not null, 120);
        string? text = OreBars.TextOf(rig.Cold(beep));
        check("ore bar: Beep's bar says how much ore rock A has left", bar && text is not null && text.StartsWith("Iron rock: ") && text.EndsWith(" of 10 ore left"),
            text);
        bool dry = rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
        int made = rig.World.Machines.Find(A)?.Output?.Count ?? -1;
        check("order: rock A runs dry after its 10 ore", dry && made == 10, $"dry {dry}, made {made}");
        rig.Collect();
        check("order: the message names who moved and how far", rig.Messages.Any(m => m == "Iron rock mined out. Beep moved to the next one, 9 m away."),
            string.Join(" | ", rig.Messages));
        bool moved = rig.RunUntil(() => rig.WorksAt(beep, B), 3000);
        check("order: Beep mines rock B next", moved, $"task {rig.World.Characters.Next[beep.Slot].Task}, site {rig.Cold(beep).OperateSite}");
        rig.RunUntil(() => false, 300);
        check("order: rock B gives ore", (rig.World.Machines.Find(B)?.Output?.Count ?? 0) > 0, null);
        check("order: rock A gave nothing more", (rig.World.Machines.Find(A)?.Output?.Count ?? -1) == 10, null);
    }

    static void ByJob(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        var beep = rig.Add("Beep", At);
        rig.Job(beep, A);
        check("job: Beep takes the job on rock A", rig.RunUntil(() => rig.WorksAt(beep, A), 3000), null);
        bool dry = rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
        check("job: rock A runs dry", dry, null);
        rig.RunUntil(() => false, 2);
        check("job: the job now names rock B", rig.Cold(beep).Jobs.Count == 1 && rig.Cold(beep).Jobs[0].Site == B, string.Join(",", rig.Cold(beep).Jobs.Select(j => j.Site)));
        check("job: Beep mines rock B", rig.RunUntil(() => rig.WorksAt(beep, B), 3000), $"site {rig.Cold(beep).OperateSite}");
    }

    static void StopAndReturn(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small with { MoveOn = false });
        var beep = rig.Add("Beep", At);
        var ruka = rig.Add("Ruka", At + new Vector3(30, 0, 0));
        rig.Job(beep, A);
        rig.RunUntil(() => rig.WorksAt(beep, A), 3000);
        check("stop: rock A runs dry", rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000), null);
        rig.RunUntil(() => false, 20);
        check("stop: Beep stopped (no longer on the dry rock)", !rig.AtTask(beep, A), $"task {rig.World.Characters.Next[beep.Slot].Task}");
        rig.RunUntil(() => OreBars.TextOf(rig.Cold(beep)) is null, 120);
        check("ore bar: gone once Beep stopped", OreBars.TextOf(rig.Cold(beep)) is null, OreBars.TextOf(rig.Cold(beep)));
        check("stop: Beep keeps the job on rock A", rig.Cold(beep).Jobs.Any(j => j.Site == A), null);
        rig.RunUntil(() => false, 200);
        check("stop: the job stays skipped while A is mined out", !rig.AtTask(beep, A), null);
        rig.Collect();
        check("stop: the message says Beep stopped and when A has ore again", rig.Messages.Any(m => m.StartsWith("Iron rock mined out. Beep stopped. This one has ore again in about", StringComparison.Ordinal)),
            string.Join(" | ", rig.Messages));

        rig.Order(ruka, A);
        rig.RunUntil(() => false, 5);
        rig.Collect();
        check("refuse: an order on the dry rock says it is mined out and points to rock B",
            rig.Messages.Any(m => m.StartsWith("This iron rock is mined out. It has ore again in about", StringComparison.Ordinal) && m.EndsWith("The nearest iron rock with ore is 9 m east.", StringComparison.Ordinal)),
            string.Join(" | ", rig.Messages));
        rig.RunUntil(() => false, 300);
        check("refuse: Ruka does not work the dry rock", !rig.WorksAt(ruka, A), null);

        rig.World.GameHours += Rules.RestHours + 0.25 * 24 + 0.2;     // past the rest and a quarter of a day's refill
        bool back = rig.RunUntil(() => rig.WorksAt(beep, A), 600);
        rig.Collect();
        check("reopen: the message says A has ore again", rig.Messages.Any(m => m == "The iron rock Beep mined out has ore again. Jobs there run again."), string.Join(" | ", rig.Messages));
        check("reopen: Beep's job brings him back to A", back, $"site {rig.Cold(beep).OperateSite}");
        check("reopen: Ruka's waiting order starts too", rig.RunUntil(() => rig.WorksAt(ruka, A), 600), $"site {rig.Cold(ruka).OperateSite}");
    }

    static void FieldDry(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        double now = rig.World.GameHours;
        rig.Deposits.Track(new Deposit { Key = B, Site = B, Resource = 1, Natural = true, Position = PosB, Fill = 0, AtHours = now, LastMined = now, Closed = true });
        var beep = rig.Add("Beep", At);
        rig.Order(beep, A);
        rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 25000);
        rig.RunUntil(() => false, 20);
        rig.Collect();
        check("field dry: the message points to the nearest rock with ore beyond the field",
            rig.Messages.Any(m => m.StartsWith("Iron rock mined out. No iron rock within 150 m has ore; the nearest one that does is 600 m east.", StringComparison.Ordinal)),
            string.Join(" | ", rig.Messages));
        check("field dry: Beep stopped", !rig.AtTask(beep, A) && !rig.AtTask(beep, C), $"site {rig.Cold(beep).OperateSite}");
    }

    /// <summary>With a storage in range, the ore left in the dry rock's output is taken along and auto-haul brings it to the storage.</summary>
    static void Leftovers(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        var store = rig.Build(Store, At + new Vector3(-150, 0, 0));
        var beep = rig.Add("Beep", At);
        rig.Order(beep, A);
        rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
        rig.RunUntil(() => false, 5);
        int left = rig.World.Machines.Find(A)?.Output?.Count ?? -1;
        check("leftovers: the dry rock's 10 ore are taken along", left == 0, $"{left} left in the rock, Beep carries {rig.Carried(beep, Ore)}");
        var storage = rig.World.Machines.Find(store.Id)!.Storage!;
        // A stray load waits for the next full output (game #388), so Beep may mine rock B with the leftovers in his pockets and take them along on B's
        // first trip. Either way he works rock B.
        bool workedB = false;
        bool stored = rig.RunUntil(() => (workedB |= rig.WorksAt(beep, B)) && false || storage.Items.Where(i => i.Record == Ore).Sum(i => i.Quantity) >= 10, 6000);
        check("leftovers: auto-haul brings them to the storage", stored, $"stored {storage.Items.Where(i => i.Record == Ore).Sum(i => i.Quantity)}, carried {rig.Carried(beep, Ore)}");
        check("leftovers: Beep mines rock B", workedB || rig.RunUntil(() => rig.WorksAt(beep, B), 6000),
            $"site {rig.Cold(beep).OperateSite}");
        Console.WriteLine($"  info  leftovers: Beep worked rock B {(workedB ? "before" : "after")} the ore reached the storage");
    }

    /// <summary>Rock B has ore but both its places are taken (two jobs on it): Beep stops at the dry rock A and the message says why.</summary>
    static void NoFreePlace(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        var beep = rig.Add("Beep", At);
        var ruka = rig.Add("Ruka", At + new Vector3(0, 0, 4000));       // 400 m away: their jobs hold B's places while they walk
        var ana = rig.Add("Ana", At + new Vector3(30, 0, 4000));
        rig.Job(ruka, B);
        rig.Job(ana, B);
        rig.Order(beep, A);
        rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
        rig.RunUntil(() => false, 5);
        rig.Collect();
        check("no free place: Beep stays off rock B", !rig.AtTask(beep, B) && !rig.AtTask(beep, A), $"site {rig.Cold(beep).OperateSite}");
        check("no free place: the message says the rocks nearby have no free place",
            rig.Messages.Any(m => m.StartsWith("Iron rock mined out. Beep stopped: the iron rocks nearby that have ore have no free place.", StringComparison.Ordinal)),
            string.Join(" | ", rig.Messages));
    }

    /// <summary>Switching a resource off opens its mined-out rocks at once: the job there runs again.</summary>
    static void SwitchedOff(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small with { MoveOn = false });
        var beep = rig.Add("Beep", At);
        rig.Job(beep, A);
        rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
        rig.RunUntil(() => false, 30);
        check("switched off: Beep left the dry rock", !rig.AtTask(beep, A), null);
        Options.Current = Small with { MoveOn = false, Iron = false };
        check("switched off: with iron no longer limited the job runs again", rig.RunUntil(() => rig.WorksAt(beep, A), 600), $"site {rig.Cold(beep).OperateSite}");
        int before = rig.World.Machines.Find(A)?.Output?.Count ?? 0;
        rig.RunUntil(() => false, 600);
        check("switched off: and the rock gives ore", (rig.World.Machines.Find(A)?.Output?.Count ?? 0) > before, null);
    }

    /// <summary>A character found on an operate task at a mined-out rock (as after a load) is moved on within a second.</summary>
    static void Sweep(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        var beep = rig.Add("Beep", At);
        rig.Order(beep, A);
        // Until the first ore the rock has no deposit (the miner operates while it walks to the rock's edge, so "works at" comes first).
        bool mining = rig.RunUntil(() => rig.WorksAt(beep, A) && rig.Deposits.OfSite(A) is not null, 3000);
        check("sweep: Beep mines rock A", mining, $"site {rig.Cold(beep).OperateSite}");
        if (!mining) return;
        var d = rig.Deposits.OfSite(A)!;
        (d.Fill, d.Closed, d.LastMined) = (0, true, rig.World.GameHours);     // mined out without the event (as a save loaded with him there)
        rig.World.RunTick();
        check("sweep: Beep is on the mined-out rock", rig.AtTask(beep, A), null);
        check("sweep: within a second he goes to rock B", rig.RunUntil(() => rig.WorksAt(beep, B), 3000), $"site {rig.Cold(beep).OperateSite}");
    }

    /// <summary>A mined-out rock with no machine (the game saves none for rocks) gets one, so its panel says Mined out after a load.</summary>
    static void MachineAfterLoad(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        double now = rig.World.GameHours;
        rig.Deposits.Track(new Deposit { Key = C, Site = C, Resource = 1, Natural = true, Position = PosC, Fill = 0, AtHours = now, LastMined = now, Closed = true });
        check("after a load: the mined-out rock has no machine yet", rig.World.Machines.Find(C) is null, null);
        rig.RunUntil(() => false, 40);
        check("after a load: within a second it has one", rig.World.Machines.Find(C) is not null, null);
    }

    static void TownMines(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small with { BuiltMines = true });
        BuildSite Site(int owner, Vector3 at)
        {
            var s = new BuildSite { Id = NewId(rig.World, at), Record = Mine, Position = at, Owner = owner, Materials = [], Complete = true };
            rig.World.Buildings.Add(s);
            return s;
        }
        var mine = rig.Production.Ensure(rig.World, Site(PlayerFaction, At + new Vector3(0, 0, -300)))!;
        var theirs = rig.Production.Ensure(rig.World, Site(7, At + new Vector3(0, 0, -600)))!;
        var town = new Machine { Site = ProductionSystem.TownWorkPrefix + "abc", Data = mine.Data, Position = At, Output = new OutputSlot(mine.Data.Output!.Value) };
        rig.Deposits.Inputs(rig.World, []);
        check("built mines: the player's mine is limited", rig.Deposits.Limited(rig.World, mine), null);
        check("built mines: another faction's mine is not", !rig.Deposits.Limited(rig.World, theirs), null);
        check("built mines: a town's mine is not", !rig.Deposits.Limited(rig.World, town), null);
        var beside = rig.Production.Ensure(rig.World, Site(PlayerFaction, At + new Vector3(0, 0, -250)))!;     // 5 m from the first
        check("built mines: two mines side by side keep a deposit each", !ReferenceEquals(rig.Deposits.Of(rig.World, mine), rig.Deposits.Of(rig.World, beside)), null);
        Options.Current = Small;
        rig.Deposits.Inputs(rig.World, []);
        check("built mines: off by default", !rig.Deposits.Limited(rig.World, mine), null);
    }

    /// <summary>
    /// Only rocks inside your outposts: an outpost of radius 6 m round a point 5 m west of rock A holds A but not rock B (9 m east of A): its miner stops and
    /// the message points at B as outside; an order on A is refused pointing at B, outside. An outpost the game has not sized (no house, gate or refinery
    /// building: the game reads 250 m) holds both at the mod's 125 m: the miner moves on. Unsized, it reaches 20 m past its farthest building.
    /// </summary>
    static void OutpostRadius(Action<string, bool, string?> check)
    {
        using (var rig = new Rig(Small with { OnlyInsideOutposts = true }))
        {
            rig.Outpost(PosA - new Vector3(50, 0, 0), 60);
            var beep = rig.Add("Beep", At);
            var ruka = rig.Add("Ruka", At + new Vector3(30, 0, 0));
            rig.Order(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            rig.RunUntil(() => false, 40);
            rig.Collect();
            check("outpost radius: Beep stays off rock B, outside the outpost", !rig.AtTask(beep, B) && !rig.AtTask(beep, A), $"site {rig.Cold(beep).OperateSite}");
            check("outpost radius: the message says why and where the nearest rock outside is",
                rig.Messages.Any(m => m.StartsWith("Iron rock mined out. Beep stopped: no iron rock inside your outposts has ore; the nearest one outside is 9 m east.",
                    StringComparison.Ordinal)), string.Join(" | ", rig.Messages));
            rig.Order(ruka, A);
            rig.RunUntil(() => false, 5);
            rig.Collect();
            check("outpost radius: an order on the dry rock points at rock B, outside",
                rig.Messages.Any(m => m.EndsWith("The nearest iron rock with ore is 9 m east, outside your outposts.", StringComparison.Ordinal)),
                string.Join(" | ", rig.Messages));
            check("outpost radius: F10 says the dry rock is inside the outpost", MiningLimitsMod.Describe(PosA).Contains(", inside Your Outpost ("),
                MiningLimitsMod.Describe(PosA));
        }
        using (var rig = new Rig(Small with { OnlyInsideOutposts = true }))
        {
            var outpost = rig.Outpost(PosA);
            float bare = rig.Deposits.OutpostsNow(rig.World).Single().Radius;
            var house = PosA + new Vector3(2000, 0, 0);                                // a building of the outpost 200 m out (not a wall; no machine)
            rig.World.Buildings.Add(new BuildSite { Id = NewId(rig.World, house), Record = Mine, Position = house, Owner = PlayerFaction, Materials = [], Complete = true, Town = outpost.Number });
            rig.WallPiece(PosA + new Vector3(-2600, 0, 0), outpost.Number);            // a wall 260 m out: walls don't size it
            rig.World.RunTick();
            float sized = rig.Deposits.OutpostsNow(rig.World).Single().Radius;
            check("outpost radius: unsized by the game it is 125 m, then 20 m past its farthest building (walls left out)", bare == 1250 && sized == 2200,
                $"{bare} then {sized}");
            var beep = rig.Add("Beep", At);
            rig.Order(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            check("outpost radius: with both rocks inside the outpost (125 m) Beep moves to rock B", rig.RunUntil(() => rig.WorksAt(beep, B), 3000),
                $"site {rig.Cold(beep).OperateSite}");
        }
        using (var rig = new Rig(Small with { OnlyInsideOutposts = true }))
        {
            var beep = rig.Add("Beep", At);
            rig.Order(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            rig.RunUntil(() => false, 40);
            check("outpost radius: with no outpost at all nobody moves", !rig.AtTask(beep, B), $"site {rig.Cold(beep).OperateSite}");
        }
    }

    /// <summary>
    /// Walls: an outpost whose radius holds both rocks, with a square of wall pieces 12 m across round its centre (3 m west of A): A is inside the walls, B
    /// 6 m outside them. The miner stops (B is outside the walls); without wall data (or with the walls short of a ring) the radius counts and he moves.
    /// </summary>
    static void OutpostWalls(Action<string, bool, string?> check)
    {
        var centre = PosA - new Vector3(30, 0, 0);
        void Walls(Rig rig, bool ring)
        {
            foreach (var (x, z) in new[] { (-60, -60), (0, -60), (60, -60), (60, 0), (60, 60), (0, 60), (-60, 60), (-60, 0) })
                if (ring || z == -60) rig.WallPiece(centre + new Vector3(x, 0, z));
        }
        using (var rig = new Rig(Small with { OnlyInsideOutposts = true }))
        {
            rig.Outpost(centre);
            Walls(rig, ring: true);
            var beep = rig.Add("Beep", At);
            rig.Job(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            rig.RunUntil(() => false, 40);
            rig.Collect();
            check("walls: Beep stays inside the walls (rock B is outside them)", !rig.AtTask(beep, B) && rig.Cold(beep).Jobs.All(j => j.Site == A),
                $"site {rig.Cold(beep).OperateSite}, jobs {string.Join(",", rig.Cold(beep).Jobs.Select(j => j.Site))}");
            check("walls: the message says no rock inside the outposts has ore",
                rig.Messages.Any(m => m.StartsWith("Iron rock mined out. Beep stopped: no iron rock inside your outposts has ore", StringComparison.Ordinal)),
                string.Join(" | ", rig.Messages));
            var area = rig.Deposits.OutpostsNow(rig.World).Single();
            check("walls: the outpost's ring is its 8 wall pieces' hull (4 corners)", area.Walls is { Length: 4 }, area.Walls?.Length.ToString() ?? "none");
            check("walls: F10 says the dry rock is inside the walls", MiningLimitsMod.Describe(PosA).Contains("(inside its walls)"), MiningLimitsMod.Describe(PosA));
        }
        foreach (var (walls, ring, what) in new[] { (false, true, "without wall data"), (true, false, "with walls on one side only (no ring)") })
        {
            using var rig = new Rig(Small with { OnlyInsideOutposts = true }, walls: walls);
            rig.Outpost(centre);
            Walls(rig, ring);
            var beep = rig.Add("Beep", At);
            rig.Job(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            check($"walls: {what} the radius counts and Beep moves to rock B", rig.RunUntil(() => rig.WorksAt(beep, B), 3000), $"site {rig.Cold(beep).OperateSite}");
        }
    }

    static FactionRelations Relations()
    {
        var r = FactionRelations.Build([.. Enumerable.Range(0, 8).Select(i => new FactionData { Id = $"faction-{i}", Name = $"Faction {i}" })]);
        r.Set(EnemyFaction, PlayerFaction, -100);
        return r;
    }

    /// <summary>
    /// Keep away from enemies (50 m by default): an enemy 10 m from rock B keeps Beep at the dry rock A, with a message; a friendly stranger, a knocked-out
    /// enemy and one 60 m away do not. When the enemy goes, Beep's job takes him to B within a second or two, with a message.
    /// </summary>
    static void EnemiesNear(Action<string, bool, string?> check)
    {
        using (var rig = new Rig(Small, relations: Relations()))
        {
            var foe = rig.AddStranger("Fogman", PosB + new Vector3(0, 0, 100), EnemyFaction);
            var beep = rig.Add("Beep", At);
            rig.Job(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            rig.RunUntil(() => false, 40);
            rig.Collect();
            check("enemies: Beep stays off rock B with an enemy 10 m from it", !rig.AtTask(beep, B) && rig.Cold(beep).Jobs.All(j => j.Site == A),
                $"site {rig.Cold(beep).OperateSite}");
            check("enemies: the message says enemies are near",
                rig.Messages.Any(m => m.StartsWith("Iron rock mined out. Beep stopped: there are enemies within 50 m of the other iron rocks nearby that have ore.",
                    StringComparison.Ordinal)), string.Join(" | ", rig.Messages));
            rig.World.Characters.Remove(foe);
            bool went = rig.RunUntil(() => rig.WorksAt(beep, B), 3000);
            rig.Collect();
            check("enemies: once the enemy is gone Beep's job takes him to rock B", went, $"site {rig.Cold(beep).OperateSite}");
            check("enemies: and the message says he went back to mining",
                rig.Messages.Any(m => m == "Beep went back to mining: an iron rock 9 m from the dry one has ore and room."), string.Join(" | ", rig.Messages));
        }
        foreach (var (what, faction, offset, knockedOut) in new[]
        {
            ("a stranger of a friendly faction", 6, new Vector3(0, 0, 100), false),
            ("an enemy 60 m away", EnemyFaction, new Vector3(0, 0, 600), false),
            ("a knocked-out enemy", EnemyFaction, new Vector3(0, 0, 100), true),
        })
        {
            using var rig = new Rig(Small, relations: Relations());
            var other = rig.AddStranger("Stranger", PosB + offset, faction);
            if (knockedOut) typeof(MedicalState).GetProperty(nameof(MedicalState.Unconscious))!.SetValue(rig.Cold(other).Medical, true);     // knocked out (private setter)
            var beep = rig.Add("Beep", At);
            rig.Order(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            check($"enemies: {what} does not stop the move", rig.RunUntil(() => rig.WorksAt(beep, B), 3000), $"site {rig.Cold(beep).OperateSite}");
        }
        using (var rig = new Rig(Small with { EnemyDistance = 0 }, relations: Relations()))
        {
            rig.AddStranger("Fogman", PosB + new Vector3(0, 0, 100), EnemyFaction);
            var beep = rig.Add("Beep", At);
            rig.Order(beep, A);
            rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 20000);
            check("enemies: with Keep away from enemies at 0 the enemy is ignored", rig.RunUntil(() => rig.WorksAt(beep, B), 3000), $"site {rig.Cold(beep).OperateSite}");
        }
    }

    /// <summary>A miner whose job stopped at a dry rock because the field was dry goes to rock B as soon as B has ore again, before his own rock does.</summary>
    static void BackToWork(Action<string, bool, string?> check)
    {
        using var rig = new Rig(Small);
        double now = rig.World.GameHours;
        var dB = new Deposit { Key = B, Site = B, Resource = 1, Natural = true, Position = PosB, Fill = 0, AtHours = now, LastMined = now, Closed = true };
        rig.Deposits.Track(dB);
        var beep = rig.Add("Beep", At);
        rig.Job(beep, A);
        rig.RunUntil(() => rig.Deposits.OfSite(A)?.Closed == true, 25000);
        rig.RunUntil(() => false, 60);
        check("back to work: with rock B dry too Beep stopped and keeps his job on A", !rig.AtTask(beep, B) && rig.Cold(beep).Jobs.All(j => j.Site == A),
            $"site {rig.Cold(beep).OperateSite}");
        (dB.Fill, dB.Closed) = (1, false);           // rock B has refilled (rock A has not)
        bool went = rig.RunUntil(() => rig.WorksAt(beep, B), 3000);
        rig.Collect();
        check("back to work: when rock B has ore again Beep's job takes him there", went, $"site {rig.Cold(beep).OperateSite}");
        check("back to work: one message says so", rig.Messages.Count(m => m.StartsWith("Beep went back to mining", StringComparison.Ordinal)) == 1,
            string.Join(" | ", rig.Messages));
    }

    /// <summary>The same play (two miners, a rock running dry, a move) gives the same world on one thread twice and on four threads.</summary>
    static void Determinism(Action<string, bool, string?> check)
    {
        ulong Play(int threads)
        {
            using var rig = new Rig(Small, threads);
            var beep = rig.Add("Beep", At);
            var ruka = rig.Add("Ruka", At + new Vector3(20, 0, 0));
            rig.Order(beep, A);
            rig.Job(ruka, A);
            for (int i = 0; i < 8000; i++) rig.World.RunTick();
            return rig.World.StateHash();
        }
        ulong one = Play(1), again = Play(1), four = Play(4);
        check("determinism: one thread twice gives the same world", one == again, $"{one:x} {again:x}");
        check("determinism: four threads give the same world", one == four, $"{one:x} {four:x}");
    }
}
