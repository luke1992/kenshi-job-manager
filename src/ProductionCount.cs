using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The mod's places in the game's production. Tells the job system what machines make, at the three places the game makes it: a machine's work, a
/// harvest and a furnace, and when a bench finished a piece; and keeps away from a machine those its line is not for. The game has no
/// hook for it, and the output's count alone also falls as goods are carried off.
/// </summary>
static class ProductionCount
{
    /// <summary>
    /// The game's methods that add to a machine's output.
    /// </summary>
    static readonly string[] Makers = ["ProduceStep", "HarvestStep", "FurnaceStep"];

    /// <summary>
    /// Starts watching.
    /// </summary>
    public static void Watch(Harmony harmony)
    {
        foreach (string name in Makers)
        {
            var maker = Method(name);
            harmony.Patch(maker, new HarmonyMethod(typeof(ProductionCount), nameof(Before)), new HarmonyMethod(typeof(ProductionCount), nameof(After)));
        }

        harmony.Patch(Method("Finish"), postfix: new HarmonyMethod(typeof(ProductionCount), nameof(Finished)));
        harmony.Patch(Method("Operate"), new HarmonyMethod(typeof(ProductionCount), nameof(MayOperate)));
    }

    static System.Reflection.MethodInfo Method(string name) =>
        AccessTools.Method(typeof(ProductionSystem), name) ?? throw new MissingMethodException(nameof(ProductionSystem), name);

    /// <summary>
    /// Ends the work of a character at a machine whose line is not for it, also when the player sent it there; goods it carries go on.
    /// </summary>
    static bool MayOperate(World world, int i)
    {
        if (world.Characters.Cold(i) is not { OperateSite: { } site, HaulSite: null } cold || world.SystemOf<JobSystem>()?.Fits(world, site, cold) != false)
            return true;

        ProductionSystem.End(world, i);

        return false;
    }

    static void Finished(World world) => world.SystemOf<JobSystem>()?.Finished();

    static void Before(Machine m, out int __state) => __state = m.Output?.Count ?? 0;

    static void After(World world, Machine m, int __state)
    {
        if (m.Output is { } output && output.Count > __state) world.SystemOf<JobSystem>()?.Made(m.Site, output.Recipe.Item, output.Count - __state);
    }
}
