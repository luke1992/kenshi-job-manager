using System.Security.Cryptography;
using System.Text;
using ColonyWindow;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;

namespace JobManager;

/// <summary>
/// The production of whole loadouts of the Loadout Manager mod: how many sets are wanted, and a line of a bench for each piece. The lines are ordinary
/// ones, ordered, paused and limited with the bench's others; only how many they make is kept here. Serial phases only.
/// </summary>
sealed class SetOrders
{
    /// <summary>
    /// A piece's line: the bench it is at, its id, and the item it makes.
    /// </summary>
    readonly record struct Placed(string Site, Guid Line, string Record);

    /// <summary>
    /// What is set for a loadout.
    /// </summary>
    sealed class Order
    {
        /// <summary>
        /// How many sets are made; null for none.
        /// </summary>
        public MakeMode? Mode;
        public int Amount = 1;

        /// <summary>
        /// Whether each piece is for the character best at it, and whether the lines go to the top of the queues.
        /// </summary>
        public bool Best, High;

        /// <summary>
        /// The slots whose lines go to the top or the end of their queue at the next look, for the priority set or because they are new.
        /// </summary>
        public readonly SortedSet<int> ToPlace = [];

        /// <summary>
        /// The character given to each slot's line as the best; a line the player gave to another is left so.
        /// </summary>
        public readonly SortedDictionary<int, ulong> Crafters = [];

        /// <summary>
        /// Counts the times the mode was set, so that each time has lines of its own.
        /// </summary>
        public int Serial;

        /// <summary>
        /// The item the player chose to make for a slot, "" for nothing; a slot not in it has the first that can be made.
        /// </summary>
        public readonly SortedDictionary<int, string> Choice = [];
        public readonly SortedDictionary<int, Placed> Lines = [];
    }

    /// <summary>
    /// A piece of a set during a look.
    /// </summary>
    sealed class Piece(LoadoutSlot slot)
    {
        public LoadoutSlot Slot { get; } = slot;
        public LoadoutItem Item;
        public PieceState State;
        public int Have, Want;
    }

    /// <summary>
    /// A bench that can make an item, and how.
    /// </summary>
    public readonly record struct Offer(Machine Machine, CraftOption Option);

    /// <summary>
    /// An order: the player faction's place in the roster, the loadout's id, and the key of the base it is made in, "" for whatever base can.
    /// </summary>
    readonly record struct Key(int Place, int Set, string Base) : IComparable<Key>
    {
        public int CompareTo(Key other) => Place != other.Place ? Place.CompareTo(other.Place) : Set != other.Set ? Set.CompareTo(other.Set) : string.CompareOrdinal(Base, other.Base);
    }

    readonly SortedDictionary<Key, Order> _orders = [];

    readonly LoadoutLink _loadouts = new();

    /// <summary>
    /// The sets as the last look found them, for the windows; null without the mod they come from.
    /// </summary>
    public IReadOnlyList<SetView>? View { get; private set; }

    /// <summary>
    /// Whether a line is a set's: how many it makes is not changed at the bench.
    /// </summary>
    public bool Owns(Guid line) => _orders.Values.Any(o => o.Lines.Values.Any(l => l.Line == line));

    #region Commands

    /// <summary>
    /// Changes what is made of a loadout of the giver's faction, which is at <paramref name="place"/>.
    /// </summary>
    public void Change(World world, BenchLines benches, int place, EditSet command)
    {
        if (_loadouts.Of(world, place)?.Any(s => s.Id == command.Set) != true) return;
        if (command.Base.Length > 0 && Bases.Of(world).Find(world.Players.Factions[place].Index, command.Base) is null) return;

        var key = new Key(place, command.Set, command.Base);
        if (!_orders.TryGetValue(key, out var order)) _orders[key] = order = new();

        switch (command.Change)
        {
            case SetChange.Mode when command.Value == EditSet.Off || Enum.IsDefined((MakeMode)command.Value):
                // The lines go on in the new mode, in their places and with their limits.
                if (command.Value == EditSet.Off) Withdraw(world, benches, order);
                order.Mode = command.Value == EditSet.Off ? null : (MakeMode)command.Value;
                order.Serial++;
                break;
            case SetChange.Step:
                order.Amount = (int)Math.Clamp((long)order.Amount + command.Value, 1, JobRule.MaxStock);
                break;
            case SetChange.Best:
                order.Best = !order.Best;
                if (!order.Best) FreeCrafters(world, benches, order);
                break;
            case SetChange.High:
                order.High = command.Value != 0;
                order.ToPlace.UnionWith(order.Lines.Keys);
                break;
            case SetChange.Piece:
                order.Choice[command.Value] = command.Record;
                break;
        }
    }

    /// <summary>
    /// Opens the lines given to the best to anyone again.
    /// </summary>
    static void FreeCrafters(World world, BenchLines benches, Order order)
    {
        foreach (var (slot, crafter) in order.Crafters)
            if (order.Lines.TryGetValue(slot, out var line) && benches.WorkerOf(world, line.Site, line.Line) == crafter) benches.SetWorker(world, line.Site, line.Line, 0);
        order.Crafters.Clear();
    }

    static void Withdraw(World world, BenchLines benches, Order order)
    {
        foreach (var placed in order.Lines.Values) benches.Remove(world, placed.Site, placed.Line);
        order.Lines.Clear();
        order.Crafters.Clear();
        order.ToPlace.Clear();
    }

    #endregion

    #region The regular look

    /// <summary>
    /// Brings the benches' lines up to date with the loadouts and what is wanted of them. Without the other mod everything stays as it is.
    /// <paramref name="bestAt"/> answers the best of a faction at a machine, by lasting ids, the one given first among equals; 0 for nobody.
    /// </summary>
    public void Look(World world, BenchLines benches, Func<int, Machine, ulong, ulong> bestAt)
    {
        View = null;
        if (world.SystemOf<ProductionSystem>() is not { } production || _loadouts.Of(world, 0) is null) return;

        var views = new List<SetView>();
        for (int place = 0; place < world.Players.Factions.Count; place++)
        {
            var faction = world.Players.Factions[place];
            var sets = _loadouts.Of(world, place)!;
            string[] bases = BasesOf(world, faction);
            Fold(world, benches, place, bases);
            foreach (var key in _orders.Keys.Where(k => k.Place == place && (sets.All(s => s.Id != k.Set) || !bases.Contains(k.Base))).ToArray())
            {
                Withdraw(world, benches, _orders[key]);
                _orders.Remove(key);
            }

            if (sets.Count > 0) Look(world, benches, production, place, faction, sets, bases, bestAt, views);
        }

        View = views;
    }

    /// <summary>
    /// The bases a faction's sets are made in: whatever base can, and each one when there are several.
    /// </summary>
    static string[] BasesOf(World world, PlayerFaction faction)
    {
        string[] keys = [.. Bases.Of(world).For(faction.Index).Select(b => b.Key)];
        return keys.Length < 2 ? [""] : ["", .. keys];
    }

    /// <summary>
    /// With one base left, what was ordered there goes on as the order for all, unless there is one.
    /// </summary>
    void Fold(World world, BenchLines benches, int place, string[] bases)
    {
        if (bases.Length > 1 || Bases.Of(world).For(world.Players.Factions[place].Index).FirstOrDefault() is not { } last) return;

        foreach (var key in _orders.Keys.Where(k => k.Place == place && k.Base == last.Key).ToArray())
        {
            _orders.Remove(key, out var order);
            if (!_orders.TryAdd(key with { Base = "" }, order!)) Withdraw(world, benches, order!);
        }
    }

    void Look(World world, BenchLines benches, ProductionSystem production, int place, PlayerFaction faction, IReadOnlyList<LoadoutSet> sets, string[] bases,
        Func<int, Machine, ulong, ulong> bestAt, List<SetView> views)
    {
        var all = Offers(world, production, faction);
        var offers = bases.ToDictionary(at => at, at => at.Length == 0 ? all
            : all.SelectMany(g => g).Where(o => Bases.KeyOf(world, o.Machine.Site) == at).ToLookup(o => o.Option.Item, StringComparer.Ordinal), StringComparer.Ordinal);
        var pieces = new SortedDictionary<Key, Piece[]>();
        foreach (var set in sets)
            foreach (string at in bases)
            {
                var key = new Key(place, set.Id, at);
                pieces[key] = [.. set.Slots.Select(slot => new Piece(slot))];
                DropSlots(world, benches, _orders.GetValueOrDefault(key), set);
                foreach (var piece in pieces[key]) Settle(world, benches, offers[at], key, piece);
            }

        Fill(world, benches, offers, pieces);
        foreach (var key in pieces.Keys)
        {
            if (_orders.GetValueOrDefault(key) is not { } order) continue;

            Place(world, benches, order);
            if (order.Best) GiveToBest(world, benches, order, (machine, now) => bestAt(faction.Index, machine, now));
        }

        foreach (string at in bases)
            views.AddRange(sets.Select(s => new Key(place, s.Id, at) is var key ? ViewOf(faction.Index, at, s, _orders.GetValueOrDefault(key), pieces[key]) : null!));
    }

    /// <summary>
    /// Takes the lines of slots the loadout has nothing for any more off their benches.
    /// </summary>
    static void DropSlots(World world, BenchLines benches, Order? order, LoadoutSet set)
    {
        foreach (var (slot, line) in order?.Lines.ToArray() ?? [])
        {
            if (set.Slots.Any(s => s.Slot == slot)) continue;

            benches.Remove(world, line.Site, line.Line);
            order!.Lines.Remove(slot);
        }
    }

    /// <summary>
    /// Moves the lines that are to be moved to the top or the end of their queues, once: after that the player orders them there.
    /// </summary>
    static void Place(World world, BenchLines benches, Order order)
    {
        foreach (var bench in order.Lines.Where(l => order.ToPlace.Contains(l.Key)).Select(l => l.Value).GroupBy(l => l.Site))
            benches.Place(bench.Key, [.. bench.Select(l => l.Line)], order.High);
        order.ToPlace.Clear();
    }

    static void GiveToBest(World world, BenchLines benches, Order order, Func<Machine, ulong, ulong> bestAt)
    {
        foreach (int slot in order.Crafters.Keys.Where(s => !order.Lines.ContainsKey(s)).ToArray()) order.Crafters.Remove(slot);
        foreach (var (slot, line) in order.Lines)
        {
            ulong given = order.Crafters.GetValueOrDefault(slot), now = benches.WorkerOf(world, line.Site, line.Line);
            if (now != given || world.Machines.Find(line.Site) is not { } machine) continue;

            ulong best = bestAt(machine, given);
            if (best == given) continue;

            order.Crafters[slot] = best;
            benches.SetWorker(world, line.Site, line.Line, best);
        }
    }

    /// <summary>
    /// What the faction's benches can make by its research, by item.
    /// </summary>
    public static ILookup<string, Offer> Offers(World world, ProductionSystem production, PlayerFaction faction) =>
        world.Machines.CraftStations
            .Where(m => m is { Craft: not null, Data.Craft: not null } && world.Buildings.Find(m.Site) is { Complete: true } site && site.Owner == faction.Index)
            .SelectMany(m => m.Data.Craft!.Options.Where(o => production.CanCraft(faction.Research, m.Data.Craft, o)).Select(o => new Offer(m, o)))
            .ToLookup(o => o.Option.Item, StringComparer.Ordinal);

    /// <summary>
    /// Finds which item a piece is and whether it has a line; one that no longer fits the loadout is taken off its bench.
    /// </summary>
    void Settle(World world, BenchLines benches, ILookup<string, Offer> offers, Key key, Piece piece)
    {
        var order = _orders.GetValueOrDefault(key);
        int slot = piece.Slot.Slot;
        Placed? placed = order is not null && order.Lines.TryGetValue(slot, out var at) ? at : null;

        // Taken off the queue by the player at a bench that still stands: the piece is not wanted. With its bench gone, another makes it.
        if (placed is { } line && world.Buildings.Find(line.Site) is not null)
        {
            if (world.Machines.Find(line.Site)?.Craft is not null && !benches.Has(world, line.Site, line.Line))
            {
                order!.Choice[slot] = "";
                order.Lines.Remove(slot);
                placed = null;
            }
        }
        else if (placed is not null)
        {
            order!.Lines.Remove(slot);
            placed = null;
        }

        var chosen = Choose(piece.Slot, order, placed, offers);
        if (placed is { } old && (chosen?.Record != old.Record || !StillMakes(benches.OptionOf(world, old.Site, old.Line), chosen.Value)))
        {
            benches.Remove(world, old.Site, old.Line);
            order!.Lines.Remove(slot);
        }

        piece.Item = chosen ?? default;
        piece.State = chosen is not { } item ? PieceState.Skipped : BestOffers(offers, item).Any() ? PieceState.Ready : PieceState.NoBench;
    }

    /// <summary>
    /// The item made for a slot: the player's choice, else the one being made, else the first a bench can make; null for none.
    /// </summary>
    static LoadoutItem? Choose(LoadoutSlot slot, Order? order, Placed? placed, ILookup<string, Offer> offers)
    {
        if (order is not null && order.Choice.TryGetValue(slot.Slot, out string? choice))
        {
            if (choice.Length == 0) return null;

            foreach (var item in slot.Items)
                if (item.Record == choice) return item;
        }

        foreach (var item in slot.Items)
            if (item.Record == placed?.Record) return item;
        foreach (var item in slot.Items)
            if (BestOffers(offers, item).Any()) return item;

        return slot.Items[0];
    }

    /// <summary>
    /// The benches that can make an item, a weapon of the best model its qualities allow; the one with the shortest queue first.
    /// </summary>
    public static IEnumerable<Offer> BestOffers(ILookup<string, Offer> offers, LoadoutItem item)
    {
        var able = offers[item.Record].Where(o => StillMakes(o.Option, item)).ToArray();
        if (able.Length == 0) return [];

        int level = able.Max(o => o.Option.Level);

        return able.Where(o => o.Option.Level == level).OrderBy(o => o.Machine.Craft!.Queue.Count).ThenBy(o => o.Machine.Site, StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether a recipe makes the item in a quality allowed: a weapon's is its model's, any other's depends on who makes it.
    /// </summary>
    static bool StillMakes(CraftOption? option, LoadoutItem item) =>
        option is not null && (option.Kind != CraftKind.Weapon || ShopQuality.WeaponGrade(option.Level) is var grade && grade >= item.Min && grade <= item.Max);

    /// <summary>
    /// Sets how many each line makes, and adds the lines there are not yet. What a base has in stock is dealt out among the sets that ask for the same
    /// item there, those with a number first and the highest quality before the lower.
    /// </summary>
    void Fill(World world, BenchLines benches, Dictionary<string, ILookup<string, Offer>> offers, SortedDictionary<Key, Piece[]> sets)
    {
        var dealt = new Dictionary<(string Base, string Record), int>();
        var active = sets.Where(s => _orders.GetValueOrDefault(s.Key)?.Mode is not null)
            .SelectMany(s => s.Value.Where(p => p.State == PieceState.Ready).Select(p => (s.Key, Order: _orders[s.Key], Piece: p))).ToArray();

        foreach (var (key, order, piece) in active.Where(a => a.Order.Mode != MakeMode.Unlimited).OrderByDescending(a => a.Piece.Item.Min))
        {
            bool stock = order.Mode == MakeMode.Stock;
            int before = stock ? dealt.GetValueOrDefault(DealtAt(world, key, order, piece)) : 0;
            piece.Want = order.Amount;
            if (!Keep(world, benches, offers[key.Base], key, order, piece, order.Mode!.Value, before + order.Amount)) continue;

            var line = order.Lines[piece.Slot.Slot];
            int have = stock ? benches.Stock(world, line.Site, line.Line) - before : benches.Made(world, line.Site, line.Line);
            piece.Have = Math.Clamp(have, 0, order.Amount);
            if (stock) dealt[DealtAt(world, key, order, piece)] = before + order.Amount;
        }

        foreach (var set in active.Where(a => a.Order.Mode == MakeMode.Unlimited).GroupBy(a => a.Key))
            FillNext(world, benches, offers[set.Key.Base], set.Key, set.First().Order, [.. set.Select(a => a.Piece)], dealt);
    }

    /// <summary>
    /// The base a piece's line counts the stock of, with the item; that of the order while it has no line.
    /// </summary>
    static (string Base, string Record) DealtAt(World world, Key key, Order order, Piece piece) =>
        (order.Lines.TryGetValue(piece.Slot.Slot, out var line) ? Bases.KeyOf(world, line.Site) : key.Base, piece.Item.Record);

    /// <summary>
    /// Sets without end: each piece is made until there is one more of it than there are whole sets, so that no piece runs ahead of the others.
    /// </summary>
    void FillNext(World world, BenchLines benches, ILookup<string, Offer> offers, Key key, Order order, Piece[] pieces,
        Dictionary<(string Base, string Record), int> dealt)
    {
        var made = pieces.Where(p => order.Lines.ContainsKey(p.Slot.Slot)
            || Keep(world, benches, offers, key, order, p, MakeMode.Stock, dealt.GetValueOrDefault(DealtAt(world, key, order, p)) + 1)).ToArray();
        if (made.Length == 0) return;

        foreach (var same in made.GroupBy(p => DealtAt(world, key, order, p)))
            foreach (var piece in same)
            {
                var line = order.Lines[piece.Slot.Slot];
                piece.Have = Math.Max(0, benches.Stock(world, line.Site, line.Line) - dealt.GetValueOrDefault(same.Key)) / same.Count();
            }

        int next = made.Min(p => p.Have) + 1;
        foreach (var piece in made)
        {
            var at = DealtAt(world, key, order, piece);
            int target = dealt[at] = dealt.GetValueOrDefault(at) + next;
            Keep(world, benches, offers, key, order, piece, MakeMode.Stock, target);
        }
    }

    /// <summary>
    /// Sets a piece's line to make <paramref name="amount"/>, adding it to a bench first when it has none; false when no bench has room for it.
    /// </summary>
    static bool Keep(World world, BenchLines benches, ILookup<string, Offer> offers, Key key, Order order, Piece piece, MakeMode mode, int amount)
    {
        int slot = piece.Slot.Slot;
        var (_, min, max) = piece.Item;
        sbyte grade = min == 0 && max >= ShopQuality.MaxGrade ? CraftBillSettings.AnyStockGrade : (sbyte)min;
        if (order.Lines.TryGetValue(slot, out var line))
        {
            benches.Set(world, line.Site, line.Line, mode, amount, grade, min == max);
            piece.State = PieceState.Placed;
            return true;
        }

        var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"set/{key.Place}/{key.Base}/{key.Set}/{slot}/{piece.Item.Record}/{order.Serial}/{world.Tick}"))));
        foreach (var (machine, option) in BestOffers(offers, piece.Item))
        {
            if (!benches.Add(world, machine, option.Key, id, mode, amount, grade, min == max)) continue;

            order.Lines[slot] = new(machine.Site, id, piece.Item.Record);
            order.Crafters.Remove(slot);
            order.ToPlace.Add(slot);
            piece.State = PieceState.Placed;
            return true;
        }

        piece.State = PieceState.QueueFull;
        return false;
    }

    static SetView ViewOf(int faction, string at, LoadoutSet set, Order? order, Piece[] pieces) =>
        new(faction, set.Id, at, set.Name, order?.Mode is { } mode ? (int)mode : EditSet.Off, order?.Amount ?? 1, order?.Best ?? false, order?.High ?? false, [.. pieces.Select(p =>
        {
            var line = order is not null && order.Lines.TryGetValue(p.Slot.Slot, out var at) ? at : new("", Guid.Empty, "");

            return new PieceView(p.Slot.Slot, p.Slot.Name, p.Item.Record ?? "", [.. p.Slot.Items.Select(i => i.Record)], p.State, p.Have, p.Want, line.Site, line.Line);
        })]);

    #endregion

    #region Save and hash

    /// <summary>
    /// Writes the orders to a save.
    /// </summary>
    public void Write(BinaryWriter writer)
    {
        writer.Write(_orders.Count);
        foreach (var ((place, set, at), order) in _orders)
        {
            writer.Write(place);
            writer.Write(set);
            writer.Write(at);
            writer.Write(order.Mode is { } mode ? (int)mode : EditSet.Off);
            writer.Write(order.Amount);
            writer.Write(order.Serial);
            writer.Write(order.Best);
            writer.Write(order.High);
            writer.Write(order.Choice.Count);
            foreach (var (slot, record) in order.Choice)
            {
                writer.Write(slot);
                writer.Write(record);
            }

            writer.Write(order.Lines.Count);
            foreach (var (slot, line) in order.Lines)
            {
                writer.Write(slot);
                writer.Write(line.Site);
                writer.Write(line.Line.ToByteArray());
                writer.Write(line.Record);
                writer.Write(order.Crafters.GetValueOrDefault(slot));
            }
        }
    }

    /// <summary>
    /// Forgets every order, for a save from before there were any.
    /// </summary>
    public void Clear()
    {
        _orders.Clear();
        View = null;
    }

    /// <summary>
    /// Reads what <see cref="Write"/> wrote, or what it wrote before there were bases: those orders are for whatever base can.
    /// </summary>
    public void Read(BinaryReader reader, bool bases)
    {
        Clear();
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            var order = _orders[new(reader.ReadInt32(), reader.ReadInt32(), bases ? reader.ReadString() : "")] = new();
            int mode = reader.ReadInt32();
            order.Mode = mode == EditSet.Off ? null : (MakeMode)mode;
            order.Amount = Math.Clamp(reader.ReadInt32(), 1, JobRule.MaxStock);
            order.Serial = reader.ReadInt32();
            order.Best = reader.ReadBoolean();
            order.High = reader.ReadBoolean();
            for (int count = reader.ReadInt32(); count > 0; count--) order.Choice[reader.ReadInt32()] = reader.ReadString();
            for (int count = reader.ReadInt32(); count > 0; count--)
            {
                int slot = reader.ReadInt32();
                order.Lines[slot] = new(reader.ReadString(), Wire.ReadGuid(reader), reader.ReadString());
                if (reader.ReadUInt64() is not 0 and var crafter) order.Crafters[slot] = crafter;
            }
        }
    }

    /// <summary>
    /// Adds the orders to the state hash.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var ((place, set, at), order) in _orders)
        {
            hasher.Add(place);
            hasher.Add(set);
            foreach (char c in at) hasher.Add((int)c);
            hasher.Add(order.Mode is { } mode ? (int)mode : EditSet.Off);
            hasher.Add(order.Amount);
            hasher.Add(order.Serial);
            hasher.Add(order.Best ? 1 : 0);
            hasher.Add(order.High ? 1 : 0);
            foreach (var (slot, record) in order.Choice)
            {
                hasher.Add(slot);
                foreach (char c in record) hasher.Add((int)c);
            }

            foreach (var (slot, line) in order.Lines)
            {
                hasher.Add(slot);
                foreach (byte part in line.Line.ToByteArray()) hasher.Add((int)part);
            }
        }
    }

    #endregion
}
