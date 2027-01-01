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
/// <see cref="WorkKinds.Order"/>, that has something to do now in its base (<see cref="Homes"/>), at the station whose skill the character is best at, then the building with the fewest
/// workers sent, then the fewest who could work there, then the nearest. Serial phases only.
/// </summary>
sealed class Fallback(World world, StockCheck stock, IReadOnlyDictionary<string, int> sent, HaulClaims claims, Func<Machine, CharacterCold, bool> wouldFit,
    Func<Machine, WorkKind, int> ableAt)
{
    /// <summary>
    /// A job that may be given, with what it is ranked by within its kind. The way is the distance to its building, or for a haul to a storage the one
    /// to the goods and on to it.
    /// </summary>
    readonly record struct Candidate(PermaJob Job, WorkKind Kind, int Level, int Sent, int Able, float DistanceSquared, float Way)
    {
        /// <summary>
        /// Whether it is worth leaving the station of <paramref name="here"/> for: nobody was sent to it, and the character is better at it, or as
        /// good and fewer could work there.
        /// </summary>
        public bool Beats(Post here) => Sent == 0 && (Level > here.Level || Level == here.Level && Able < here.Able);
    }

    /// <summary>
    /// The station a character is at: its whole level in the skill used there, and how many could work there.
    /// </summary>
    readonly record struct Post(int Level, int Able);

    /// <summary>
    /// How long after a load a body may still be linked to its carrier, in ticks.
    /// </summary>
    const int ResumeTicks = 90;

    /// <summary>
    /// How long, in ticks, a character stays at work it was given before other work that can wait takes it away (half an hour of game time).
    /// </summary>
    const int SettleTicks = 900;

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

        if (!JobSystem.Works(world, cold, worker) || cold.DiedTick >= 0 || OwnJobRuns(slot, cold))
        {
            Drop(world, slot, cold);
            return;
        }

        // A load under way is delivered first.
        if (at >= 0 && Carries(world, slot, cold, at)) return;

        var now = at >= 0 ? WorkKinds.Of(world, cold.Jobs[at]) : null;
        bool runs = now is { } kind && Open(worker, kind) && worker.Priorities[(int)kind] > 0 && Homes.Includes(world, worker, cold.Jobs[at].Site ?? "") && Allowed(cold.Jobs[at], kinds[(int)kind]) && !Trained(cold, cold.Jobs[at].Site) && HeldRuns(slot, cold, at);
        bool settled = runs && !Urgent(now!.Value) && (world.Tick < worker.SettledUntil || Fetches(slot, cold, at));
        foreach (var group in Ranked(worker))
        {
            bool stays = runs && group.Contains(now!.Value);
            if (settled && !Urgent(group[0]))
            {
                if (stays) return;
                continue;
            }

            if (Pick(slot, cold, worker, group, kinds, stays, stays ? PostOf(cold, cold.Jobs[at], now!.Value) : null) is not { } job)
            {
                if (stays) return;
                continue;
            }

            Drop(world, slot, cold);
            Hold(cold, job);
            worker.SettledUntil = world.Tick + SettleTicks;
            DecisionSystem.Request(cold);
            return;
        }

        Drop(world, slot, cold);
    }

    /// <summary>
    /// Whether a kind of work is done at once, whatever the character is at.
    /// </summary>
    static bool Urgent(WorkKind kind) => kind is WorkKind.Guard or WorkKind.Medic or WorkKind.Rescue or WorkKind.Engineer or WorkKind.Turrets;

    /// <summary>
    /// The work by priority that takes the body on the shoulder where it belongs; null for none now.
    /// </summary>
    PermaJob? Delivery(int slot, CharacterCold cold, Worker worker, JobRule[] kinds)
    {
        foreach (var group in Ranked(worker))
            if (group[0] is WorkKind.Rescue or WorkKind.Corpses or WorkKind.Guard
                && Pick(slot, cold, worker, group, kinds, stays: false, here: null) is { } job && WorkKinds.MovesBodies(job.Type)) return job;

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
    /// Whether the character may be given work of the kind now: one that is to rest only helps those worse off.
    /// </summary>
    static bool Open(Worker worker, WorkKind kind) => !worker.Resting || BedRest.Allows(kind);

    /// <summary>
    /// The kinds with a priority, first to last; the stations of the same priority together.
    /// </summary>
    static IEnumerable<WorkKind[]> Ranked(Worker worker) =>
        WorkKinds.Order.Where(k => worker.Priorities[(int)k] > 0 && Open(worker, k))
            .GroupBy(k => (Priority: worker.Priorities[(int)k], First: WorkKinds.Stations.Contains(k) ? WorkKinds.Stations[0] : k))
            .OrderBy(g => g.Key.Priority).Select(g => g.ToArray());

    /// <summary>
    /// The station of <paramref name="job"/>; null for a job at none, which is not left for another of its kind.
    /// </summary>
    Post? PostOf(CharacterCold cold, PermaJob job, WorkKind kind) =>
        WorkKinds.Stations.Contains(kind) && job.Site is { } site && world.Machines.Find(site) is { } machine
            ? new(LevelAt(cold, machine), ableAt(machine, kind)) : null;

    /// <summary>
    /// The character's whole level in the machine's trade, 0 for one that uses none: levels that show alike count as equal.
    /// </summary>
    static int LevelAt(CharacterCold cold, Machine machine) => machine.Data.Stat > 0 && WorkKinds.IsTrade(machine.Data) ? WorkerLimits.LevelOf(cold, machine.Data.Stat) : 0;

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
    /// Whether the character is on the way to the goods that job <paramref name="at"/> hauls.
    /// </summary>
    bool Fetches(int slot, CharacterCold cold, int at) =>
        cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job == at
        && (CharacterTask)world.Characters.Next[slot].Task == CharacterTask.Haul && (cold.HaulItem is not null || cold.HaulSite is not null && cold.HaulSite != cold.HaulTo);

    /// <summary>
    /// The best job of <paramref name="group"/> that can start now; null for none. A character that <paramref name="stays"/>, having work of
    /// the group, leaves only the station it is at, <paramref name="here"/>, and only for a better one.
    /// </summary>
    PermaJob? Pick(int slot, CharacterCold cold, Worker worker, WorkKind[] group, JobRule[] kinds, bool stays, Post? here)
    {
        if (stays && here is null) return null;

        foreach (var candidate in group.SelectMany(kind => Candidates(slot, cold, worker, kind)).OrderByDescending(c => c.Level).ThenBy(c => c.Sent).ThenBy(c => c.Able)
            .ThenBy(c => c.Way).ThenBy(c => c.Job.Site, StringComparer.Ordinal).ThenBy(c => (int)c.Job.Type))
        {
            if (here is { } post && !candidate.Beats(post)) continue;

            var job = candidate.Job;
            var rule = kinds[(int)candidate.Kind];
            if (rule.Reach > 0 && candidate.DistanceSquared > (float)rule.Reach * rule.Reach || !Allowed(job, rule)) continue;

            // Whom the player had it pick up stays with it: a prisoner on the way to a cage is no intruder to throw out.
            if (!cold.Carrying.IsNone && cold.Carrying != worker.Lifted && WorkKinds.MovesBodies(job.Type)) continue;

            // One the player gave too is the player's to run: it may be paused.
            if (Listed(cold, job)) continue;
            if (Ask(slot, cold, job).Can) return job;
        }

        return null;
    }

    #region For the crew page

    /// <summary>
    /// How each kind with a priority stands for the character, in the order they are looked at. <paramref name="held"/> tells a machine that is to make no more.
    /// </summary>
    public IReadOnlyList<WorkView> Explain(int slot, CharacterCold cold, Worker worker, JobRule[] kinds, Func<Machine, bool> held)
    {
        int at = ReservedJob.IndexIn(cold);
        var job = at >= 0 ? cold.Jobs[at] : null;
        var now = job is null ? null : WorkKinds.Of(world, job);

        return [.. WorkKinds.Order.Where(k => worker.Priorities[(int)k] > 0).OrderBy(k => worker.Priorities[(int)k])
            .Select(k => k == now ? new WorkView(k, WorkState.Ready, job!.Site ?? "", default) : Standing(slot, cold, worker, k, kinds[(int)k], held))];
    }

    /// <summary>
    /// The first job of <paramref name="kind"/> the character could start, best first as they are picked, or the cause closest to one.
    /// </summary>
    WorkView Standing(int slot, CharacterCold cold, Worker worker, WorkKind kind, JobRule rule, Func<Machine, bool> held)
    {
        var worst = new WorkView(kind, WorkKinds.Untargeted(kind).Count > 0 ? WorkState.Nothing : WorkState.NoStation, "", default);
        foreach (var type in WorkKinds.Untargeted(kind))
            if (Judge(PermaJob.Untargeted(type)) is { State: WorkState.Ready } ready) return ready;

        var from = world.Characters.Next[slot].Position;
        var stations = world.Machines.All.Where(m => WorkKinds.JobsAt(m.Data, kind).Length > 0)
            .Select(m => (Machine: m, Site: world.Buildings.Find(m.Site)!)).Where(m => m.Site is { Complete: true } && Owns(world, cold, m.Site.Owner) && Homes.Includes(world, worker, m.Machine.Site))
            .Select(m => (m.Machine, Level: LevelAt(cold, m.Machine), Far: Vector3.DistanceSquared(m.Site.Position, from)));
        foreach (var (machine, _, far) in stations.OrderByDescending(m => m.Level).ThenBy(m => m.Far))
        {
            var early = held(machine) && kind != WorkKind.Hauling ? WorkState.Held : Shut(cold, machine, kind, rule, far);
            if (early is { } state) Keep(new(kind, state, machine.Site, default));
            else
                foreach (var type in WorkKinds.JobsAt(machine.Data, kind))
                    if (Judge(new PermaJob(type, machine.Site)) is { State: WorkState.Ready } ready) return ready;
        }

        return worst;

        WorkView Judge(PermaJob job)
        {
            var check = Allowed(job, rule) ? Ask(slot, cold, job) : default;
            var state = !Allowed(job, rule) ? WorkState.NoRoom : check.Can ? WorkState.Ready : check.Stuck.Shown ? WorkState.Stuck : WorkState.Nothing;

            return Keep(new(kind, state, job.Site ?? "", check.Stuck));
        }

        WorkView Keep(WorkView view)
        {
            if (view.State > worst.State) worst = view;

            return view;
        }
    }

    /// <summary>
    /// What keeps the character from the machine before the game is asked; null for nothing.
    /// </summary>
    WorkState? Shut(CharacterCold cold, Machine machine, WorkKind kind, JobRule rule, float distanceSquared)
    {
        if (distanceSquared >= ProductionSystem.JobRangeSq || rule.Reach > 0 && distanceSquared > (float)rule.Reach * rule.Reach) return WorkState.TooFar;
        if (kind is WorkKind.Hauling or WorkKind.Corpses) return null;
        if (sent.GetValueOrDefault(machine.Site) >= machine.Data.MaxOperators) return WorkState.Staffed;
        if (Trained(cold, machine.Site)) return WorkState.Trained;

        return wouldFit(machine, cold) ? null : WorkState.Limits;
    }

    #endregion

    IEnumerable<Candidate> Candidates(int slot, CharacterCold cold, Worker worker, WorkKind kind)
    {
        foreach (var type in WorkKinds.Untargeted(kind)) yield return new(PermaJob.Untargeted(type), kind, 0, 0, 0, 0, 0);

        var from = world.Characters.Next[slot].Position;
        foreach (var machine in world.Machines.All)
        {
            var types = WorkKinds.JobsAt(machine.Data, kind);
            if (types.Length == 0) continue;
            if (world.Buildings.Find(machine.Site) is not { Complete: true } site || !Owns(world, cold, site.Owner) || !Homes.Includes(world, worker, machine.Site)) continue;

            float distance = Vector3.DistanceSquared(site.Position, from);
            if (distance >= ProductionSystem.JobRangeSq) continue;

            int others = sent.GetValueOrDefault(machine.Site) - (ReservedJob.IndexIn(cold) is >= 0 and var at && cold.Jobs[at].Site == machine.Site ? 1 : 0);
            bool operated = kind is not (WorkKind.Hauling or WorkKind.Corpses);
            if (operated && (others >= machine.Data.MaxOperators || !wouldFit(machine, cold) || Trained(cold, machine.Site))) continue;

            var (level, able) = WorkKinds.Stations.Contains(kind) ? (LevelAt(cold, machine), ableAt(machine, kind)) : (0, 0);
            float way = MathF.Sqrt(distance);
            if (kind == WorkKind.Hauling)
            {
                // Haulers to one storage are told apart by their goods; one is enough to fill a machine.
                if (!machine.Data.IsStorage && others > 0) continue;
                if (machine.Data.IsStorage && claims.WayFor(cold.LastingId.Value, from, machine) is { } trip) (others, way) = (0, trip);
            }

            foreach (var type in types) yield return new(new PermaJob(type, machine.Site), kind, level, others, able, distance, way);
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
    /// The job the game is asked about now, which stands in a list without being the player's.
    /// </summary>
    public static PermaJob? Asked { get; private set; }

    /// <summary>
    /// Asks the game whether the character could start <paramref name="job"/> now and what keeps it from it, with the job, and the one that finishes it, on its
    /// list only for the question.
    /// </summary>
    DecisionCheck Ask(int slot, CharacterCold cold, PermaJob job)
    {
        int at = cold.Jobs.Count;
        Asked = job;
        cold.Jobs.Add(job);
        if (WorkKinds.CompanionOf(job.Type) is { } companion) cold.Jobs.Add(PermaJob.Untargeted(companion));
        try
        {
            return world.Decisions.JobCheck(world, slot, at);
        }
        finally
        {
            Asked = null;
            cold.Jobs.RemoveRange(at, cold.Jobs.Count - at);
        }
    }

    /// <summary>
    /// Whether a building of faction <paramref name="owner"/> is the character's to work at.
    /// </summary>
    public static bool Owns(World world, CharacterCold cold, int owner) => owner == cold.Faction || world.Players.OfCharacter(cold)?.Index == owner;
}
