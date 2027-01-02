using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The kinds of work the priorities are set on. Saves hold them by number, so a new one goes to the end; <see cref="WorkKinds.Order"/> is their order.
/// </summary>
public enum WorkKind
{
    Medic,
    Engineer,
    Turrets,
    Farming,
    Mining,
    Production,
    Crafting,
    Research,
    Hauling,
    Rescue,
    Corpses,
    Loot,
    Train,
    Guard,
}

/// <summary>
/// Which jobs and buildings each kind of work is.
/// </summary>
static class WorkKinds
{
    /// <summary>
    /// How many there are.
    /// </summary>
    public const int Count = 14;

    /// <summary>
    /// The order they are shown in; at the same priority the earlier one goes first.
    /// </summary>
    public static readonly WorkKind[] Order =
    [
        WorkKind.Guard, WorkKind.Medic, WorkKind.Rescue, WorkKind.Engineer, WorkKind.Turrets, WorkKind.Farming, WorkKind.Mining, WorkKind.Production,
        WorkKind.Crafting, WorkKind.Research, WorkKind.Hauling, WorkKind.Loot, WorkKind.Corpses, WorkKind.Train,
    ];

    /// <summary>
    /// The kinds that are a place to work at. Those a character gives the same priority are one to it: it goes where it is best, and among
    /// equals where the fewest others could.
    /// </summary>
    public static readonly WorkKind[] Stations =
        [WorkKind.Turrets, WorkKind.Farming, WorkKind.Mining, WorkKind.Production, WorkKind.Crafting, WorkKind.Research];

    /// <summary>
    /// The skills some kinds of work take whatever machines there are.
    /// </summary>
    public static readonly (WorkKind Kind, StatsEnumerated Skill)[] OwnSkills =
    [
        (WorkKind.Medic, StatsEnumerated.Medic), (WorkKind.Engineer, StatsEnumerated.Engineering), (WorkKind.Turrets, StatsEnumerated.Turrets),
        (WorkKind.Research, StatsEnumerated.Science),
    ];

    /// <summary>
    /// The limits a kind of work can have: whether it brings goods, which need room, and whether it has a place, which can be too far: for
    /// <see cref="WorkKind.Loot"/> that is the animal, from the storages.
    /// </summary>
    public static (bool Goods, bool Target) LimitsOf(WorkKind kind) =>
        (kind is WorkKind.Farming or WorkKind.Mining or WorkKind.Production or WorkKind.Crafting or WorkKind.Hauling,
            kind is not (WorkKind.Medic or WorkKind.Engineer or WorkKind.Rescue or WorkKind.Guard));

    /// <summary>
    /// Whether the machine is worked with a trade, or with no skill at all. Some mods have stations that use a skill of the body, as the patrols
    /// that use athletics: being good at that makes nobody the one for the work.
    /// </summary>
    public static bool IsTrade(MachineData data) => IsTrade((StatsEnumerated)data.Stat);

    /// <summary>
    /// Whether the skill is a trade, or none.
    /// </summary>
    public static bool IsTrade(StatsEnumerated skill) => skill is StatsEnumerated.None or StatsEnumerated.Labouring
        or StatsEnumerated.Science or StatsEnumerated.Engineering or StatsEnumerated.Robotics or StatsEnumerated.SmithingWeapon
        or StatsEnumerated.SmithingArmour or StatsEnumerated.SmithingBow or StatsEnumerated.Medic or StatsEnumerated.Turrets
        or StatsEnumerated.Farming or StatsEnumerated.Cooking;

    /// <summary>
    /// The jobs without a building that Medic is.
    /// </summary>
    static readonly TaskType[] MedicJobs = [TaskType.JobMedic, TaskType.SplintJob, TaskType.JobRepairRobot];

    /// <summary>
    /// The jobs Rescue is: fetching someone, and laying down one already on the shoulder.
    /// </summary>
    static readonly TaskType[] RescueJobs = [TaskType.FindAndRescueIfTheresBeds, TaskType.FindBedAndPutIn];

    /// <summary>
    /// The jobs Guard is: attacking enemies in sight, then carrying the ones knocked out from its home and from the town.
    /// </summary>
    static readonly TaskType[] GuardJobs = [TaskType.AttackEnemies, TaskType.PickupIntruders, TaskType.PickupIntrudersTown];

    /// <summary>
    /// The kind of <paramref name="job"/>; null for one the priorities leave alone (following and the like).
    /// </summary>
    public static WorkKind? Of(World world, PermaJob job) => job.Type switch
    {
        TaskType.JobMedic or TaskType.SplintJob or TaskType.JobRepairRobot => WorkKind.Medic,
        TaskType.JobBuilder => WorkKind.Engineer,
        TaskType.ManATurretPlayerJob => WorkKind.Turrets,
        TaskType.OperateStorage or TaskType.OperateAutomaticMachinery => WorkKind.Hauling,
        TaskType.FindAndRescueIfTheresBeds or TaskType.FindBedAndPutIn => WorkKind.Rescue,
        TaskType.DeadGuysGoInThePot => WorkKind.Corpses,
        TaskType.LootAnimalsJob => WorkKind.Loot,
        TaskType.UseTrainingDummy => WorkKind.Train,
        TaskType.AttackEnemies or TaskType.PickupIntruders or TaskType.PickupIntrudersTown => WorkKind.Guard,
        TaskType.OperateMachinery when job.Site is { } site && world.Machines.Find(site) is { } machine => Operated(machine.Data),
        _ => null,
    };

    /// <summary>
    /// The jobs of <paramref name="kind"/> that need no building.
    /// </summary>
    public static IReadOnlyList<TaskType> Untargeted(WorkKind kind) => kind switch
    {
        WorkKind.Medic => MedicJobs,
        WorkKind.Engineer => [TaskType.JobBuilder],
        WorkKind.Rescue => RescueJobs,
        WorkKind.Loot => [TaskType.LootAnimalsJob],
        WorkKind.Guard => GuardJobs,
        _ => [],
    };

    /// <summary>
    /// The job the game wants in the list beside <paramref name="type"/> to finish what that one starts; null for none.
    /// </summary>
    public static TaskType? CompanionOf(TaskType type) => type switch
    {
        TaskType.FindAndRescueIfTheresBeds => TaskType.FindBedAndPutIn,
        TaskType.PickupIntruders => TaskType.TakeIntruderOutside,
        TaskType.PickupIntrudersTown => TaskType.TakeIntruderOutsideTown,
        _ => null,
    };

    /// <summary>
    /// Whether a job of <paramref name="type"/> carries a body somewhere.
    /// </summary>
    public static bool MovesBodies(TaskType type) =>
        type is TaskType.FindAndRescueIfTheresBeds or TaskType.FindBedAndPutIn or TaskType.DeadGuysGoInThePot or TaskType.PickupIntruders
            or TaskType.PickupIntrudersTown;

    /// <summary>
    /// The jobs of <paramref name="kind"/> that a machine gives; none for a machine of another kind. An automatic one is emptied and filled.
    /// </summary>
    public static TaskType[] JobsAt(MachineData data, WorkKind kind) => Jobs.GetValue(data, AllJobsAt)[(int)kind];

    /// <summary>
    /// The jobs by kind of work at each sort of machine, found once: every look for work asks for every machine.
    /// </summary>
    static readonly ConditionalWeakTable<MachineData, TaskType[][]> Jobs = [];

    static TaskType[][] AllJobsAt(MachineData data) => [.. Enumerable.Range(0, Count).Select(kind => FindJobsAt(data, (WorkKind)kind))];

    static TaskType[] FindJobsAt(MachineData data, WorkKind kind)
    {
        if (data.Function == ObjectRanges.TurretFunction) return kind == WorkKind.Turrets ? [TaskType.ManATurretPlayerJob] : [];
        if (data.IsTraining) return kind == WorkKind.Train ? [TaskType.UseTrainingDummy] : [];
        if (data.Function == TownBuildings.CorpseDisposalFunction) return kind == WorkKind.Corpses ? [TaskType.DeadGuysGoInThePot] : [];
        if (data.Operable && data.IsAutomatic)
            return kind == WorkKind.Hauling ? [TaskType.OperateAutomaticMachinery, TaskType.OperateStorage] : [];
        if (data.Operable) return Operated(data) == kind ? [TaskType.OperateMachinery] : [];

        return kind == WorkKind.Hauling && data.IsStorageBuilding ? [TaskType.OperateStorage] : [];
    }

    /// <summary>
    /// The kind of work a machine that makes something is, with or without a worker.
    /// </summary>
    public static WorkKind KindOf(MachineData data) =>
        Operated(data) ?? (data.Farm is not null ? WorkKind.Farming : data.Function == MachineData.MineFunction ? WorkKind.Mining : WorkKind.Production);

    static WorkKind? Operated(MachineData data) =>
        !data.Operable ? null
            : data.IsResearch ? WorkKind.Research
            : data.Farm is not null ? WorkKind.Farming
            : data.IsCrafting ? WorkKind.Crafting
            : data.Function == MachineData.MineFunction ? WorkKind.Mining
            : WorkKind.Production;
}
