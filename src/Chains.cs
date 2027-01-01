using System.Security.Cryptography;
using System.Text;
using ColonyWindow;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Makes the materials the benches lack, when a faction wants that: a line for the material goes to a bench of the base that can make it, and for what
/// that one lacks in turn. A line stays while what it is for is still to be made. A machine that makes one thing, held because there is enough of it, is
/// let go on until there is enough for the benches too. Serial phases only.
/// </summary>
sealed class Chains
{
    /// <summary>
    /// How many steps back a chain goes, for how many pieces it makes materials at a time, and the most of one material.
    /// </summary>
    const int Deepest = 5, Batch = 5, MostUnits = 100;

    /// <summary>
    /// A line of a chain: its faction's place in the roster, its bench and the item, and the bench and item it is for.
    /// </summary>
    sealed record Link(int Place, string Site, Guid Line, string Item, string ForSite, string ForItem);

    /// <summary>
    /// Something to be made that takes materials: how many pieces are left, and what there is of a material for it; without the latter all are lacking.
    /// </summary>
    sealed record Wish(string Site, string Item, int Pieces, IReadOnlyList<CraftInput> Inputs, Func<string, float>? Has);

    /// <summary>
    /// The factions that want it, by their place in the roster, with the keys of the bases, "" for all.
    /// </summary>
    readonly SortedSet<(int Place, string Base)> _on = new(Comparer<(int Place, string Base)>.Create((a, b) =>
        a.Place != b.Place ? a.Place.CompareTo(b.Place) : string.CompareOrdinal(a.Base, b.Base)));

    bool IsOn(int place, string at) => _on.Contains((place, "")) || _on.Contains((place, at));

    List<Link> _links = [];

    /// <summary>
    /// The least a machine of one product is to make of it, whatever its own limit, by its building.
    /// </summary>
    public IReadOnlyDictionary<string, int> Least { get; private set; } = new Dictionary<string, int>();

    /// <summary>
    /// Whether a line is a chain's: how many it makes is not changed at the bench.
    /// </summary>
    public bool Owns(Guid line) => _links.Exists(l => l.Line == line);

    /// <summary>
    /// Turns the chains of a faction in a base, "" for all, on or off; off, its lines go.
    /// </summary>
    public void Switch(World world, BenchLines benches, int place, string at, bool on)
    {
        if (at.Length == 0) _on.RemoveWhere(o => o.Place == place);
        else if (!on && _on.Remove((place, "")))
            foreach (var other in Bases.Of(world).For(world.Players.Factions[place].Index)) _on.Add((place, other.Key));

        if (on) _on.Add((place, at));
        else _on.Remove((place, at));
        Keep(world, benches, place, [.. _links.Where(l => l.Place == place && IsOn(place, Bases.KeyOf(world, l.Site))).Select(l => l.Line)]);
    }

    public IReadOnlyList<ChainView> View() => [.. _links.Select(l => new ChainView(l.Line, l.ForSite, l.ForItem))];

    /// <summary>
    /// The factions that want chains, as the game counts factions, and where.
    /// </summary>
    public IReadOnlyList<ChainingView> Chaining(World world) =>
        [.. _on.Where(o => o.Place < world.Players.Factions.Count).Select(o => new ChainingView(world.Players.Factions[o.Place].Index, o.Base))];

    #region The regular look

    /// <summary>
    /// Brings the chains up to date with what the benches lack; <paramref name="offers"/> answers what a faction's benches can make.
    /// </summary>
    public void Look(World world, BenchLines benches, StockCheck stock, Stockpiles stockpiles, Func<PlayerFaction, ILookup<string, SetOrders.Offer>> offers)
    {
        var least = new Dictionary<string, int>();
        foreach (var one in _on.Where(o => o.Base.Length > 0 && o.Place < world.Players.Factions.Count).ToArray())
        {
            // With one base left the window has no choice of bases: it goes on for all.
            if (Bases.Of(world).Only(world.Players.Factions[one.Place].Index)?.Key != one.Base) continue;

            _on.Remove(one);
            _on.Add((one.Place, ""));
        }

        foreach (int place in _on.Select(o => o.Place).Distinct().Where(p => p < world.Players.Factions.Count).ToArray())
        {
            var faction = world.Players.Factions[place];
            var makers = world.Machines.All.Where(m => m is { Craft: null, Output: not null, Data.IsStorage: false } && world.Buildings.Find(m.Site) is { Complete: true } s && s.Owner == faction.Index && !Bases.IsRemoved(world, m.Site))
                .ToLookup(m => m.Output!.Recipe.Item, StringComparer.Ordinal);
            Look(world, benches, stock, at => stockpiles.At(world, place, at), place, faction, offers(faction), makers, least);
        }

        Least = least;
    }

    void Look(World world, BenchLines benches, StockCheck stock, Func<string, IReadOnlySet<string>?> kept, int place, PlayerFaction faction, ILookup<string, SetOrders.Offer> offers,
        ILookup<string, Machine> makers, Dictionary<string, int> least)
    {
        var wanted = benches.Wanted(world).Where(w => world.Buildings.Find(w.Site)?.Owner == faction.Index).ToList();
        var own = wanted.Where(w => _links.Exists(l => l.Line == w.Line)).ToDictionary(w => w.Line);
        List<Wish> wishes = [.. wanted.Where(w => !own.ContainsKey(w.Line)).Select(w => WishOf(world, stock, w))];
        var needs = new Dictionary<(string Town, string Item), (float Units, Wish For)>();
        var held = new HashSet<Guid>();

        for (int depth = 0; depth < Deepest && wishes.Count > 0; depth++)
        {
            var next = new List<Wish>();
            foreach (var wish in wishes)
                foreach (var input in wish.Inputs)
                {
                    if (input.PerItem <= 0 || TownOf(world, wish.Site) is not { } town || !IsOn(place, town) || kept(town)?.Contains(input.Item) == true) continue;

                    bool lacks = wish.Has is null || wish.Has(input.Item) + BenchLines.Trifle < input.PerItem;
                    bool known = needs.TryGetValue((town, input.Item), out var need);
                    var link = _links.Find(l => l.Place == place && l.Item == input.Item && TownOf(world, l.Site) == town);
                    if (!lacks && !known && link is null) continue;

                    needs[(town, input.Item)] = (need.Units + input.PerItem * wish.Pieces, known ? need.For : wish);
                    if (known) continue;

                    foreach (var maker in makers[input.Item].Where(m => TownOf(world, m.Site) == town)) next.Add(new(maker.Site, input.Item, wish.Pieces, InputsOf(maker), null));
                    if (link is not null && own.TryGetValue(link.Line, out var made)) next.Add(WishOf(world, stock, made));
                }

            wishes = next;
        }

        foreach (var ((town, item), (units, wish)) in needs.OrderBy(n => n.Key.Town, StringComparer.Ordinal).ThenBy(n => n.Key.Item, StringComparer.Ordinal))
        {
            int target = Math.Clamp((int)MathF.Ceiling(units), 1, MostUnits);
            foreach (var maker in makers[item].Where(m => TownOf(world, m.Site) == town)) least[maker.Site] = target;
            if (Settle(world, benches, offers, wanted, place, town, item, target, wish) is { } line) held.Add(line);
        }

        Keep(world, benches, place, held);
    }

    static Wish WishOf(World world, StockCheck stock, BenchLines.Want want) =>
        new(want.Site, want.Job.Option.Item, Math.Min(want.Left, Batch), want.Job.Recipe.Inputs, stock.Materials(world.Machines.Find(want.Site)!));

    static CraftInput[] InputsOf(Machine maker) => [.. maker.Data.Inputs.Where(i => i.Rate > 0).Select(i => new CraftInput(i.Item, i.Rate))];

    /// <summary>
    /// The key of the base a building is in, "" for none; null when it is gone.
    /// </summary>
    static string? TownOf(World world, string site) => world.Buildings.Find(site) is null ? null : Bases.KeyOf(world, site);

    /// <summary>
    /// Sets the line of a material, adding it at the top of the shortest queue first when there is none; null when none is needed or no bench can.
    /// </summary>
    Guid? Settle(World world, BenchLines benches, ILookup<string, SetOrders.Offer> offers, List<BenchLines.Want> wanted, int place, string town, string item, int target, Wish wish)
    {
        if (_links.Find(l => l.Place == place && l.Item == item && TownOf(world, l.Site) == town && benches.Has(world, l.Site, l.Line)) is { } link)
        {
            benches.Set(world, link.Site, link.Line, MakeMode.Stock, target, CraftBillSettings.AnyStockGrade, false);
            return link.Line;
        }

        // The player has it made already.
        if (wanted.Exists(w => w.Job.Option.Item == item && TownOf(world, w.Site) == town)) return null;

        var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"chain/{place}/{town}/{item}/{world.Tick}"))));
        foreach (var (machine, option) in offers[item].Where(o => TownOf(world, o.Machine.Site) == town).OrderBy(o => o.Machine.Craft!.Queue.Count).ThenBy(o => o.Machine.Site, StringComparer.Ordinal))
        {
            if (!benches.Add(world, machine, option.Key, id, MakeMode.Stock, target, CraftBillSettings.AnyStockGrade, false)) continue;

            benches.Place(machine.Site, [id], true);
            _links.Add(new(place, machine.Site, id, item, wish.Site, wish.Item));
            return id;
        }

        return null;
    }

    /// <summary>
    /// Takes a faction's lines off their benches but for those in <paramref name="held"/>.
    /// </summary>
    void Keep(World world, BenchLines benches, int place, HashSet<Guid> held)
    {
        foreach (var link in _links.Where(l => l.Place == place && !held.Contains(l.Line))) benches.Remove(world, link.Site, link.Line);
        _links = [.. _links.Where(l => l.Place != place || held.Contains(l.Line))];
    }

    #endregion

    #region Save and hash

    public void Write(BinaryWriter writer)
    {
        writer.Write(_on.Count);
        foreach (var (place, at) in _on)
        {
            writer.Write(place);
            writer.Write(at);
        }

        writer.Write(_links.Count);
        foreach (var link in _links)
        {
            writer.Write(link.Place);
            writer.Write(link.Site);
            writer.Write(link.Line.ToByteArray());
            writer.Write(link.Item);
            writer.Write(link.ForSite);
            writer.Write(link.ForItem);
        }
    }

    /// <summary>
    /// Forgets everything, for a save from before there were chains.
    /// </summary>
    public void Clear()
    {
        _on.Clear();
        _links = [];
        Least = new Dictionary<string, int>();
    }

    /// <summary>
    /// Reads what <see cref="Write"/> wrote, or what it wrote before there were bases: that holds for all of them.
    /// </summary>
    public void Read(BinaryReader reader, bool bases)
    {
        Clear();
        _on.UnionWith(Wire.ReadList(reader, r => (r.ReadInt32(), bases ? r.ReadString() : "")));
        _links = [.. Wire.ReadList(reader, r => new Link(r.ReadInt32(), r.ReadString(), Wire.ReadGuid(r), r.ReadString(), r.ReadString(), r.ReadString()))];
    }

    public void Hash(ref StateHasher hasher)
    {
        foreach (var (place, at) in _on)
        {
            hasher.Add(place);
            foreach (char c in at) hasher.Add((int)c);
        }

        foreach (var link in _links)
            foreach (byte part in link.Line.ToByteArray()) hasher.Add((int)part);
    }

    #endregion
}
