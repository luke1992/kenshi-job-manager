using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Names one job of a character's list by what it is, not by its row: a list never holds the same job on the same target twice, so the name
/// stays right when the list is reordered. <paramref name="Site"/> is empty for a job without a building.
/// </summary>
public readonly record struct JobRef(TaskType Type, string Site, CharacterId Target)
{
    /// <summary>
    /// The name of <paramref name="job"/>.
    /// </summary>
    public static JobRef Of(PermaJob job) => new(job.Type, job.Site ?? "", job.Character);
}

/// <summary>
/// A <see cref="JobRef"/> as it is kept in a save: the followed character by its lasting id, since a <see cref="CharacterId"/> is good for one
/// session only.
/// </summary>
readonly record struct SavedJob(int Type, string Site, ulong Target) : IComparable<SavedJob>
{
    /// <summary>
    /// The job's type and building as a list entry, for a job that is on no list.
    /// </summary>
    public PermaJob Unlisted() => Site.Length > 0 ? new((TaskType)Type, Site) : PermaJob.Untargeted((TaskType)Type);

    /// <summary>
    /// An order that is the same on every machine.
    /// </summary>
    public int CompareTo(SavedJob other)
    {
        int order = Type.CompareTo(other.Type);
        if (order == 0) order = string.CompareOrdinal(Site, other.Site);

        return order != 0 ? order : Target.CompareTo(other.Target);
    }
}
