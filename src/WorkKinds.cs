using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The kinds of work the priorities are set on. At the same priority the earlier one goes first.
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
}

/// <summary>
/// Which jobs and buildings each kind of work is.
/// </summary>
static class WorkKinds
{
    /// <summary>
    /// How many there are.
    /// </summary>
    public const int Count = 9;

    /// <summary>
    /// The jobs without a building that Medic is.
    /// </summary>
    static readonly TaskType[] MedicJobs = [TaskType.JobMedic, TaskType.SplintJob, TaskType.JobRepairRobot];

    /// <summary>
    /// The kind of <paramref name="job"/>; null for one the priorities leave alone (guarding, following, training and the like).
    /// </summary>
    public static WorkKind? Of(World world, PermaJob job) => job.Type switch
    {
        TaskType.JobMedic or TaskType.SplintJob or TaskType.JobRepairRobot => WorkKind.Medic,
        TaskType.JobBuilder => WorkKind.Engineer,
        TaskType.ManATurretPlayerJob => WorkKind.Turrets,
        TaskType.OperateStorage or TaskType.OperateAutomaticMachinery => WorkKind.Hauling,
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
        _ => [],
    };

    /// <summary>
    /// The jobs of <paramref name="kind"/> that a machine gives; none for a machine of another kind. An automatic one is emptied and filled.
    /// </summary>
    public static TaskType[] JobsAt(MachineData data, WorkKind kind)
    {
        if (data.Function == ObjectRanges.TurretFunction) return kind == WorkKind.Turrets ? [TaskType.ManATurretPlayerJob] : [];
        if (data.Operable && data.IsAutomatic)
            return kind == WorkKind.Hauling ? [TaskType.OperateAutomaticMachinery, TaskType.OperateStorage] : [];
        if (data.Operable) return Operated(data) == kind ? [TaskType.OperateMachinery] : [];

        return kind == WorkKind.Hauling && data.IsStorageBuilding ? [TaskType.OperateStorage] : [];
    }

    static WorkKind? Operated(MachineData data) =>
        !data.Operable ? null
            : data.IsResearch ? WorkKind.Research
            : data.Farm is not null ? WorkKind.Farming
            : data.IsCrafting ? WorkKind.Crafting
            : data.Function == MachineData.MineFunction ? WorkKind.Mining
            : WorkKind.Production;
}
