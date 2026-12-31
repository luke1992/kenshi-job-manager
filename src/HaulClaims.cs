using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Who fetches the goods of which machine, so that one character goes for them and the others find something else. The game sends every hauler to the
/// same goods, and all but the first turn back halfway. Only those who work by priority claim goods and leave out what another has claimed.
/// </summary>
sealed class HaulClaims
{
    /// <summary>
    /// How long, in ticks, goods wait for a character just sent for them that is not on its way yet.
    /// </summary>
    const int SentFor = 60;

    /// <summary>
    /// The character, by its lasting id, that fetches the goods of each machine. Changed in the serial phases only; the parallel think reads it.
    /// </summary>
    Dictionary<string, ulong> _claims = [];

    /// <summary>
    /// Looks again at who is on its way, first those who were before. Answers the characters whose goods another fetches already: their way has ended
    /// and they need other work.
    /// </summary>
    public HashSet<ulong> Look(World world, IReadOnlyDictionary<ulong, Worker> workers)
    {
        var claims = new Dictionary<string, ulong>();
        var lost = new HashSet<ulong>();
        var going = new List<(ulong Character, Worker Worker, int Slot, CharacterCold Cold, string? Source)>();
        foreach (var (character, worker) in workers)
        {
            if (!worker.Prioritised) continue;

            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;

            string? source = SourceOf(world, slot, cold);
            if (source is not null || world.Tick >= worker.SentAt + SentFor) worker.SentFor = null;
            if ((source ?? worker.SentFor) is not null) going.Add((character, worker, slot, cold, source));
        }

        foreach (var (character, worker, slot, cold, source) in going.OrderBy(g => _claims.GetValueOrDefault((g.Source ?? g.Worker.SentFor)!) == g.Character ? 0 : 1)
            .ThenBy(g => g.Character))
        {
            if (claims.TryAdd((source ?? worker.SentFor)!, character)) continue;

            worker.SentFor = null;
            lost.Add(character);
            if (source is null) continue;

            ProductionSystem.End(world, slot);
            DecisionSystem.Request(cold);
        }

        _claims = claims;

        return lost;
    }

    /// <summary>
    /// Claims the goods a character just given a "Hauling to" job will go for.
    /// </summary>
    public void Send(World world, ulong character, CharacterCold cold, Worker worker, string storage)
    {
        if (cold.Inventory is not { } inventory || world.Buildings.Find(storage) is not { } site || world.Machines.Find(storage) is not { Storage: not null } store) return;
        if (world.SystemOf<ProductionSystem>()?.HaulSource(world, cold, site, store, inventory) is not { } source || !_claims.TryAdd(source, character)) return;

        worker.SentFor = source;
        worker.SentAt = world.Tick;
    }

    /// <summary>
    /// The machine whose goods the character is on its way to; null for none, also with the goods on it already.
    /// </summary>
    static string? SourceOf(World world, int slot, CharacterCold cold) =>
        world.Characters.Next[slot].Task == (byte)CharacterTask.Haul && cold is { HaulTo: { } to, HaulSite: { } at, HaulItem: null } && at != to ? at : null;

    #region In the game's search

    /// <summary>
    /// The search for goods under way on this thread: the claims and who searches.
    /// </summary>
    [ThreadStatic]
    static (HaulClaims? Claims, ulong Character) s_search;

    /// <summary>
    /// Makes the game's search for goods to haul leave out those another fetches.
    /// </summary>
    public static void Watch(Harmony harmony)
    {
        harmony.Patch(Method("HaulSource"), new HarmonyMethod(typeof(HaulClaims), nameof(Begin)), finalizer: new HarmonyMethod(typeof(HaulClaims), nameof(Finish)));
        harmony.Patch(Method("Offers"), new HarmonyMethod(typeof(HaulClaims), nameof(IsFree)));
    }

    static System.Reflection.MethodInfo Method(string name) =>
        AccessTools.Method(typeof(ProductionSystem), name) ?? throw new MissingMethodException(nameof(ProductionSystem), name);

    static void Begin(World world, CharacterCold by) =>
        s_search = world.SystemOf<JobSystem>() is { } jobs && jobs.WorksByPriority(by) ? (jobs.Claims, by.LastingId.Value) : default;

    static void Finish() => s_search = default;

    static bool IsFree(Machine from, ref bool __result)
    {
        if (s_search.Claims is not { } claims || !claims._claims.TryGetValue(from.Site, out ulong character) || character == s_search.Character) return true;

        return __result = false;
    }

    #endregion
}
