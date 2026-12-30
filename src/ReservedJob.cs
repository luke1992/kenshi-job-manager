using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// What a job the priorities put in the list is there for, in the order they stand in it.
/// </summary>
enum HeldRole : byte
{
    /// <summary>
    /// The work picked.
    /// </summary>
    Work,

    /// <summary>
    /// The job that finishes what the work starts (<see cref="WorkKinds.CompanionOf"/>).
    /// </summary>
    Companion,

    /// <summary>
    /// A guard's lookout: the game has a character look for enemies only while "Attacking enemies" is in its list. It is never run itself.
    /// </summary>
    Watch,
}

/// <summary>
/// The end of a character's job list, which the priorities fill. The game works only jobs that are in the list, so the work picked goes there,
/// marked, and is left out of the list the game publishes: the player sees only the jobs they gave.
/// </summary>
static class ReservedJob
{
    /// <summary>
    /// The job objects the priorities made, with their <see cref="HeldRole"/>. A mark goes with the object, so it needs no upkeep.
    /// </summary>
    static readonly ConditionalWeakTable<PermaJob, object> Marks = [];

    /// <summary>
    /// The shortened copy of each published list that ends with marked jobs: the same one while the list is the same, as the game expects.
    /// </summary>
    static readonly ConditionalWeakTable<object, PermaJob[]> Shortened = [];

    /// <summary>
    /// What <paramref name="job"/> is in the list for; null for one of the player's own.
    /// </summary>
    public static HeldRole? RoleOf(PermaJob job) => Marks.TryGetValue(job, out object? role) ? (HeldRole)role : null;

    /// <summary>
    /// The place of the marked job of <paramref name="role"/> in <paramref name="cold"/>'s list; -1 for none.
    /// </summary>
    public static int IndexIn(CharacterCold cold, HeldRole role = HeldRole.Work)
    {
        for (int i = cold.Jobs.Count - 1; i >= 0; i--)
            if (RoleOf(cold.Jobs[i]) == role) return i;

        return -1;
    }

    /// <summary>
    /// A marked copy of <paramref name="job"/>.
    /// </summary>
    public static PermaJob Mark(PermaJob job, HeldRole role)
    {
        var marked = job with { };
        Marks.Add(marked, role);

        return marked;
    }

    /// <summary>
    /// Makes the marked job at <paramref name="index"/> one of the player's own.
    /// </summary>
    public static void Unmark(CharacterCold cold, int index) => cold.Jobs[index] = cold.Jobs[index] with { };

    /// <summary>
    /// Moves the marked jobs behind those the player gave since, in the order of their roles; the running job's place follows it.
    /// </summary>
    public static void Arrange(CharacterCold cold)
    {
        static int Rank(PermaJob job) => RoleOf(job) is { } role ? 1 + (int)role : 0;

        bool sorted = true;
        for (int i = 1; i < cold.Jobs.Count; i++) sorted &= Rank(cold.Jobs[i - 1]) <= Rank(cold.Jobs[i]);
        if (sorted) return;

        var before = cold.Jobs.ToArray();
        var after = before.OrderBy(Rank).ToArray();
        for (int i = 0; i < after.Length; i++) cold.Jobs[i] = after[i];

        if (cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job >= 0 && run.Job < before.Length)
            cold.Running = run with { Job = Array.FindIndex(after, j => ReferenceEquals(j, before[run.Job])) };
    }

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
        if (jobs.Count == 0 || RoleOf(jobs[^1]) is null) return;

        s.Jobs = Shortened.GetValue(jobs, static all => [.. ((IReadOnlyList<PermaJob>)all).Reverse().SkipWhile(j => RoleOf(j) is not null).Reverse()]);
        if (s.JobsStuck.Count > s.Jobs.Count) s.JobsStuck = [.. s.JobsStuck.Take(s.Jobs.Count)];
    }
}
