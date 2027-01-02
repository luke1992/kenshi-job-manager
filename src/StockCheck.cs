using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// What there is of a job's goods and whether the storages have room for more, worked out once per job and pass. Serial phases only.
/// </summary>
sealed class StockCheck(World world, Stockpiles stockpiles)
{
    /// <summary>
    /// A storage with its building's owner and place.
    /// </summary>
    sealed record Store(Machine Machine, Inventory Grid, int Owner, Vector3 Position)
    {
        Dictionary<string, int>? _loose;

        /// <summary>
        /// How many of each item the storage holds in its main grid.
        /// </summary>
        public Dictionary<string, int> Loose => _loose ??=
            Grid.Items.Where(i => i.Section == "main").GroupBy(i => i.Record).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
    }

    readonly List<Store> _stores = StoresOf(world);
    readonly Dictionary<(string Site, bool Haul, int Owner), (int Stock, bool Room)?> _known = [];
    readonly ItemFactory? _items = world.SystemOf<PopulationSystem>()?.Data.Items;

    /// <summary>
    /// How many of the goods of <paramref name="job"/> there are and whether more fit; null for a job without goods. A hauling job counts its own
    /// storage. Any other counts its settlement, as the game does for a crafting bench's bills, and has the room of the storages of the building's
    /// owner within the game's job reach of it.
    /// </summary>
    public (int Stock, bool Room)? Of(PermaJob job) => PermaJobs.HasHaulReach(job.Type) && job.Site is { } site ? At(site) : null;

    /// <summary>
    /// As <see cref="Of"/>, for the building <paramref name="id"/>.
    /// </summary>
    public (int Stock, bool Room)? At(string id)
    {
        if (world.Buildings.Find(id) is not { } site || world.Machines.Find(id) is not { } machine) return null;

        bool haul = machine.Data.IsStorage;
        var key = (id, haul, site.Owner);
        if (!_known.TryGetValue(key, out var found))
        {
            found = haul ? OwnStorage(machine)
                : Goods(machine) is { } item ? (InSettlement(machine, item), RoomAround(site, item)) : null;
            _known[key] = found;
        }

        return found;
    }

    /// <summary>
    /// The item a machine makes now: its output, or what a bench's first craft that is not held makes.
    /// </summary>
    static string? Goods(Machine machine) => machine.Output?.Recipe.Item ?? machine.Craft?.NextCraft?.Option.Item;

    /// <summary>
    /// How much of each material the bench can still use: what is in it, what those who work there carry for it, and, with the game's automatic
    /// hauling, what the owner's storages and other machines within the game's supply range hold. Nothing of a stockpile.
    /// </summary>
    public Func<string, float> Materials(Machine bench)
    {
        if (!_materials.TryGetValue(bench.Site, out var has)) _materials[bench.Site] = has = CountMaterials(bench);

        return has;
    }

    readonly Dictionary<string, Func<string, float>> _materials = [];

    Func<string, float> CountMaterials(Machine bench)
    {
        var known = new Dictionary<string, float>();
        Inventory[]? bags = null;
        Store[]? stores = null;
        Dictionary<string, int>? made = null;
        var marked = stockpiles.Where(world, bench.Site);

        return item =>
        {
            if (marked?.Contains(item) == true) return 0;
            if (known.TryGetValue(item, out float has)) return has;

            bags ??= BagsFor(bench.Site);
            stores ??= StoresFor(bench);
            made ??= Made(MakersFor(bench));

            return known[item] = InBench(bench, item) + bags.Sum(b => ProductionSystem.Carried(b, item).Sum(i => i.Quantity))
                + stores.Sum(s => s.Loose.GetValueOrDefault(item)) + made.GetValueOrDefault(item);
        };
    }

    static float InBench(Machine bench, string item)
    {
        float has = bench.Craft?.Partial.GetValueOrDefault(item) ?? 0;
        foreach (var input in bench.Inputs)
        {
            if (input.Item == item) has += input.Count + input.Level;
            foreach (var stray in input.Strays)
                if (stray.Item == item) has += stray.Count;
        }

        return has;
    }

    /// <summary>
    /// The inventories of those who work, or have a job, at <paramref name="site"/>.
    /// </summary>
    Inventory[] BagsFor(string site)
    {
        var bags = new List<Inventory>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (world.Characters.Cold(slot) is { Inventory: { } bag } cold && (cold.OperateSite == site || cold.Jobs.Exists(j => j.Site == site))) bags.Add(bag);

        return [.. bags];
    }

    /// <summary>
    /// The storages the game hauls the bench's materials from; none without automatic hauling.
    /// </summary>
    Store[] StoresFor(Machine bench) => SourcesFor(bench) is not { } site ? []
        : [.. _stores.Where(s => s.Owner == site.Owner && s.Machine.TakePriority != StoragePriority.Forbidden
            && ProductionSystem.InSourceRange(s.Position, site.Position) && Bases.Same(world, s.Machine.Site, bench.Site))];

    /// <summary>
    /// The machines whose goods the game hauls to the bench. It never takes a bench's materials from another building of its own kind.
    /// </summary>
    Machine[] MakersFor(Machine bench) => SourcesFor(bench) is not { } site ? []
        : [.. world.Machines.Suppliers.Where(m => !m.Data.IsStorage && m.Data.Id != bench.Data.Id
            && ProductionSystem.InSourceRange(m.Position, site.Position) && world.Buildings.Find(m.Site)?.Owner == site.Owner && Bases.Same(world, m.Site, bench.Site))];

    (int Owner, Vector3 Position)? SourcesFor(Machine bench) =>
        world.SystemOf<ProductionSystem>()?.Settings.AutoHaul == true && world.Buildings.Find(bench.Site) is { } site ? (site.Owner, site.Position) : null;

    /// <summary>
    /// The goods made and not yet taken away at some machines.
    /// </summary>
    static Dictionary<string, int> Made(Machine[] makers)
    {
        var made = new Dictionary<string, int>();
        foreach (var maker in makers)
        {
            if (maker.Output is { } output) Add(output.Recipe.Item, output.Count);
            foreach (var done in maker.Craft?.Done ?? []) Add(done.Record, done.Quantity);
        }

        return made;

        void Add(string item, int count) => made[item] = made.GetValueOrDefault(item) + count;
    }

    static (int Stock, bool Room)? OwnStorage(Machine machine)
    {
        if (machine.Storage is not { } grid) return null;

        // A cell for a new stack, or a stack that takes one more.
        bool room = grid.FindCell("main", 1, 1, out _, out _) || grid.Items.Any(i => grid.HasRoomIn("main", i));

        return (grid.Items.Sum(i => i.Quantity), room);
    }

    bool RoomAround(Meitou.Simulation.Construction.BuildSite at, string item) => _items?.Create(item) is { } sample
        && _stores.Exists(s => s.Owner == at.Owner && Vector3.DistanceSquared(s.Position, at.Position) < ProductionSystem.JobRangeSq && Bases.Same(world, s.Machine.Site, at.Id)
            && s.Machine.Data.Accepts(item, sample.Type) && s.Grid.HasRoomIn("main", sample));

    #region The settlement's stock

    /// <summary>
    /// How many of an item the machine's settlement has: in its storages and machines, and carried by its people for it.
    /// </summary>
    int InSettlement(Machine machine, string item)
    {
        if (world.SystemOf<ProductionSystem>() is not { } production) return 0;

        _settlements ??= Settlements(production);

        return _settlements.TryGetValue(SettlementOf(production, machine), out var stock) ? stock.Totals.GetValueOrDefault(item) : 0;
    }

    Dictionary<CraftBillStocks.Settlement, CraftStock>? _settlements;

    CraftBillStocks.Settlement SettlementOf(ProductionSystem production, Machine machine) =>
        CraftBillStocks.SettlementOf(world, machine, production.Site(world, machine));

    /// <summary>
    /// Counts the players' settlements by the game's own count, which it keeps only for those with a bench's bill.
    /// </summary>
    Dictionary<CraftBillStocks.Settlement, CraftStock> Settlements(ProductionSystem production)
    {
        var settlements = new Dictionary<CraftBillStocks.Settlement, CraftStock>();
        foreach (var machine in world.Machines.All)
        {
            if (!CraftStock.CanHoldStock(machine) || production.Site(world, machine) is not { } site || !world.Players.IsHuman(site.Owner)) continue;

            var key = CraftBillStocks.SettlementOf(world, machine, site);
            if (!settlements.TryGetValue(key, out var stock)) settlements[key] = stock = new(new Dictionary<string, int>());
            stock.Machines.Add(machine);
        }

        CraftStock? At(Machine machine) => settlements.GetValueOrDefault(SettlementOf(production, machine));

        foreach (int slot in world.Characters.Slots(ColdColumn.Player))
        {
            if (!world.Characters.Next[slot].Alive || world.Characters.Cold(slot) is not { Inventory: { } bag } cold) continue;

            foreach (var item in bag.Items.Concat(bag.Backpack?.Contents?.Items ?? []))
                if (ProductionSystem.IsLoose(item) && CarriedFor(production, cold, item) is { } machine) At(machine)?.Carried.Add(item);
        }

        foreach (var stock in settlements.Values) stock.Recount();

        return settlements;
    }

    /// <summary>
    /// The machine a loose stack is carried for, by the game's rule for bills: the one it is brought to, the one its carrier works at when that uses
    /// it, or the one that made it while no storage takes it. Null for the character's own goods.
    /// </summary>
    Machine? CarriedFor(ProductionSystem production, CharacterCold cold, ItemInstance item)
    {
        // Also while it stops at other machines on the way (HaulClaims), which the game's own haulers never do.
        if (cold is { HaulSite: { } to, HaulFetch: null } && world.Machines.Find(cold.HaulTo ?? to) is { } target
            && ProductionSystem.Brings(world, cold, target, item)) return target;

        var at = cold.OperateSite is { } place ? world.Machines.Find(place) : null;
        if (at is not null && ProductionSystem.UsesUp(at, item.Record)) return at;
        if (at is not null && Keeps(production, cold, at, item, ProductionSystem.RunningJobReach(cold))) return at;

        foreach (var job in cold.Jobs)
            if (job.Site is { } post && world.Machines.Find(post) is { } machine && Keeps(production, cold, machine, item, job.HaulReach)) return machine;

        return null;
    }

    /// <summary>
    /// Whether the character keeps what it made at the machine because no storage takes it.
    /// </summary>
    bool Keeps(ProductionSystem production, CharacterCold cold, Machine machine, ItemInstance item, Meitou.Simulation.Player.HaulReach? reach) =>
        machine.Craft is not null ? production.KeepsMade(world, cold, machine, item, reach)
            : machine.Output?.Recipe.Item == item.Record && production.Site(world, machine) is { } site
                && production.StorageFor(world, site, item, cold, reach: reach) is null;

    #endregion

    static List<Store> StoresOf(World world)
    {
        var stores = new List<Store>();
        foreach (var machine in world.Machines.All)
        {
            if (machine is not { Data.IsStorage: true, Storage: { } grid }) continue;
            if (world.Buildings.Find(machine.Site) is { Complete: true } site) stores.Add(new(machine, grid, site.Owner, site.Position));
        }

        return stores;
    }
}
