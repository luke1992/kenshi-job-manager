using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The one place at the end of a character's job list that the priorities fill. The game works only jobs that are in the list, so the work
/// picked goes there, marked, and is left out of the list the game publishes: the player sees only the jobs they gave.
/// </summary>
static class ReservedJob
{
    /// <summary>
    /// The job objects the priorities made. A mark goes with the object, so it needs no upkeep.
    /// </summary>
    static readonly ConditionalWeakTable<PermaJob, object> Marks = [];

    /// <summary>
    /// The shortened copy of each published list that ends with a marked job: the same one while the list is the same, as the game expects.
    /// </summary>
    static readonly ConditionalWeakTable<object, PermaJob[]> Shortened = [];

    /// <summary>
    /// The place of the marked job in <paramref name="cold"/>'s list; -1 for none.
    /// </summary>
    public static int IndexIn(CharacterCold cold)
    {
        for (int i = cold.Jobs.Count - 1; i >= 0; i--)
            if (Marks.TryGetValue(cold.Jobs[i], out _)) return i;

        return -1;
    }

    /// <summary>
    /// A marked copy of <paramref name="job"/>.
    /// </summary>
    public static PermaJob Mark(PermaJob job)
    {
        var marked = job with { };
        Marks.Add(marked, marked.Type);

        return marked;
    }

    /// <summary>
    /// Makes the marked job at <paramref name="index"/> one of the player's own.
    /// </summary>
    public static void Unmark(CharacterCold cold, int index) => cold.Jobs[index] = cold.Jobs[index] with { };

    /// <summary>
    /// Hides the marked jobs from what the game publishes. False when this version of the game has no such place: the job then shows in the list.
    /// </summary>
    public static bool Hide(Harmony harmony)
    {
        if (AccessTools.Method(typeof(World), "FillOrders") is not { } publish) return false;

        harmony.Patch(publish, postfix: new HarmonyMethod(typeof(ReservedJob), nameof(LeaveOut)));
        return true;
    }

    /// <summary>
    /// Runs after a character's orders and jobs are put into its snapshot, on any thread.
    /// </summary>
    static void LeaveOut(CharacterSnapshot s)
    {
        var jobs = s.Jobs;
        if (jobs.Count == 0 || !Marks.TryGetValue(jobs[^1], out _)) return;

        s.Jobs = Shortened.GetValue(jobs, static all => [.. ((IReadOnlyList<PermaJob>)all).SkipLast(1)]);
        if (s.JobsStuck.Count > s.Jobs.Count) s.JobsStuck = [.. s.JobsStuck.Take(s.Jobs.Count)];
    }
}
