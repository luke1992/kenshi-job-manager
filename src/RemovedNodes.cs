using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The resources of the land the player took out of the lists. The game makes a rock a building of the faction for good once one of its characters has
/// worked it, and offers no way to give it up. One taken out is no machine and no base of its own any more, and nobody works it by priority.
/// </summary>
sealed class RemovedNodes
{
    /// <summary>
    /// Their sites; replaced whole at each change. The other mods compare it with the one they read before.
    /// </summary>
    public IReadOnlySet<string> Sites { get; private set; } = new SortedSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The mark of a resource of the land in the game's buildings: the map grows it, nobody builds it.
    /// </summary>
    const string NodeMark = "is foliage";

    /// <summary>
    /// Whether a machine is a resource of the land and not something built.
    /// </summary>
    static bool IsNode(World world, Machine machine) => world.SystemOf<ProductionSystem>()?._db.Find(machine.Data.Id)?.GetBool(NodeMark) == true;

    /// <summary>
    /// Takes one of the giver's out or puts it back; the jobs there end for its characters. False when it changes nothing.
    /// </summary>
    public bool Change(World world, SetRemoved command)
    {
        if (world.Players.SeatOf(command)?.Faction is not { } faction || world.Buildings.Find(command.Site)?.Owner != faction.Index) return false;
        if (world.Machines.Find(command.Site) is not { } machine || !IsNode(world, machine) || !Set(command.Site, command.Removed)) return false;
        if (!command.Removed) return true;

        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (world.Characters.Cold(slot) is not { DiedTick: < 0 } cold || !faction.Includes(cold)) continue;

            for (int k = cold.Jobs.Count - 1; k >= 0; k--)
                if (cold.Jobs[k].Site == command.Site) ProductionSystem.RemoveJob(world, slot, k);
        }

        return true;
    }

    /// <summary>
    /// Puts back one the player gives a job at. False when it was not out.
    /// </summary>
    public bool PutBack(string? site) => site is not null && Set(site, false);

    bool Set(string site, bool removed)
    {
        if (Sites.Contains(site) == removed) return false;

        var sites = new SortedSet<string>(Sites, StringComparer.Ordinal);
        if (removed) sites.Add(site);
        else sites.Remove(site);
        Sites = sites;
        return true;
    }

    /// <summary>
    /// The players' resources of the land, each with whether it is out.
    /// </summary>
    public NodeView[] View(World world) =>
        [.. world.Machines.All.Where(m => world.Buildings.Find(m.Site) is { Complete: true } site && world.Players.IsHuman(site.Owner) && IsNode(world, m))
            .Select(m => new NodeView(m.Site, Sites.Contains(m.Site)))];

    public void Write(BinaryWriter writer)
    {
        writer.Write(Sites.Count);
        foreach (string site in Sites) writer.Write(site);
    }

    public void Read(BinaryReader reader) => Sites = new SortedSet<string>(Wire.ReadList(reader, r => r.ReadString()), StringComparer.Ordinal);

    public void Clear() => Sites = new SortedSet<string>(StringComparer.Ordinal);

    public void Hash(ref StateHasher hasher)
    {
        foreach (string site in Sites)
            foreach (char c in site) hasher.Add((int)c);
    }
}
