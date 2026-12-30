using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// What the storages hold of a job's goods and whether they have room for more, worked out once per job and pass. Serial phases only.
/// </summary>
sealed class StockCheck(World world)
{
    /// <summary>
    /// A storage with its building's owner and place.
    /// </summary>
    readonly record struct Store(Machine Machine, Inventory Grid, int Owner, Vector3 Position);

    readonly List<Store> _stores = StoresOf(world);
    readonly Dictionary<(string Site, bool Haul, int Owner), (int Stock, bool Room)?> _known = [];
    readonly ItemFactory? _items = world.SystemOf<PopulationSystem>()?.Data.Items;

    /// <summary>
    /// How many of the goods of <paramref name="job"/> are stored and whether more fit; null for a job without goods. A hauling job counts its
    /// own storage, any other the storages of the building's owner within the game's job reach of it.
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
            found = haul ? OwnStorage(machine) : Goods(machine) is { } item ? Around(site.Position, site.Owner, item) : null;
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
    /// hauling, what the owner's storages and other machines within the game's supply range hold.
    /// </summary>
    public Func<string, float> Materials(Machine bench)
    {
        var known = new Dictionary<string, float>();

        return item => known.TryGetValue(item, out float has) ? has : known[item] = InBench(bench, item) + Carried(bench.Site, item) + InReach(bench, item);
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

    int Carried(string site, string item)
    {
        int has = 0;
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (world.Characters.Cold(slot) is not { Inventory: { } bag } cold) continue;
            if (cold.OperateSite != site && !cold.Jobs.Exists(j => j.Site == site)) continue;

            foreach (var held in ProductionSystem.Carried(bag, item)) has += held.Quantity;
        }

        return has;
    }

    int InReach(Machine bench, string item)
    {
        if (world.SystemOf<ProductionSystem>()?.Settings.AutoHaul != true || world.Buildings.Find(bench.Site) is not { } site) return 0;

        int has = 0;
        foreach (var store in _stores)
        {
            if (store.Owner != site.Owner || store.Machine.TakePriority == StoragePriority.Forbidden) continue;
            if (!ProductionSystem.InSourceRange(store.Position, site.Position)) continue;

            foreach (var held in store.Grid.Items)
                if (held.Record == item && held.Section == "main") has += held.Quantity;
        }

        foreach (var maker in world.Machines.Suppliers)
        {
            // The game never takes a bench's materials from another building of its own kind.
            if (maker.Data.IsStorage || maker.Data.Id == bench.Data.Id || !ProductionSystem.InSourceRange(maker.Position, site.Position)) continue;
            if (world.Buildings.Find(maker.Site)?.Owner != site.Owner) continue;

            if (maker.Output is { } output && output.Recipe.Item == item) has += output.Count;
            foreach (var done in maker.Craft?.Done ?? [])
                if (done.Record == item) has += done.Quantity;
        }

        return has;
    }

    static (int Stock, bool Room)? OwnStorage(Machine machine)
    {
        if (machine.Storage is not { } grid) return null;

        // A cell for a new stack, or a stack that takes one more.
        bool room = grid.FindCell("main", 1, 1, out _, out _) || grid.Items.Any(i => grid.HasRoomIn("main", i));

        return (grid.Items.Sum(i => i.Quantity), room);
    }

    (int Stock, bool Room) Around(Vector3 at, int owner, string item)
    {
        int stock = 0;
        bool room = false;
        var sample = _items?.Create(item);
        foreach (var store in _stores)
        {
            if (store.Owner != owner || Vector3.DistanceSquared(store.Position, at) >= ProductionSystem.JobRangeSq) continue;

            foreach (var held in store.Grid.Items)
                if (held.Record == item) stock += held.Quantity;
            room = room || sample is not null && store.Machine.Data.Accepts(item, sample.Type) && store.Grid.HasRoomIn("main", sample);
        }

        return (stock, room);
    }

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
