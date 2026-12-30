using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Finds work by priority for a character whose own jobs leave it free: the first kind of work, by priority and then in the order of
/// <see cref="WorkKind"/>, that has something to do now, at the building with the fewest workers sent and then the nearest. Serial phases only.
/// </summary>
sealed class Fallback(World world, StockCheck stock, IReadOnlyDictionary<string, int> sent, Func<Machine, CharacterCold, bool> wouldFit)
{
    /// <summary>
    /// A job that may be given, with what it is ranked by within its kind.
    /// </summary>
    readonly record struct Candidate(PermaJob Job, int Sent, float DistanceSquared);

    /// <summary>
    /// Looks again at what the character does by priority: keeps it, changes it or takes it away.
    /// </summary>
    public void Look(int slot, CharacterCold cold, Worker worker, JobRule[] kinds)
    {
        int at = KeepLast(cold);
        if (!worker.Prioritised || cold.DiedTick >= 0 || OwnJobRuns(slot, cold, at))
        {
            if (at >= 0) Drop(world, slot, cold);
            return;
        }

        // A load under way is delivered first.
        if (at >= 0 && Carries(slot, cold, at)) return;

        var now = at >= 0 ? WorkKinds.Of(world, cold.Jobs[at]) : null;
        foreach (var kind in Ranked(worker))
        {
            var rule = kinds[(int)kind];
            if (kind == now && Allowed(cold.Jobs[at], rule) && world.Decisions.JobCheck(world, slot, at).Can) return;
            if (Pick(slot, cold, at, kind, rule) is not { } job) continue;

            if (at >= 0) Drop(world, slot, cold);
            cold.Jobs.Add(ReservedJob.Mark(job));
            DecisionSystem.Request(cold);
            return;
        }

        if (at >= 0) Drop(world, slot, cold);
    }

    /// <summary>
    /// Takes the reserved job away. A load under way is still delivered; any other task ends.
    /// </summary>
    public static void Drop(World world, int slot, CharacterCold cold)
    {
        int at = ReservedJob.IndexIn(cold);
        if (at < 0) return;

        if (Carries(world, slot, cold, at))
        {
            cold.Jobs.RemoveAt(at);
            cold.Running = cold.Running! with { Job = -1 };
            DecisionSystem.Request(cold);
        }
        else
        {
            ProductionSystem.RemoveJob(world, slot, at);
        }
    }

    /// <summary>
    /// Moves the reserved job behind those the player gave since, and answers its place; -1 for none.
    /// </summary>
    public static int KeepLast(CharacterCold cold)
    {
        int at = ReservedJob.IndexIn(cold), last = cold.Jobs.Count - 1;
        if (at < 0 || at == last) return at;

        var job = cold.Jobs[at];
        cold.Jobs.RemoveAt(at);
        cold.Jobs.Add(job);
        if (cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job >= at)
            cold.Running = run with { Job = run.Job == at ? last : run.Job - 1 };

        return last;
    }

    /// <summary>
    /// The kinds with a priority, first to last.
    /// </summary>
    static IEnumerable<WorkKind> Ranked(Worker worker) =>
        Enumerable.Range(0, WorkKinds.Count).Where(k => worker.Priorities[k] > 0).OrderBy(k => worker.Priorities[k]).Select(k => (WorkKind)k);

    /// <summary>
    /// Whether one of the player's own jobs can run now, so the priorities wait.
    /// </summary>
    bool OwnJobRuns(int slot, CharacterCold cold, int reserved)
    {
        for (int k = 0; k < cold.Jobs.Count; k++)
            if (k != reserved && world.Decisions.JobCheck(world, slot, k).Can) return true;

        return false;
    }

    bool Carries(int slot, CharacterCold cold, int at) => Carries(world, slot, cold, at);

    /// <summary>
    /// Whether the character is on a haul of job <paramref name="at"/> with goods already on it.
    /// </summary>
    static bool Carries(World world, int slot, CharacterCold cold, int at) =>
        cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job == at
        && (CharacterTask)world.Characters.Next[slot].Task == CharacterTask.Haul && cold.HaulItem is null && cold.HaulFetch is null;

    /// <summary>
    /// The best job of <paramref name="kind"/> that can start now; null for none.
    /// </summary>
    PermaJob? Pick(int slot, CharacterCold cold, int reserved, WorkKind kind, JobRule rule)
    {
        foreach (var candidate in Candidates(slot, cold, kind).OrderBy(c => c.Sent).ThenBy(c => c.DistanceSquared)
            .ThenBy(c => c.Job.Site, StringComparer.Ordinal).ThenBy(c => (int)c.Job.Type))
        {
            var job = candidate.Job;
            if (rule.Reach > 0 && candidate.DistanceSquared > (float)rule.Reach * rule.Reach || !Allowed(job, rule)) continue;

            // One the player gave too is the player's to run: it may be paused.
            if (Listed(cold, job, reserved)) continue;
            if (CanStart(slot, cold, job)) return job;
        }

        return null;
    }

    IEnumerable<Candidate> Candidates(int slot, CharacterCold cold, WorkKind kind)
    {
        foreach (var type in WorkKinds.Untargeted(kind)) yield return new(PermaJob.Untargeted(type), 0, 0);

        var from = world.Characters.Next[slot].Position;
        foreach (var machine in world.Machines.All)
        {
            var types = WorkKinds.JobsAt(machine.Data, kind);
            if (types.Length == 0) continue;
            if (world.Buildings.Find(machine.Site) is not { Complete: true } site || !Owns(cold, site.Owner)) continue;

            float distance = Vector3.DistanceSquared(site.Position, from);
            if (distance >= ProductionSystem.JobRangeSq) continue;

            int others = sent.GetValueOrDefault(machine.Site) - (ReservedJob.IndexIn(cold) is >= 0 and var at && cold.Jobs[at].Site == machine.Site ? 1 : 0);
            if (kind != WorkKind.Hauling && others >= machine.Data.MaxOperators) continue;

            if (kind != WorkKind.Hauling && !wouldFit(machine, cold)) continue;

            foreach (var type in types) yield return new(new PermaJob(type, machine.Site), others, distance);
        }
    }

    /// <summary>
    /// Whether the kind's stock and room settings let <paramref name="job"/> run.
    /// </summary>
    bool Allowed(PermaJob job, JobRule rule) => JobSystem.StockBlock(rule, stock.Of(job)) == JobBlock.None;

    static bool Listed(CharacterCold cold, PermaJob job, int reserved)
    {
        for (int k = 0; k < cold.Jobs.Count; k++)
            if (k != reserved && cold.Jobs[k].Type == job.Type && (job.Site is null || cold.Jobs[k].Site == job.Site)) return true;

        return false;
    }

    /// <summary>
    /// Asks the game whether the character could start <paramref name="job"/> now, with the job on its list only for the question.
    /// </summary>
    bool CanStart(int slot, CharacterCold cold, PermaJob job)
    {
        cold.Jobs.Add(job);
        try
        {
            return world.Decisions.JobCheck(world, slot, cold.Jobs.Count - 1).Can;
        }
        finally
        {
            cold.Jobs.RemoveAt(cold.Jobs.Count - 1);
        }
    }

    bool Owns(CharacterCold cold, int owner) => owner == cold.Faction || world.Players.OfCharacter(cold)?.Index == owner;
}
