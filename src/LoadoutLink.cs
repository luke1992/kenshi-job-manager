using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace JobManager;

/// <summary>
/// The loadouts of the Loadout Manager mod, when it is there. It is found by name while the game runs, not declared as a dependency: the game
/// would refuse this mod when the other stands below it in the load order.
/// </summary>
sealed class LoadoutLink
{
    /// <summary>
    /// The system of the other mod that keeps the loadouts, and its method that lists a faction's: its place in the roster in; each loadout's id
    /// and name, and for each allowed item its slot, the slot's name, its record and its lowest and highest quality out.
    /// </summary>
    const string SystemName = "LoadoutManager.LoadoutSystem", MethodName = "SetsOf";

    /// <summary>
    /// Its method that tells whether a character is still to put on an item it carries.
    /// </summary>
    const string WantsName = "Wants";

    /// <summary>
    /// The world last looked in, and the method found there; null for none.
    /// </summary>
    World? _world;
    Func<int, IReadOnlyList<(int, string, IReadOnlyList<(int, string, string, int, int)>)>>? _sets;
    Func<World, CharacterCold, ItemInstance, bool>? _wants;

    /// <summary>
    /// The loadouts of the faction at <paramref name="place"/>; null without the other mod, or with a version of it that cannot tell.
    /// </summary>
    public IReadOnlyList<LoadoutSet>? Of(World world, int place)
    {
        Find(world);

        return _sets?.Invoke(place).Select(s => new LoadoutSet(s.Item1, s.Item2,
            [.. s.Item3.GroupBy(i => (Slot: i.Item1, Name: i.Item2)).OrderBy(g => g.Key.Slot)
                .Select(g => new LoadoutSlot(g.Key.Slot, g.Key.Name, [.. g.Select(i => new LoadoutItem(i.Item3, i.Item4, i.Item5))]))])).ToList();
    }

    /// <summary>
    /// Whether the character's loadout has a use for an item it carries; false without the other mod.
    /// </summary>
    public bool Wants(World world, CharacterCold cold, ItemInstance item)
    {
        Find(world);

        return _wants?.Invoke(world, cold, item) == true;
    }

    void Find(World world)
    {
        if (ReferenceEquals(world, _world)) return;

        _world = world;
        object? system = world._systems.Find(system => system.GetType().FullName == SystemName);
        var type = system?.GetType();
        _sets = type?.GetMethod(MethodName, [typeof(int)])
            ?.CreateDelegate(typeof(Func<int, IReadOnlyList<(int, string, IReadOnlyList<(int, string, string, int, int)>)>>), system)
            as Func<int, IReadOnlyList<(int, string, IReadOnlyList<(int, string, string, int, int)>)>>;
        _wants = type?.GetMethod(WantsName, [typeof(World), typeof(CharacterCold), typeof(ItemInstance)])
            ?.CreateDelegate(typeof(Func<World, CharacterCold, ItemInstance, bool>), system) as Func<World, CharacterCold, ItemInstance, bool>;
    }
}

/// <summary>
/// A loadout with the slots it has something for.
/// </summary>
sealed record LoadoutSet(int Id, string Name, IReadOnlyList<LoadoutSlot> Slots);

/// <summary>
/// A slot of a loadout and the items allowed there.
/// </summary>
sealed record LoadoutSlot(int Slot, string Name, IReadOnlyList<LoadoutItem> Items);

/// <summary>
/// An allowed item with its lowest and highest quality, the game's six grades.
/// </summary>
readonly record struct LoadoutItem(string Record, int Min, int Max);
