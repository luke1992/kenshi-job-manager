using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The orders set on machines: make a number of an item, or make it until its settlement has a number. An order belongs to the
/// machine and what it makes, so it holds whoever works there. Changed in the serial phases; <see cref="Holds"/> may be asked on any thread.
/// </summary>
sealed class MachineOrders
{
    /// <summary>
    /// A machine and the item it makes.
    /// </summary>
    readonly record struct Product(string Site, string Item);

    /// <summary>
    /// What is set on a machine: the mode, how many, and how many were made since for <see cref="MakeMode.Amount"/>, whether the
    /// player paused it, and who may work it.
    /// </summary>
    readonly record struct Order(MakeMode Mode, int Amount, int Made, bool Paused, WorkerLimits Limits);

    /// <summary>
    /// The number a new order starts with.
    /// </summary>
    const int FirstAmount = 10;

    readonly Dictionary<Product, Order> _orders = [];

    /// <summary>
    /// What there was at the last look, for the building's panel.
    /// </summary>
    readonly Dictionary<Product, int> _stock = [];

    /// <summary>
    /// What is not made now, replaced whole by each look so the parallel phases read a settled one.
    /// </summary>
    volatile HashSet<Product> _held = [];

    /// <summary>
    /// The machines not open to everyone, replaced whole as <see cref="_held"/> is.
    /// </summary>
    volatile Dictionary<Product, WorkerLimits> _limits = [];

    /// <summary>
    /// Whether no order is set.
    /// </summary>
    public bool Empty => _orders.Count == 0;

    /// <summary>
    /// The orders in a sequence that is the same on every machine.
    /// </summary>
    IEnumerable<KeyValuePair<Product, Order>> Ordered =>
        _orders.OrderBy(l => l.Key.Site, StringComparer.Ordinal).ThenBy(l => l.Key.Item, StringComparer.Ordinal);

    /// <summary>
    /// Changes the order of a machine that makes one thing; left alone when it is not the giver's.
    /// </summary>
    public void Change(World world, SetLine command, ulong worker)
    {
        if (world.Players.SeatOf(command)?.Faction is not { } faction || world.Buildings.Find(command.Site)?.Owner != faction.Index) return;
        if (world.Machines.Find(command.Site)?.Output?.Recipe.Item is not { } item) return;

        var product = new Product(command.Site, item);
        var order = _orders.GetValueOrDefault(product);
        order = command.Change switch
        {
            LineChange.Mode when Enum.IsDefined((MakeMode)command.Value) && (MakeMode)command.Value != order.Mode =>
                new((MakeMode)command.Value, FirstAmount, 0, order.Paused, order.Limits),
            LineChange.Step when order.Mode != MakeMode.Unlimited =>
                order with { Amount = (int)Math.Clamp((long)order.Amount + command.Value, 1, JobRule.MaxStock) },
            LineChange.Pause => order with { Paused = !order.Paused },
            _ => order with { Limits = order.Limits.With(command.Change, command.Value, worker) },
        };
        if (order is { Mode: MakeMode.Unlimited, Paused: false, Limits.Open: true }) _orders.Remove(product);
        else _orders[product] = order;
    }

    /// <summary>
    /// Counts what a machine just made; true when its order is done with it.
    /// </summary>
    public bool Made(string site, string item, int count)
    {
        var product = new Product(site, item);
        if (!_orders.TryGetValue(product, out var order) || order.Mode != MakeMode.Amount) return false;

        _orders[product] = order with { Made = (int)Math.Min((long)order.Made + count, JobRule.MaxStock) };

        return _orders[product].Made >= order.Amount;
    }

    /// <summary>
    /// Finds what is not to be made now. A machine out of the world keeps its order. <paramref name="least"/> is what the benches need of a
    /// machine's product, by its building, above its own limit.
    /// </summary>
    public void Look(World world, StockCheck stock, IReadOnlyDictionary<string, int> least)
    {
        var held = new HashSet<Product>();
        _stock.Clear();
        foreach (var (product, order) in _orders)
        {
            if (order.Paused) held.Add(product);
            if (order.Mode == MakeMode.Unlimited) continue;
            if (order.Mode == MakeMode.Amount)
            {
                if (order.Made >= order.Amount) held.Add(product);
                continue;
            }

            if (world.Machines.Find(product.Site)?.Output?.Recipe.Item != product.Item || stock.At(product.Site) is not { } goods) continue;

            _stock[product] = goods.Stock;
            if (goods.Stock >= Math.Max(order.Amount, least.GetValueOrDefault(product.Site))) held.Add(product);
        }

        _held = held;
        _limits = _orders.Where(o => !o.Value.Limits.Open).ToDictionary(o => o.Key, o => o.Value.Limits);
    }

    /// <summary>
    /// Whether the character may work the machine that makes one thing. Any thread.
    /// </summary>
    public bool Fits(Machine machine, CharacterCold cold) =>
        _limits is not { Count: > 0 } limits || machine.Output is not { } output
        || !limits.TryGetValue(new(machine.Site, output.Recipe.Item), out var limit) || limit.Fits(cold, machine.Data.Stat);

    /// <summary>
    /// Whether the machine is to make no more of the item now.
    /// </summary>
    public bool Holds(string site, string item) => _held.Contains(new(site, item));

    /// <summary>
    /// The orders for the windows.
    /// </summary>
    public IReadOnlyList<OrderView> View(World world) =>
        [.. Ordered.Select(l => new OrderView(l.Key.Site, l.Key.Item, l.Value.Mode, l.Value.Amount,
            l.Value.Mode == MakeMode.Amount ? l.Value.Made : _stock.GetValueOrDefault(l.Key), _held.Contains(l.Key), l.Value.Paused,
            l.Value.Limits.View(world)))];

    /// <summary>
    /// Writes the orders to a save.
    /// </summary>
    public void Write(BinaryWriter writer)
    {
        writer.Write(_orders.Count);
        foreach (var (product, order) in Ordered)
        {
            writer.Write(product.Site);
            writer.Write(product.Item);
            writer.Write((byte)order.Mode);
            writer.Write(order.Amount);
            writer.Write(order.Made);
            writer.Write(order.Paused);
            order.Limits.Write(writer);
        }
    }

    /// <summary>
    /// Reads what <see cref="Write"/> wrote.
    /// </summary>
    public void Read(BinaryReader reader)
    {
        _orders.Clear();
        _stock.Clear();
        _held = [];
        _limits = [];
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            var product = new Product(reader.ReadString(), reader.ReadString());
            var order = new Order((MakeMode)reader.ReadByte(), Math.Clamp(reader.ReadInt32(), 0, JobRule.MaxStock), Math.Max(0, reader.ReadInt32()),
                reader.ReadBoolean(), WorkerLimits.Read(reader));
            if (Enum.IsDefined(order.Mode)) _orders[product] = order;
        }
    }

    /// <summary>
    /// Adds the orders to the state hash.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var (product, order) in Ordered)
        {
            foreach (char c in product.Site) hasher.Add((int)c);
            foreach (char c in product.Item) hasher.Add((int)c);
            hasher.Add((int)order.Mode);
            hasher.Add(order.Amount);
            hasher.Add(order.Made);
            hasher.Add(order.Paused ? 1 : 0);
            order.Limits.Hash(ref hasher);
        }
    }
}
