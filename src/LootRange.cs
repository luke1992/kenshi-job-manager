using System.Numerics;
using HarmonyLib;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;

namespace JobManager;

/// <summary>
/// Keeps those who loot by priority near home. The game has a forager take any animal it sees while a storage is within 650 m of it: each one can lead it
/// farther out, until it stands beyond the reach of all its work. The player's own looting jobs are left as they are.
/// </summary>
static class LootRange
{
    /// <summary>
    /// How far from the nearest of its storages an animal may lie when nothing else is set, in world units: 300 m.
    /// </summary>
    const int Standard = 3000;

    /// <summary>
    /// Starts watching.
    /// </summary>
    public static void Watch(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(CarrySystem), "Forageable") ?? throw new MissingMethodException(nameof(CarrySystem), "Forageable"),
            postfix: new HarmonyMethod(typeof(LootRange), nameof(NearHome)));

    /// <summary>
    /// The settings of a kind of work with the distance that holds when none is set.
    /// </summary>
    public static JobRule Shown(WorkKind kind, JobRule rule) => kind == WorkKind.Loot && rule.Reach == 0 ? rule with { Reach = Standard } : rule;

    /// <summary>
    /// Runs after the game found that <paramref name="cold"/> may loot the animal in slot <paramref name="s"/>, on any thread.
    /// </summary>
    static void NearHome(World world, CharacterCold cold, int s, ref bool __result)
    {
        if (!__result || !ByPriority(cold) || world.SystemOf<JobSystem>() is not { } jobs) return;

        float reach = Shown(WorkKind.Loot, jobs.RuleOf(world, cold, WorkKind.Loot)).Reach;
        __result = WayHome.Nearest(world, cold, world.Characters.Next[s].Position) is { Far: var far } && far <= reach;
    }

    /// <summary>
    /// Whether the character has the looting job from its priorities, or is asked about for them, and not from the player.
    /// </summary>
    static bool ByPriority(CharacterCold cold)
    {
        bool mine = false;
        foreach (var job in cold.Jobs)
        {
            if (job.Type != TaskType.LootAnimalsJob) continue;
            if (ReservedJob.RoleOf(job) is null && !ReferenceEquals(job, Fallback.Asked)) return false;

            mine = true;
        }

        return mine;
    }
}
