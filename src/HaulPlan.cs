using System.Numerics;
using ColonyWindow;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Goods that wait in a machine: how many, the storages they belong in, and whether they are worth a trip now.
/// </summary>
sealed record Load(Machine Machine, IReadOnlyDictionary<string, string> Stores, int Count, bool Ready)
{
    /// <summary>
    /// Whether some of the goods belong in the storage at <paramref name="site"/>.
    /// </summary>
    public bool For(string site) => Stores.Values.Contains(site);
}

/// <summary>
/// A machine whose input takes <paramref name="Item"/>, and whether it has none left.
/// </summary>
sealed record Need(Machine Machine, string Item, bool Empty);

/// <summary>
/// What there is to haul, looked at once a second: the goods that wait with the storage each belongs in, and the machines short of a material. A few
/// pieces wait for more, unless a machine stands still for them. Built in the serial phases, read on any thread.
/// </summary>
sealed class HaulPlan
{
    /// <summary>
    /// How many pieces are a load.
    /// </summary>
    const int Enough = 5;

    /// <summary>
    /// The longest a smaller load waits, in ticks (three hours of game time), and where a machine other than a bench stands still for it (half an hour:
    /// a refinery uses up each piece at once, so it would call for every single one).
    /// </summary>
    const int LongestWait = 5400, ShortWait = 900;

    /// <summary>
    /// By machine, how many pieces it held at the last look and since when they wait.
    /// </summary>
    Dictionary<string, (int Count, long Since)> _waiting = [];

    /// <summary>
    /// The goods that wait, by the machine that holds them.
    /// </summary>
    public IReadOnlyDictionary<string, Load> Loads { get; private set; } = new Dictionary<string, Load>();

    /// <summary>
    /// The machines that take more of a material.
    /// </summary>
    public IReadOnlyList<Need> Needs { get; private set; } = [];

    /// <summary>
    /// Looks again. <paramref name="crew"/> are those who haul by priority; <paramref name="held"/> tells a machine that is to make no more; no
    /// machine needs what is in <paramref name="stockpiles"/>.
    /// </summary>
    public void Look(World world, IReadOnlyList<CharacterCold> crew, Func<Machine, bool> held, Stockpiles stockpiles)
    {
        var loads = new Dictionary<string, Load>();
        var needs = new List<Need>();
        var waiting = new Dictionary<string, (int Count, long Since)>();
        var items = world.SystemOf<PopulationSystem>()?.Data.Items;
        foreach (var hauler in crew.GroupBy(c => world.Players.OfCharacter(c)?.Index ?? -1).OrderBy(g => g.Key).Select(g => g.First()))
        {
            Machine[] own = [.. world.Machines.All.Where(m => world.Buildings.Find(m.Site) is { Complete: true } site && Fallback.Owns(world, hauler, site.Owner))];
            Machine[] stores = [.. own.Where(m => m is { Storage: not null, Closed: false } && m.Data.IsStorageBuilding)];
            var wanted = own.Where(m => !m.Data.IsStorage && !held(m))
                .SelectMany(m => stockpiles.Where(world, m.Site) is var marked ? NeedsOf(m).Where(n => marked?.Contains(n.Item) != true) : []).ToArray();
            needs.AddRange(wanted);
            foreach (var machine in own)
            {
                if (machine.Data.IsStorage || PiecesIn(machine) is not { Count: > 0 } pieces) continue;

                int count = pieces.Values.Sum();
                long since = _waiting.TryGetValue(machine.Site, out var before) && count >= before.Count ? before.Since : world.Tick;
                waiting[machine.Site] = (count, since);
                bool ready = count >= Enough || Full(machine) || world.Tick - since >= Wait(world, machine, pieces, wanted, stores);
                loads[machine.Site] = new(machine, StoresFor(world, hauler, machine, pieces.Keys, stores, items), count, ready);
            }
        }

        (_waiting, Loads, Needs) = (waiting, loads, needs);
    }

    /// <summary>
    /// The finished pieces in a machine, by item.
    /// </summary>
    static Dictionary<string, int> PiecesIn(Machine machine)
    {
        var pieces = new Dictionary<string, int>();
        if (machine.Output is { Count: > 0 } output) pieces[output.Recipe.Item] = output.Count;
        foreach (var done in machine.Craft?.Done ?? []) pieces[done.Record] = pieces.GetValueOrDefault(done.Record) + done.Quantity;

        return pieces;
    }

    static bool Full(Machine machine) => machine.Output is { Full: true } || machine.Craft is { } craft && ProductionSystem.CraftFull(craft);

    static IEnumerable<Need> NeedsOf(Machine machine) => machine.Craft is { NextCraft: null } ? []
        : machine.Inputs.Where(i => i is { FillRoom: > 0, Idle: false }).Select(i => new Need(machine, i.Item, i.Count == 0));

    /// <summary>
    /// How long the pieces in a machine wait for more: not at all when a bench stands still for one and no storage near it has any.
    /// </summary>
    static int Wait(World world, Machine machine, Dictionary<string, int> pieces, Need[] needs, Machine[] stores)
    {
        int wait = LongestWait;
        foreach (var need in needs)
        {
            if (!need.Empty || !pieces.ContainsKey(need.Item) || !ProductionSystem.InSourceRange(machine.Position, need.Machine.Position)) continue;
            if (!Bases.Same(world, machine.Site, need.Machine.Site)) continue;
            if (stores.Any(s => ProductionSystem.InSourceRange(s.Position, need.Machine.Position) && ProductionSystem.StorageHolds(s.Storage!, need.Item))) continue;
            if (need.Machine.Craft is not null) return 0;

            wait = ShortWait;
        }

        return wait;
    }

    /// <summary>
    /// The storage each item in a machine belongs in: of those of its base with room, the one of the highest priority, then the nearest to the machine.
    /// </summary>
    static Dictionary<string, string> StoresFor(World world, CharacterCold hauler, Machine machine, IEnumerable<string> records, Machine[] stores,
        ItemFactory? items)
    {
        var found = new Dictionary<string, string>();
        Machine[]? near = null;
        foreach (string record in records)
        {
            if (items?.Create(record, 1) is not { } unit) continue;

            near ??= [.. stores.Where(s => ProductionSystem.InFinderRange(s.Position, machine.Position) && Bases.Same(world, s.Site, machine.Site))
                .OrderBy(s => Vector3.DistanceSquared(s.Position, machine.Position)).ThenBy(s => s.Site, StringComparer.Ordinal)];
            if (PutAway.BestFor(world, hauler, near, unit) is { } store) found[record] = store.Site;
        }

        return found;
    }
}
