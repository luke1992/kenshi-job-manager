using System.Runtime.CompilerServices;
using ColonyWindow;
using HarmonyLib;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;

namespace JobManager;

/// <summary>
/// Keeps the game from spending the <see cref="Stockpiles"/> where it has no hook to ask: materials fetched for machines and building sites,
/// upgrades, research, meals and what the player's shops sell. What a character already carries, and what the player moves by hand, stays free.
/// </summary>
static class StockpileGuard
{
    /// <summary>
    /// The world of the meal or the sale under way on this thread: the game's methods that pick the item are not told it.
    /// </summary>
    [ThreadStatic]
    static World? s_world;

    /// <summary>
    /// The world each player faction is in, for the research, which is not told it either.
    /// </summary>
    static readonly ConditionalWeakTable<PlayerFaction, World> Worlds = [];

    /// <summary>
    /// Starts watching.
    /// </summary>
    public static void Watch(Harmony harmony)
    {
        Patch(harmony, typeof(ProductionSystem), "NearestSource", prefix: nameof(MayFetch));
        Patch(harmony, typeof(ConstructionSystem), "FindMaterial", prefix: nameof(MayBuildWith));
        Patch(harmony, typeof(ConstructionSystem), "PullOwn", prefix: nameof(MayUpgradeWith));

        var affordable = AccessTools.GetDeclaredMethods(typeof(ProductionSystem)).Find(m => m.Name == "Affordable" && m.GetParameters()[0].ParameterType != typeof(World))
            ?? throw new MissingMethodException(nameof(ProductionSystem), "Affordable");
        harmony.Patch(affordable, postfix: new HarmonyMethod(typeof(StockpileGuard), nameof(MayResearch)));

        Patch(harmony, typeof(TownDutySystem), "TakeFits", prefix: nameof(Begin), finalizer: nameof(End));
        Patch(harmony, typeof(TownDutySystem), "StepFood", prefix: nameof(Begin), finalizer: nameof(End));
        Patch(harmony, typeof(TownDutySystem), "FoodToTake", postfix: nameof(OtherFood));
        Patch(harmony, typeof(FeedSystem), "StoreBite", postfix: nameof(OtherBite));

        Patch(harmony, typeof(NpcTrade), "Buy", prefix: nameof(Begin), finalizer: nameof(End));
        Patch(harmony, typeof(NpcTrade), "Choose", prefix: nameof(ForSale));
    }

    static void Patch(Harmony harmony, Type type, string name, string? prefix = null, string? postfix = null, string? finalizer = null)
    {
        static HarmonyMethod? Mine(string? method) => method is null ? null : new(typeof(StockpileGuard), method);

        harmony.Patch(AccessTools.Method(type, name) ?? throw new MissingMethodException(type.Name, name), Mine(prefix), Mine(postfix), finalizer: Mine(finalizer));
    }

    static Stockpiles? Of(World world) => world.SystemOf<JobSystem>()?.Stockpiles;

    static void Begin(World world) => s_world = world;

    static void End() => s_world = null;

    #region Materials

    static bool MayFetch(World world, BuildSite from, string record) => Of(world)?.Where(world, from.Id)?.Contains(record) != true;

    static bool MayBuildWith(World world, CharacterCold cold, string want) => Of(world)?.Of(world, cold)?.Contains(want) != true;

    /// <summary>
    /// An upgrade takes its materials from what the building holds: not when one of them is marked. The builders then fetch the others.
    /// </summary>
    static bool MayUpgradeWith(World world, BuildSite site) =>
        Of(world)?.Where(world, site.Id) is not { } marked || !site.Materials.Any(m => m.Required > m.Delivered && marked.Contains(m.Item));

    /// <summary>
    /// Keeps the world a faction is in, which the research asks for.
    /// </summary>
    public static void Know(World world)
    {
        foreach (var faction in world.Players.Factions) Worlds.AddOrUpdate(faction, world);
    }

    static void MayResearch(PlayerFaction faction, ResearchData r, ref bool __result)
    {
        if (!__result || faction.Research.Paid.Contains(r.Id, StringComparer.Ordinal) || !Worlds.TryGetValue(faction, out var world)) return;
        // The game does not tell which of the benches it is for: in one base alone its marks keep the materials from being brought to the benches there.
        if (Of(world)?.Of(world, faction.Index, "") is not { } marked) return;

        foreach (var (item, count) in r.CostAt(faction.Research.Times(r.Id)))
            if (count > 0 && marked.Contains(item)) __result = false;
    }

    #endregion

    #region Food

    /// <summary>
    /// The food a character takes from a store when the game's pick is marked: by the game's own order, the first that is not.
    /// </summary>
    static void OtherFood(Inventory store, CharacterCold c, ref ItemInstance? __result)
    {
        if (__result is null || s_world is not { } world || Of(world)?.Of(world, c) is not { } marked || !marked.Contains(__result.Record)) return;

        bool animal = c.Medical is { HasStatsObject: false };
        __result = store.Items.Find(i => i.ItemFunction == FeedSystem.RawFoodFunction && !marked.Contains(i.Record) && TownDutySystem.Edible(i, animal, c.Race))
            ?? store.Items.Find(i => i.IsFood && !marked.Contains(i.Record));
    }

    /// <summary>
    /// The same for a bite taken at the store.
    /// </summary>
    static void OtherBite(World world, CharacterCold cold, Inventory store, ref ItemInstance? __result)
    {
        if (__result is null || Of(world)?.Of(world, cold) is not { } marked || !marked.Contains(__result.Record)) return;

        __result = FeedSystem.Best(store.Items.FindAll(i => !marked.Contains(i.Record)), cold.Race!, cold.Medical is { HasStatsObject: false });
    }

    #endregion

    static readonly HashSet<string> Nothing = [];

    /// <summary>
    /// Shows a shopper at the player's counter only what is not marked.
    /// </summary>
    static void ForSale(ref Inventory stock, int seller)
    {
        if (seller < 0 || s_world is not { } world || Of(world) is not { } stockpiles) return;

        // Nor which counter it is at: what is a stockpile anywhere is not sold.
        var marked = Bases.Of(world).For(seller).Select(b => b.Key).Prepend("").SelectMany(key => stockpiles.Of(world, seller, key) ?? Nothing).ToHashSet(StringComparer.Ordinal);
        if (!stock.Items.Exists(i => marked.Contains(i.Record))) return;

        var shown = new Inventory(stock.Width, stock.Height);
        shown.Items.AddRange(stock.Items.Where(i => !marked.Contains(i.Record)));
        stock = shown;
    }
}
