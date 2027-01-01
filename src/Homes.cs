using ColonyWindow;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The base each character belongs to: it works by priority, hauls and is equipped there alone. A squad has one, and a character may have another of its
/// own. Serial phases only, but for <see cref="Includes"/>.
/// </summary>
static class Homes
{
    /// <summary>
    /// How far from a base a character without one may be to get it, in world units: as far as the game lets it go to work.
    /// </summary>
    static readonly float Within = MathF.Sqrt(ProductionSystem.JobRangeSq);

    /// <summary>
    /// Whether a building is where the character works: in its base, or in none, and not one the player took out of the lists. Any thread.
    /// </summary>
    public static bool Includes(World world, Worker? worker, string site) => !Bases.IsRemoved(world, site) && InHome(world, worker, site);

    static bool InHome(World world, Worker? worker, string site) =>
        worker?.Home is not { Length: > 0 } home || Bases.KeyOf(world, site) is var at && (at.Length == 0 || at == home);

    /// <summary>
    /// Gives a base to all the players' characters that have none yet: the one of their squad, or the nearest. One that changes squad goes with the new one, and one
    /// whose base is gone gets another. <paramref name="workerOf"/> answers what is kept of a character, null when nothing can be now.
    /// </summary>
    public static void Settle(World world, Func<int, Worker?> workerOf)
    {
        var bases = Bases.Of(world);
        if (bases.All.Count == 0) return;

        var squads = new Dictionary<int, List<(int Slot, int Faction, Worker Worker)>>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (!world.Characters.Next[slot].Alive || world.Characters.Cold(slot) is not { DiedTick: < 0 } cold || SquadRegistry.IsAnimal(cold)) continue;
            if (world.Players.OfCharacter(cold)?.Index is not { } faction || workerOf(slot) is not { } worker) continue;

            if (worker.Home is { Length: > 0 } gone && bases.Find(faction, gone) is null) (worker.Home, worker.OwnHome) = (null, false);
            if (worker.Squad is { } before && before != cold.SquadId && !worker.OwnHome) worker.Home = null;
            worker.Squad = cold.SquadId;
            if (!squads.TryGetValue(cold.SquadId, out var members)) squads[cold.SquadId] = members = [];
            members.Add((slot, faction, worker));
        }

        foreach (var members in squads.Values)
        {
            if (members.TrueForAll(m => m.Worker.Home is not null)) continue;

            string? home = HomeOf(members.Select(m => m.Worker));
            foreach (var (slot, faction, worker) in members)
                if (worker.Home is null) Move(worker, home ?? bases.Near(faction, world.Characters.Next[slot].Position, Within)?.Key, own: false);
        }
    }

    /// <summary>
    /// The base of a squad: the one most of it has that follow the squad; null while none has any.
    /// </summary>
    public static string? HomeOf(IEnumerable<Worker> squad) => squad.Where(w => !w.OwnHome && w.Home is not null).GroupBy(w => w.Home!)
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;

    /// <summary>
    /// Gives a character another base. It does not set out for one that is far away: that is the player's to order.
    /// </summary>
    public static void Move(Worker worker, string? home, bool own)
    {
        worker.OwnHome = own;
        if (worker.Home == home) return;

        worker.Home = home;
        worker.Near = worker.NearWork = worker.Strayed = false;
        worker.SettledUntil = 0;
    }
}
