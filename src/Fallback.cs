using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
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
    /// How long after a load a body may still be linked to its carrier, in ticks.
    /// </summary>
    const int ResumeTicks = 90;

    /// <summary>
    /// Looks again at what the character does by priority: keeps it, changes it or takes it away.
    /// </summary>
    public void Look(int slot, CharacterCold cold, Worker worker, JobRule[] kinds)
    {
        KeepWatch(slot, cold, worker);
        ReservedJob.Arrange(cold);
        int at = ReservedJob.IndexIn(cold);

        if (worker.ResumesUntil > 0)
        {
            worker.ResumesUntil = Math.Min(worker.ResumesUntil, world.Tick + ResumeTicks);
            worker.Lifted = cold.Carrying;
            if (!cold.Carrying.IsNone || world.Tick >= worker.ResumesUntil) worker.ResumesUntil = 0;
        }

        // Someone on the shoulder is brought to the end of the way first, whatever else there is to do.
        if (cold.DiedTick < 0 && BringsBody(cold, at))
        {
            worker.Lifted = cold.Carrying;
            if (HeldRuns(slot, cold, at)) return;
        }

        // One lifted by priority whose way was broken off, by a load or for want of a bed, goes on as soon as it can.
        if (cold.DiedTick < 0 && !cold.Carrying.IsNone && cold.Carrying == worker.Lifted && Delivery(slot, cold, worker, kinds) is { } delivery)
        {
            Drop(world, slot, cold);
            Hold(cold, delivery);
            DecisionSystem.Request(cold);
            return;
        }

        if (!worker.Prioritised || cold.DiedTick >= 0 || OwnJobRuns(slot, cold))
        {
            Drop(world, slot, cold);
            return;
        }

        // A load under way is delivered first.
        if (at >= 0 && Carries(world, slot, cold, at)) return;

        var now = at >= 0 ? WorkKinds.Of(world, cold.Jobs[at]) : null;
        foreach (var kind in Ranked(worker))
        {
            var rule = kinds[(int)kind];
            if (kind == now && Allowed(cold.Jobs[at], rule) && !Trained(cold, cold.Jobs[at].Site) && HeldRuns(slot, cold, at)) return;
            if (Pick(slot, cold, worker, kind, rule) is not { } job) continue;

            Drop(world, slot, cold);
            Hold(cold, job);
            DecisionSystem.Request(cold);
            return;
        }

        Drop(world, slot, cold);
    }

    /// <summary>
    /// The work by priority that takes the body on the shoulder where it belongs; null for none now.
    /// </summary>
    PermaJob? Delivery(int slot, CharacterCold cold, Worker worker, JobRule[] kinds)
    {
        foreach (var kind in Ranked(worker))
            if (kind is WorkKind.Rescue or WorkKind.Corpses or WorkKind.Guard
                && Pick(slot, cold, worker, kind, kinds[(int)kind]) is { } job && WorkKinds.MovesBodies(job.Type)) return job;

        return null;
    }

    /// <summary>
    /// Puts the work picked in the list, with the job that finishes it unless the player gave that one.
    /// </summary>
    static void Hold(CharacterCold cold, PermaJob job)
    {
        cold.Jobs.Add(ReservedJob.Mark(job, HeldRole.Work));
        if (WorkKinds.CompanionOf(job.Type) is { } companion && PermaJobs.IndexOf(cold, companion) < 0)
            cold.Jobs.Add(ReservedJob.Mark(PermaJob.Untargeted(companion), HeldRole.Companion));
        ReservedJob.Arrange(cold);
    }

    /// <summary>
    /// Keeps a guard on the lookout for enemies, unless the player gave it "Attacking enemies", and takes the lookout off anyone else.
    /// </summary>
    void KeepWatch(int slot, CharacterCold cold, Worker worker)
    {
        bool own = cold.Jobs.Exists(j => j.Type == TaskType.AttackEnemies && ReservedJob.RoleOf(j) is null);
        bool wanted = worker.Priorities[(int)WorkKind.Guard] > 0 && cold.DiedTick < 0 && !own;
        int at = ReservedJob.IndexIn(cold, HeldRole.Watch);
        if (wanted == at >= 0) return;

        if (wanted) cold.Jobs.Add(ReservedJob.Mark(PermaJob.Untargeted(TaskType.AttackEnemies), HeldRole.Watch));
        else ProductionSystem.RemoveJob(world, slot, at);
    }

    /// <summary>
    /// Whether the character has a body on its shoulder that its work by priority, at <paramref name="at"/>, takes somewhere.
    /// </summary>
    public static bool BringsBody(CharacterCold cold, int at) => at >= 0 && !cold.Carrying.IsNone && WorkKinds.MovesBodies(cold.Jobs[at].Type);

    /// <summary>
    /// Whether the work by priority, or the job that finishes it, can run now.
    /// </summary>
    bool HeldRuns(int slot, CharacterCold cold, int at) =>
        world.Decisions.JobCheck(world, slot, at).Can
        || ReservedJob.IndexIn(cold, HeldRole.Companion) is >= 0 and var companion && world.Decisions.JobCheck(world, slot, companion).Can;

    /// <summary>
    /// Takes the work by priority away. A load under way is still delivered; any other task ends.
    /// </summary>
    public static void Drop(World world, int slot, CharacterCold cold)
    {
        if (ReservedJob.IndexIn(cold, HeldRole.Companion) is >= 0 and var companion) ProductionSystem.RemoveJob(world, slot, companion);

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
    /// The kinds with a priority, first to last.
    /// </summary>
    static IEnumerable<WorkKind> Ranked(Worker worker) =>
        WorkKinds.Order.Where(k => worker.Priorities[(int)k] > 0).OrderBy(k => worker.Priorities[(int)k]);

    /// <summary>
    /// Whether one of the player's own jobs can run now, so the priorities wait.
    /// </summary>
    bool OwnJobRuns(int slot, CharacterCold cold)
    {
        for (int k = 0; k < cold.Jobs.Count; k++)
            if (ReservedJob.RoleOf(cold.Jobs[k]) is null && world.Decisions.JobCheck(world, slot, k).Can) return true;

        return false;
    }

    /// <summary>
    /// Whether the character is on a haul of job <paramref name="at"/> with goods already on it.
    /// </summary>
    static bool Carries(World world, int slot, CharacterCold cold, int at) =>
        cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job == at
        && (CharacterTask)world.Characters.Next[slot].Task == CharacterTask.Haul && cold.HaulItem is null && cold.HaulFetch is null;

    /// <summary>
    /// The best job of <paramref name="kind"/> that can start now; null for none.
    /// </summary>
    PermaJob? Pick(int slot, CharacterCold cold, Worker worker, WorkKind kind, JobRule rule)
    {
        foreach (var candidate in Candidates(slot, cold, kind).OrderBy(c => c.Sent).ThenBy(c => c.DistanceSquared)
            .ThenBy(c => c.Job.Site, StringComparer.Ordinal).ThenBy(c => (int)c.Job.Type))
        {
            var job = candidate.Job;
            if (rule.Reach > 0 && candidate.DistanceSquared > (float)rule.Reach * rule.Reach || !Allowed(job, rule)) continue;

            // Whom the player had it pick up stays with it: a prisoner on the way to a cage is no intruder to throw out.
            if (!cold.Carrying.IsNone && cold.Carrying != worker.Lifted && WorkKinds.MovesBodies(job.Type)) continue;

            // One the player gave too is the player's to run: it may be paused.
            if (Listed(cold, job)) continue;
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
            bool operated = kind is not (WorkKind.Hauling or WorkKind.Corpses);
            if (operated && (others >= machine.Data.MaxOperators || !wouldFit(machine, cold) || Trained(cold, machine.Site))) continue;

            foreach (var type in types) yield return new(new PermaJob(type, machine.Site), others, distance);
        }
    }

    /// <summary>
    /// Whether the kind's stock and room settings let <paramref name="job"/> run.
    /// </summary>
    bool Allowed(PermaJob job, JobRule rule) => JobSystem.StockBlock(rule, stock.Of(job)) == JobBlock.None;

    /// <summary>
    /// Whether the building at <paramref name="site"/> is a training dummy that teaches the character no more: its panel's highest level is one below
    /// its cap.
    /// </summary>
    bool Trained(CharacterCold cold, string? site) =>
        site is not null && world.Machines.Find(site) is { Data: { IsTraining: true } dummy }
        && cold.Stats?[(StatsEnumerated)dummy.Stat] >= dummy.OutputValue - 1;

    static bool Listed(CharacterCold cold, PermaJob job)
    {
        for (int k = 0; k < cold.Jobs.Count; k++)
            if (ReservedJob.RoleOf(cold.Jobs[k]) is null && cold.Jobs[k].Type == job.Type && (job.Site is null || cold.Jobs[k].Site == job.Site)) return true;

        return false;
    }

    /// <summary>
    /// Asks the game whether the character could start <paramref name="job"/> now, with the job, and the one that finishes it, on its
    /// list only for the question.
    /// </summary>
    bool CanStart(int slot, CharacterCold cold, PermaJob job)
    {
        int at = cold.Jobs.Count;
        cold.Jobs.Add(job);
        if (WorkKinds.CompanionOf(job.Type) is { } companion) cold.Jobs.Add(PermaJob.Untargeted(companion));
        try
        {
            return world.Decisions.JobCheck(world, slot, at).Can;
        }
        finally
        {
            cold.Jobs.RemoveRange(at, cold.Jobs.Count - at);
        }
    }

    bool Owns(CharacterCold cold, int owner) => owner == cold.Faction || world.Players.OfCharacter(cold)?.Index == owner;
}
