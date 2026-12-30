namespace JobManager;

/// <summary>
/// What is set on one character: a rule by job, the priorities, and, worked out from them, the jobs passed over now.
/// </summary>
sealed class Worker
{
    /// <summary>
    /// The jobs with something set; a job without has no entry.
    /// </summary>
    public Dictionary<SavedJob, JobRule> Rules { get; } = [];

    /// <summary>
    /// The priority of each <see cref="WorkKind"/>, 0 for none.
    /// </summary>
    public byte[] Priorities { get; } = new byte[WorkKinds.Count];

    /// <summary>
    /// The jobs passed over and why, replaced whole by each pass so the parallel think reads a settled one. Not saved: worked out again.
    /// </summary>
    public IReadOnlyDictionary<SavedJob, JobBlock> Blocked { get; set; } = new Dictionary<SavedJob, JobBlock>();

    /// <summary>
    /// The stock last counted for the jobs with a stock condition, for the window.
    /// </summary>
    public Dictionary<SavedJob, int> Stock { get; } = [];

    /// <summary>
    /// The job the priorities gave, which the game's list holds in the reserved place; null for none.
    /// </summary>
    public SavedJob? Doing { get; set; }

    /// <summary>
    /// Whether <see cref="Doing"/> was just read from a save, so the list's job still wants its mark.
    /// </summary>
    public bool Loaded { get; set; }

    /// <summary>
    /// Whether any kind of work has a priority.
    /// </summary>
    public bool Prioritised => Priorities.AsSpan().ContainsAnyExcept((byte)0);

    /// <summary>
    /// Whether nothing is set, so the character needs no entry.
    /// </summary>
    public bool Empty => Rules.Count == 0 && !Prioritised && Doing is null;

    /// <summary>
    /// The rule on <paramref name="job"/>.
    /// </summary>
    public JobRule this[SavedJob job]
    {
        get => Rules.GetValueOrDefault(job);
        set
        {
            if (value == default) Rules.Remove(job);
            else Rules[job] = value;
        }
    }
}
