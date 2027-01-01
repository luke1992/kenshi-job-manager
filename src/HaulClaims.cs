using System.Numerics;
using ColonyWindow;
using HarmonyLib;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The hauls of those who work by priority. One character goes for the goods of a machine, where the game sends every hauler to the same ones; they go
/// to the storage they belong in; and with goods on it a character also stops at what lies on the way: machines with more for the same storage, and
/// machines short of what it carries.
/// </summary>
sealed class HaulClaims
{
    /// <summary>
    /// How long, in ticks, goods wait for a character just sent for them that is not on its way yet.
    /// </summary>
    const int SentFor = 60;

    /// <summary>
    /// The most stops of one trip after the first.
    /// </summary>
    const int MostStops = 6;

    /// <summary>
    /// The character, by its lasting id, that is on its way to each machine. Changed in the serial phases only; the parallel think reads it.
    /// </summary>
    Dictionary<string, ulong> _claims = [];

    /// <summary>
    /// What there is to haul.
    /// </summary>
    public HaulPlan Plan { get; } = new();

    /// <summary>
    /// A character on its way to a machine, or just sent to one.
    /// </summary>
    readonly record struct Going(ulong Character, Worker Worker, int Slot, CharacterCold Cold, string? Heads)
    {
        public string Site => (Heads ?? Worker.SentFor)!;
    }

    #region Who goes where

    /// <summary>
    /// Looks again at who is on its way, first those who were before, and gives those who just took goods their next stop. Answers the characters whose
    /// goods another fetches already: their way has ended and they need other work.
    /// </summary>
    public HashSet<ulong> Look(World world, IReadOnlyDictionary<ulong, Worker> workers)
    {
        var claims = new Dictionary<string, ulong>();
        var lost = new HashSet<ulong>();
        var going = new List<Going>();
        var loaded = new List<Going>();
        foreach (var (character, worker) in workers.OrderBy(w => w.Key))
        {
            if (!worker.Prioritised) continue;

            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;

            string? heads = HeadsFor(world, slot, cold);
            if (heads is not null || world.Tick >= worker.SentAt + SentFor) worker.SentFor = null;
            var one = new Going(character, worker, slot, cold, heads);
            if ((heads ?? worker.SentFor) is not null) going.Add(one);
            if (TurnsToStorage(world, slot, cold, worker)) loaded.Add(one);
        }

        foreach (var one in going.OrderBy(g => _claims.GetValueOrDefault(g.Site) == g.Character ? 0 : 1).ThenBy(g => g.Character))
            if (!claims.TryAdd(one.Site, one.Character) && Yield(world, one)) lost.Add(one.Character);

        _claims = claims;
        foreach (var one in loaded) GoOn(world, one);

        return lost;
    }

    /// <summary>
    /// Ends the way of a character to a machine another goes to; false for one with goods on it, which takes them to their storage.
    /// </summary>
    static bool Yield(World world, Going one)
    {
        one.Worker.SentFor = null;
        if (one.Heads is null) return true;

        if (one.Cold.HaulTo is { } to && world.Machines.Find(to) is { } store && Carried(world, one.Cold, store).Any())
        {
            one.Cold.HaulSite = to;
            return false;
        }

        ProductionSystem.End(world, one.Slot);
        DecisionSystem.Request(one.Cold);

        return true;
    }

    /// <summary>
    /// Claims the goods a character just given a "Hauling to" job will go for.
    /// </summary>
    public void Send(World world, ulong character, CharacterCold cold, Worker worker, string target)
    {
        if (world.Buildings.Find(target) is not { } site || world.Machines.Find(target) is not { } machine) return;
        if (SourceFor(world, cold, site, machine) is not { } source || !_claims.TryAdd(source, character)) return;

        worker.SentFor = source;
        worker.SentAt = world.Tick;
    }

    /// <summary>
    /// The machine whose goods the character would fetch for a storage or for a machine to fill; null for none, or for those of a storage.
    /// </summary>
    static string? SourceFor(World world, CharacterCold cold, BuildSite site, Machine target)
    {
        if (world.SystemOf<ProductionSystem>() is not { } production || cold.Inventory is not { } inventory) return null;
        if (target.Storage is not null) return production.HaulSource(world, cold, site, target, inventory);

        foreach (var input in target.Inputs)
            if (input.FillRoom > 0 && production.NearestSource(world, site, input.Item, cold) is { } source) return IsStorage(world, source) ? null : source;

        return null;
    }

    /// <summary>
    /// The machine the character is on its way to on a haul: for its goods, or to bring it some; null for none, also on the way to the storage.
    /// </summary>
    static string? HeadsFor(World world, int slot, CharacterCold cold)
    {
        var task = (CharacterTask)world.Characters.Next[slot].Task;
        if (task == CharacterTask.Haul) return cold is { HaulTo: { } to, HaulSite: { } at, HaulItem: null } && at != to ? at : null;

        return task == CharacterTask.Operate && Fills(cold) && cold is { HaulFetch: not null, HaulSite: { } from } && !IsStorage(world, from) ? from : null;
    }

    static bool IsStorage(World world, string site) => world.Machines.Find(site)?.Data.IsStorage == true;

    /// <summary>
    /// Whether the character runs a "Hauling to" job.
    /// </summary>
    static bool Fills(CharacterCold cold) => cold.Running is { Row: TaskType.OperateStorage };

    /// <summary>
    /// How far it is for the character to the goods for the storage and on to it, by the goods it would go for; null for none.
    /// </summary>
    public float? WayFor(ulong character, Vector3 from, Machine store)
    {
        float? best = null;
        float nearest = float.MaxValue;
        foreach (var (site, load) in Plan.Loads)
        {
            if (!load.Ready || !load.For(store.Site) || _claims.TryGetValue(site, out ulong other) && other != character) continue;

            float gap = Vector3.Distance(load.Machine.Position, store.Position);
            if (gap >= nearest) continue;

            nearest = gap;
            best = gap + Vector3.Distance(from, load.Machine.Position);
        }

        return best;
    }

    #endregion

    #region The next stop

    /// <summary>
    /// Whether the character has just turned to the storage its haul by priority goes to, with a stop left.
    /// </summary>
    static bool TurnsToStorage(World world, int slot, CharacterCold cold, Worker worker)
    {
        string? leg = (CharacterTask)world.Characters.Next[slot].Task == CharacterTask.Haul && cold is { HaulTo: not null, HaulItem: null } ? cold.HaulSite : null;
        if (leg is null) worker.Stops.Clear();
        bool turned = leg is not null && leg == cold.HaulTo && worker.Leg != leg;
        worker.Leg = leg;

        return turned && worker.Stops.Count < MostStops && cold.Running is { Source: TaskSource.Job, Row: TaskType.OperateStorage } run
            && run.Job >= 0 && run.Job == ReservedJob.IndexIn(cold);
    }

    /// <summary>
    /// Sends a character with goods on it to the stop that lengthens its way the least, if one is worth it.
    /// </summary>
    void GoOn(World world, Going one)
    {
        var (character, worker, slot, cold, _) = one;
        if (cold.Inventory is not { } inventory || world.Machines.Find(cold.HaulTo!) is not { } store) return;

        var carried = Carried(world, cold, store).Select(i => i.Record).ToHashSet();
        if (carried.Count == 0) return;

        var from = world.Characters.Next[slot].Position;
        float straight = Vector3.Distance(from, store.Position);
        Machine? next = null;
        float least = float.MaxValue;
        foreach (var (machine, share) in StopsFor(world, cold, inventory, store, carried))
        {
            if (_claims.ContainsKey(machine.Site) || worker.Stops.Contains(machine.Site)) continue;

            float home = Vector3.Distance(machine.Position, store.Position);
            float detour = Vector3.Distance(from, machine.Position) + home - straight;
            if (detour > home * share || detour > least || detour == least && string.CompareOrdinal(machine.Site, next?.Site) >= 0) continue;

            (next, least) = (machine, detour);
        }

        if (next is null) return;

        worker.Stops.Add(next.Site);
        worker.Leg = next.Site;
        _claims[next.Site] = character;
        cold.HaulSite = next.Site;
    }

    /// <summary>
    /// The machines a character on its way to <paramref name="store"/> may stop at, with the longest detour each is worth as a share of its distance
    /// from the storage: a trip of its own would take twice that distance.
    /// </summary>
    IEnumerable<(Machine Machine, float Share)> StopsFor(World world, CharacterCold cold, Inventory inventory, Machine store, HashSet<string> carried)
    {
        foreach (var need in Plan.Needs)
            if (carried.Contains(need.Item) && IsOwn(world, cold, need.Machine, store) && RoomFor(need.Machine, need.Item) > 0) yield return (need.Machine, need.Empty ? 2 : 0.5f);

        var production = world.SystemOf<ProductionSystem>();
        foreach (var load in Plan.Loads.Values)
            if (load.For(store.Site) && IsOwn(world, cold, load.Machine, store) && production?.Offers(load.Machine, store, inventory) == true)
                yield return (load.Machine, load.Ready ? 1 : 0.5f);
    }

    /// <summary>
    /// Whether a machine is the character's faction's, and near the storage in the same base: the faction's others may be across the map.
    /// </summary>
    static bool IsOwn(World world, CharacterCold cold, Machine machine, Machine store) =>
        world.Buildings.Find(machine.Site) is { Complete: true } site && Fallback.Owns(world, cold, site.Owner)
        && ProductionSystem.InSourceRange(machine.Position, store.Position) && Bases.Same(world, machine.Site, store.Site);

    static int RoomFor(Machine machine, string item) => machine.Inputs.Where(i => i.Takes(item)).Sum(i => i.FillRoom);

    /// <summary>
    /// The goods on the character that go to the storage.
    /// </summary>
    static IEnumerable<ItemInstance> Carried(World world, CharacterCold cold, Machine store) =>
        cold.Inventory is { } inventory ? ProductionSystem.Delivered(world, cold, inventory, store, ditch: false) : [];

    #endregion

    #region In the game's hauling

    /// <summary>
    /// The search for goods under way on this thread: the claims, who searches and the storage it is for, null for a machine to fill.
    /// </summary>
    [ThreadStatic]
    static (HaulClaims? Claims, ulong Character, string? Storage) s_search;

    /// <summary>
    /// Makes the game's searches for goods to haul leave out those another fetches, those that wait for more and those that belong elsewhere, and its
    /// haulers bring materials to the machines they stop at.
    /// </summary>
    public static void Watch(Harmony harmony)
    {
        var finish = new HarmonyMethod(typeof(HaulClaims), nameof(Finish));
        harmony.Patch(Method("HaulSource"), new HarmonyMethod(typeof(HaulClaims), nameof(Begin)), finalizer: finish);
        harmony.Patch(Method("Offers"), new HarmonyMethod(typeof(HaulClaims), nameof(IsFree)));
        harmony.Patch(Method("AutoWork"), new HarmonyMethod(typeof(HaulClaims), nameof(BeginFill)), finalizer: finish);
        harmony.Patch(Method("NearestSource"), postfix: new HarmonyMethod(typeof(HaulClaims), nameof(LeaveSmall)));
        harmony.Patch(Method("TakeForHaul"), new HarmonyMethod(typeof(HaulClaims), nameof(Feed)));
    }

    static System.Reflection.MethodInfo Method(string name) =>
        AccessTools.Method(typeof(ProductionSystem), name) ?? throw new MissingMethodException(nameof(ProductionSystem), name);

    static void Begin(World world, CharacterCold by, BuildSite storage) => s_search = SearchOf(world, by, storage.Id) is { } claims ? (claims, by.LastingId.Value, storage.Id) : default;

    static void BeginFill(World world, BuildSite site, CharacterCold cold) =>
        s_search = SearchOf(world, cold, site.Id) is { } claims ? (claims, cold.LastingId.Value, null) : default;

    static void Finish() => s_search = default;

    /// <summary>
    /// The claims a character's search heeds; null for one without work by priority, and for a haul the player gave, which goes as the game does it.
    /// </summary>
    static HaulClaims? SearchOf(World world, CharacterCold cold, string site)
    {
        if (world.SystemOf<JobSystem>() is not { } jobs || !jobs.WorksByPriority(cold) || cold.OrderQueue.Count > 0) return null;

        return cold.Jobs.Exists(j => j.Site == site && j.Type == TaskType.OperateStorage && ReservedJob.RoleOf(j) is null && !ReferenceEquals(j, Fallback.Asked)) ? null : jobs.Claims;
    }

    static bool IsFree(Machine from, ref bool __result)
    {
        if (s_search is not { Claims: { } claims, Storage: { } storage } search) return true;
        if (claims._claims.TryGetValue(from.Site, out ulong character)) return character == search.Character || (__result = false);

        return claims.Plan.Loads.TryGetValue(from.Site, out var load) && load.Ready && load.For(storage) || (__result = false);
    }

    /// <summary>
    /// Leaves out the goods of a machine as a source for another to fill while they are few or another fetches them.
    /// </summary>
    static void LeaveSmall(World world, BuildSite from, CharacterCold fetcher, ref string? __result)
    {
        if (__result is not { } source || IsStorage(world, source)) return;

        var claims = s_search.Claims ?? (Fills(fetcher) ? SearchOf(world, fetcher, from.Id) : null);
        if (claims is null) return;

        bool free = Bases.Same(world, source, from.Id) && (claims._claims.TryGetValue(source, out ulong character) ? character == fetcher.LastingId.Value
            : claims.Plan.Loads.TryGetValue(source, out var load) && load.Ready);
        if (!free) __result = null;
    }

    /// <summary>
    /// Puts what a hauler carries into the inputs of the machine it stops at on the way to <paramref name="store"/>, before it takes goods there.
    /// </summary>
    static void Feed(World world, Inventory inv, Machine there, Machine store)
    {
        if (world.SystemOf<JobSystem>() is not { } jobs || !jobs.Claims._claims.TryGetValue(there.Site, out ulong character)) return;

        var id = world.LastingIds.Find(new(character));
        if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold || !ReferenceEquals(cold.Inventory, inv)) return;

        var marked = jobs.Stockpiles.Where(world, there.Site);
        var goods = Carried(world, cold, store).Where(i => marked?.Contains(i.Record) != true && RoomFor(there, i.Record) > 0).ToList();
        if (goods.Count == 0) return;

        ProductionSystem.DepositInputs(inv, there, goods);
        world.Machines.Touch();
    }

    #endregion
}
