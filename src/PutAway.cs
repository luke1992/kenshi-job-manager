using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// A character's way to the storages with what it carries and does not need.
/// </summary>
sealed class Trip
{
    /// <summary>
    /// The storage it walks to, the move order there and where that ends.
    /// </summary>
    public string Site = "";
    public OrderEntry? Order;
    public Vector3 Goal;

    /// <summary>
    /// The storages it went to, the one it walks to included. It goes to none twice.
    /// </summary>
    public readonly HashSet<string> Seen = [];
}

/// <summary>
/// Sends the characters who work by priority to the storages with goods and gear in their pack that they do not need. The game does that only for one
/// with no work at all, and never with gear. The walk is a move order of the game's, so any other order calls it off. Serial phases only.
/// </summary>
sealed class PutAway(World world)
{
    /// <summary>
    /// How long, in ticks, until one who stays at the same work goes again (three hours of game time), until a pack with nothing to put away is looked
    /// at again, and the least between two trips whatever happens (an hour).
    /// </summary>
    const int Every = 5400, LookEvery = 300, Rest = 1800;

    /// <summary>
    /// How near the end of its way, flat and in height, a character whose walk is over counts as there: the game's own test wants it to have stopped,
    /// and it is off to its work again the same moment.
    /// </summary>
    const float Near = 30, NearHeight = 15;

    /// <summary>
    /// The most storages of one trip.
    /// </summary>
    const int MostStops = 12;

    /// <summary>
    /// The game's water. It has no function that tells it is drunk, and stays with the character as food does.
    /// </summary>
    const string Water = "1914-gamedata.base";

    /// <summary>
    /// Sends the character on its way when it is time and there is something to put away, not farther than <paramref name="reach"/> when above 0.
    /// </summary>
    public void Start(int slot, CharacterCold cold, Worker worker, int reach)
    {
        if (worker.Trip is not null || world.Tick < worker.NextTrip || worker.TripFrom == worker.Doing && world.Tick < worker.NextRound) return;
        if (worker.Resting || !Free(cold, worker) || Treatment.Awaited(world, slot)) return;

        var trip = new Trip();
        if (Next(slot, cold, trip, reach) is { } site)
        {
            worker.Trip = trip;
            Walk(slot, cold, worker, site);
            return;
        }

        worker.TripFrom = worker.Doing;
        worker.NextRound = world.Tick + LookEvery;
    }

    /// <summary>
    /// Goes on with the trip of <paramref name="worker"/>: at a storage it puts in what goes there, and goes to the next one. One it cannot get to is
    /// left out.
    /// </summary>
    public void Step(int slot, CharacterCold cold, Worker worker, int reach)
    {
        var trip = worker.Trip!;
        bool walks = ReferenceEquals(cold.OrderQueue.Front, trip.Order);
        if (!Able(cold) || !walks && cold.OrderQueue.Count > 0)
        {
            End(worker);
            return;
        }

        if (worker.Resting || Treatment.Awaited(world, slot))
        {
            Treatment.StopWalk(world, slot, cold, trip.Order);
            worker.Trip = null;
            worker.TripFrom = worker.Doing;
            worker.NextRound = world.Tick + LookEvery;
            return;
        }

        if (Reaches(slot, trip.Site) || !walks && AtGoal(slot, trip.Goal))
        {
            if (world.Machines.Find(trip.Site) is { } store) PutIn(cold, store);
        }
        else if (walks)
        {
            return;
        }

        if (trip.Seen.Count < MostStops && Next(slot, cold, trip, reach) is { } site) Walk(slot, cold, worker, site);
        else End(worker);
    }

    void End(Worker worker)
    {
        worker.Trip = null;
        worker.TripFrom = worker.Doing;
        worker.NextTrip = world.Tick + Rest;
        worker.NextRound = world.Tick + Every;
    }

    #region Whether it can go

    static bool Able(CharacterCold cold) =>
        cold is { DiedTick: < 0, InCombat: false, IsImprisoned: false, Inventory: not null } && !CharacterFacts.Down(cold) && cold.Carrying.IsNone;

    /// <summary>
    /// Whether the character is at work that can wait a moment: no order of the player's, no goods under way, and nobody in need of it.
    /// </summary>
    bool Free(CharacterCold cold, Worker worker)
    {
        const CharacterOrders keep = CharacterOrders.Hold | CharacterOrders.Sneak;
        if (!Able(cold) || (cold.Orders & CharacterOrders.Jobs) == 0 || (cold.Orders & keep) != 0) return false;
        if (cold.OrderQueue.Count > 0 || !cold.FollowOrder.IsNone || cold.HaulSite is not null) return false;
        if (cold.InSomething == Meitou.Simulation.Locks.HeldState.Bed) return false;
        if (worker.Doing is null) return true;

        return ReservedJob.IndexIn(cold) is >= 0 and var at && WorkKinds.Of(world, cold.Jobs[at])
            is not (null or WorkKind.Medic or WorkKind.Engineer or WorkKind.Turrets or WorkKind.Rescue or WorkKind.Guard);
    }

    bool Reaches(int slot, string site) =>
        ContainerAccess.PlaceOf(world, site) is { } place && ContainerAccess.InReach(world, slot, site, world.Characters.Next[slot].Position, place);

    bool AtGoal(int slot, Vector3 goal)
    {
        var gap = world.Characters.Next[slot].Position - goal;

        return new Vector2(gap.X, gap.Z).Length() <= Near && Math.Abs(gap.Y) <= NearHeight;
    }

    void Walk(int slot, CharacterCold cold, Worker worker, string site)
    {
        var trip = worker.Trip!;
        var from = world.Characters.Next[slot].Position;
        trip.Goal = world.SystemOf<ProductionSystem>()?.MachineGoal(world, site, from) ?? world.Machines.Find(site)!.Position;
        world.GiveOrder(world.Characters.IdOf(slot), TaskType.MoveCusOrdered, point: trip.Goal);
        (trip.Site, trip.Order) = (site, cold.OrderQueue.Front);
        trip.Seen.Add(site);
        if (trip.Order is not { Row: TaskType.MoveCusOrdered }) End(worker);
    }

    #endregion

    #region What goes where

    /// <summary>
    /// The storage to go to: the nearest of those the character's goods belong in, but for those of the trip so far; null for none.
    /// </summary>
    string? Next(int slot, CharacterCold cold, Trip trip, int reach)
    {
        var from = world.Characters.Next[slot].Position;
        Machine[]? stores = null;
        Machine? next = null;
        foreach (var item in Spare(cold))
        {
            stores ??= [.. Stores(cold, from, reach).Where(m => !trip.Seen.Contains(m.Site))];
            if (BestFor(world, cold, stores, item) is { } store && (next is null || Far(store, from) < Far(next, from))) next = store;
        }

        return next?.Site;
    }

    static float Far(Machine store, Vector3 from) => Vector3.DistanceSquared(store.Position, from);

    /// <summary>
    /// The storages of its base the character may use in the game's job range, the nearest first.
    /// </summary>
    Machine[] Stores(CharacterCold cold, Vector3 from, int reach)
    {
        float range = reach > 0 ? Math.Min(ProductionSystem.JobRangeSq, (float)reach * reach) : ProductionSystem.JobRangeSq;

        var worker = world.SystemOf<JobSystem>()?.WorkerOf(cold);

        return [.. world.Machines.All.Where(m => m is { Storage: not null, Closed: false } && m.Data.IsStorageBuilding && Far(m, from) < range
                && world.Buildings.Find(m.Site) is { Complete: true } site && Fallback.Owns(world, cold, site.Owner) && Homes.Includes(world, worker, m.Site))
            .OrderBy(m => Far(m, from)).ThenBy(m => m.Site, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The storage with room for an item that the game's haulers would bring it to: of the highest priority, then the first of <paramref name="stores"/>, which come nearest first.
    /// </summary>
    public static Machine? BestFor(World world, CharacterCold cold, Machine[] stores, ItemInstance item) =>
        stores.Where(m => m.Data.Accepts(item.Record, item.Type) && m.Storage!.HasRoomIn("main", item))
            .Select(m => (Store: m, Rank: world.StorageRank(cold, m.Site, StorageUse.Put, item.Record)))
            .Where(m => m.Rank != StoragePriority.Forbidden).OrderByDescending(m => m.Rank).Select(m => m.Store).FirstOrDefault();

    /// <summary>
    /// Puts what the character can do without into a storage it stands at, as far as that takes it and has room.
    /// </summary>
    void PutIn(CharacterCold cold, Machine store)
    {
        var inventory = cold.Inventory!;
        bool moved = false;
        foreach (var item in Spare(cold).ToArray())
        {
            if (BestFor(world, cold, [store], item) is null) continue;

            var grid = inventory.Items.Exists(i => ReferenceEquals(i, item)) ? inventory : inventory.Backpack!.Contents!;
            var (section, x, y, quantity) = (item.Section, item.X, item.Y, item.Quantity);
            grid.Items.Remove(item);
            bool all = store.Storage!.Add(item);
            moved |= all || item.Quantity < quantity;
            if (all) continue;

            // What it has no room for goes back to its place.
            (item.Section, item.X, item.Y) = (section, x, y);
            grid.Items.Add(item);
        }

        if (moved) world.Machines.Touch();
    }

    #endregion

    #region What it can do without

    /// <summary>
    /// What the character carries loose and does not need: gear, unless its loadout wants it, and materials that none of its work uses. Food, medicine,
    /// tools, money, and the bolts of one with a crossbow stay.
    /// </summary>
    IEnumerable<ItemInstance> Spare(CharacterCold cold)
    {
        Machine[]? work = null;
        foreach (var item in cold.Inventory!.Items.Concat(cold.Inventory.Backpack?.Contents?.Items ?? []))
        {
            if (!ProductionSystem.InGrid(item) || item.Contents is { Items.Count: > 0 } || world.SystemOf<ILoadouts>()?.Wants(world, cold, item) == true) continue;

            if (item.Type == FcsRecordType.Item)
            {
                if (item.ItemFunction is not (0 or FeedSystem.RawFoodFunction) || item.Record == Water || IsAmmo(cold, item)) continue;
                work ??= [.. cold.Jobs.Select(j => j.Site is { } site ? world.Machines.Find(site) : null).OfType<Machine>().Distinct()];
                if (work.Any(m => Uses(m, item.Record))) continue;
            }

            yield return item;
        }
    }

    /// <summary>
    /// Whether the machine takes the material, for what it makes now or, at a bench, for anything it can make.
    /// </summary>
    bool Uses(Machine machine, string record) =>
        Array.Exists(machine.Inputs, i => i.Takes(record))
        || machine.Craft is not null && world.SystemOf<ProductionSystem>()?.CraftOptions(world, machine.Site).Any(o => o.IngredientRecords.Contains(record)) == true;

    /// <summary>
    /// Whether the item is shot by a crossbow the character wears.
    /// </summary>
    static bool IsAmmo(CharacterCold cold, ItemInstance item) =>
        cold.Fighter?.Crossbow?.Data is { } bow && Enumerable.Range(0, bow.AmmoCount).Any(k => bow.AmmoAt(k) == item.Record);

    #endregion
}
