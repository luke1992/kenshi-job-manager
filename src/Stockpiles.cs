using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The resources a player marked in the Stock Overview mod as a stockpile, not to be spent. That mod keeps the marks; here is what they mean for the
/// work. Without it nothing is marked. Any thread.
/// </summary>
sealed class Stockpiles
{
    /// <summary>
    /// What the faction at a place in the roster has marked in the base of a key, "" for what is so in all of them; null for nothing.
    /// </summary>
    public IReadOnlySet<string>? At(World world, int place, string at) => world.SystemOf<IStockpiles>()?.StockpilesAt(place, at);

    /// <summary>
    /// What a player faction, by its index among all factions, has marked in the base of a key; null for nothing, or no such faction.
    /// </summary>
    public IReadOnlySet<string>? Of(World world, int faction, string at)
    {
        for (int i = 0; i < world.Players.Factions.Count; i++)
            if (world.Players.Factions[i].Index == faction) return At(world, i, at);

        return null;
    }

    /// <summary>
    /// What is marked where a building stands.
    /// </summary>
    public IReadOnlySet<string>? Where(World world, string site) => Of(world, world.Buildings.Find(site)?.Owner ?? -1, Bases.KeyOf(world, site));

    /// <summary>
    /// What the character's side has marked in the character's base.
    /// </summary>
    public IReadOnlySet<string>? Of(World world, CharacterCold cold) =>
        world.Players.OfCharacter(cold) is { } faction ? Of(world, faction.Index, world.SystemOf<JobSystem>()?.HomeOf(world, cold) ?? "") : null;

    /// <summary>
    /// The marks as they stand, for each faction those of all bases and of each: another list when any changed.
    /// </summary>
    public IReadOnlySet<string>?[] All(World world) =>
        [.. world.Players.Factions.SelectMany((f, i) => Bases.Of(world).For(f.Index).Select(b => b.Key).Prepend("").Select(key => At(world, i, key)))];

    #region What they stop

    /// <summary>
    /// Whether a machine may not make <paramref name="item"/> because it would use up a marked resource. A farm only waters its plants: it is left
    /// without water by its haulers, not kept from planting.
    /// </summary>
    public bool Stops(World world, string site, string item)
    {
        if (world.Machines.Find(site) is not { Farm: null } machine || Where(world, site) is not { } marked) return false;
        if (machine.Craft is null) return machine.Inputs.Any(i => i.Rate > 0 && marked.Contains(i.Item));

        return machine.Craft.Queue.Exists(j => j.Option.Item == item && j.Recipe.Inputs.Any(i => i.PerItem > 0 && marked.Contains(i.Item)));
    }

    /// <summary>
    /// Whether a character may use a storage for an item, or for any food when that is null: marked ones go into storages, not into machines, and do
    /// not come out.
    /// </summary>
    public bool Allows(World world, CharacterId who, string storage, StorageUse use, string? record)
    {
        if (!world.Characters.TryResolveNext(who, out int slot) || world.Characters.Cold(slot) is not { } cold) return true;
        if (Of(world, world.Players.OfCharacter(cold)?.Index ?? -1, Bases.KeyOf(world, storage)) is not { } marked) return true;
        if (use == StorageUse.Put) return record is null || !marked.Contains(record) || world.Machines.Find(storage) is not { Data.IsStorage: false };
        if (record is not null) return !marked.Contains(record);

        var food = world.Machines.Find(storage)?.Storage ?? world.Fixtures.Find(storage)?.Contents;
        bool animal = cold.Medical is { HasStatsObject: false };

        return food is null || food.Items.Exists(i => !marked.Contains(i.Record) && TownDutySystem.Edible(i, animal, cold.Race));
    }

    /// <summary>
    /// The marked materials each of the players' machines would use, for the windows.
    /// </summary>
    public IReadOnlyList<KeptView> View(World world)
    {
        if (All(world).All(m => m is null)) return [];

        var production = world.SystemOf<ProductionSystem>();
        var kept = new List<KeptView>();
        foreach (var machine in world.Machines.All)
        {
            if (world.Buildings.Find(machine.Site) is not { Complete: true } || Where(world, machine.Site) is not { } marked) continue;

            var uses = machine.Craft is not null ? production?.CraftOptions(world, machine.Site).SelectMany(o => o.IngredientRecords) ?? []
                : machine.Output is not null ? machine.Inputs.Select(i => i.Item) : [];
            string[] items = [.. uses.Where(marked.Contains).Distinct()];
            if (items.Length > 0) kept.Add(new(machine.Site, items));
        }

        return kept;
    }

    #endregion
}
