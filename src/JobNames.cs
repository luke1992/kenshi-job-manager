using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// A job's text as the game's own list writes it: the job, then what it is on.
/// </summary>
static class JobNames
{
    /// <summary>
    /// The text of <paramref name="job"/>.
    /// </summary>
    public static string Of(WorldSnapshot snapshot, PermaJob job)
    {
        string name = Loc.Tr(PermaJobs.Text(job.Type) ?? job.Type.ToString());

        return TargetOf(snapshot, job) is { Length: > 0 } target ? name + ": " + target : name;
    }

    /// <summary>
    /// The name of the job's building or character; null when it has none or the snapshot does not hold it.
    /// </summary>
    static string? TargetOf(WorldSnapshot snapshot, PermaJob job)
    {
        if (job.Site is { } site && snapshot.Buildings.FirstOrDefault(b => b.Id == site) is { } building)
            return building.CustomName ?? Loc.Tr(building.Name);

        return !job.Character.IsNone && PermaJobs.PerTarget(job.Type)
            ? snapshot.Characters.FirstOrDefault(c => c.Id == job.Character)?.Name
            : null;
    }
}
