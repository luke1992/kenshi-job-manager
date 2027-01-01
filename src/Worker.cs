using Meitou.Simulation;

namespace JobManager;

/// <summary>
/// A job the priorities hold in the list: its type, its building ("" for none) and what it is there for.
/// </summary>
readonly record struct HeldJob(int Type, string Site, HeldRole Role);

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
    /// The key of the base it works in, "" for any place, null while it has none yet, and whether that is its own and not its squad's.
    /// </summary>
    public string? Home { get; set; }
    public bool OwnHome { get; set; }

    /// <summary>
    /// The squad it was last seen in. Not saved, as the game numbers the squads anew at each load.
    /// </summary>
    public int? Squad { get; set; }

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
    /// Every job the priorities hold in the game's list, <see cref="Doing"/> among them, for the save.
    /// </summary>
    public IReadOnlyList<HeldJob> Held { get; set; } = [];

    /// <summary>
    /// The body lifted by priority: only that one is carried on by priority, never one the player had it pick up.
    /// </summary>
    public CharacterId Lifted { get; set; } = CharacterId.None;

    /// <summary>
    /// After a load, the last tick at which the body on the shoulder is taken for the one lifted by priority: the game links the two a moment later.
    /// 0 for none.
    /// </summary>
    public long ResumesUntil { get; set; }

    /// <summary>
    /// Whether <see cref="Held"/> was just read from a save, so the list's jobs still want their marks.
    /// </summary>
    public bool Loaded { get; set; }

    /// <summary>
    /// The way to the storages it is on with what it does not need; null for none. Not saved, as the times below: it sets out again.
    /// </summary>
    public Trip? Trip { get; set; }

    /// <summary>
    /// Whether it was on such a way when the game was saved: the load brings back the walk alone, which is ended.
    /// </summary>
    public bool TripLoaded { get; set; }

    /// <summary>
    /// The work it did when its pack was last looked at.
    /// </summary>
    public SavedJob? TripFrom { get; set; }

    /// <summary>
    /// The first tick of its next trip, and of the next while it stays at the same work.
    /// </summary>
    public long NextTrip { get; set; }
    public long NextRound { get; set; }

    /// <summary>
    /// The machine whose goods it was just sent for and when; null once it is on its way. Not saved.
    /// </summary>
    public string? SentFor { get; set; }
    public long SentAt { get; set; }

    /// <summary>
    /// Where its haul went at the last look, null without one, and the machines it stopped at on the way since its first goods. Not saved.
    /// </summary>
    public string? Leg { get; set; }
    public HashSet<string> Stops { get; } = [];

    /// <summary>
    /// The move order it walks home by, null for none; whether it was last seen near home and had work
    /// there; and whether its own work led it away since
    /// (<see cref="WayHome"/>). Only the last is saved.
    /// </summary>
    public Meitou.Simulation.Player.OrderEntry? HomeWalk { get; set; }
    public bool Near { get; set; }
    public bool NearWork { get; set; }
    public bool Strayed { get; set; }

    /// <summary>
    /// Until when it stays at the work it was given, so that it does not turn round for each thing that comes up. Not saved.
    /// </summary>
    public long SettledUntil { get; set; }

    /// <summary>
    /// Whether it was badly hurt and is not well yet; null when not looked at since the load, after which one in a bed goes on resting.
    /// </summary>
    public bool? Unwell { get; set; }

    /// <summary>
    /// Whether it is left without work now so that it rests in a bed (<see cref="BedRest"/>). Not saved: worked out again.
    /// </summary>
    public bool Resting { get; set; }

    /// <summary>
    /// Whether any kind of work has a priority.
    /// </summary>
    public bool Prioritised => Priorities.AsSpan().ContainsAnyExcept((byte)0);

    /// <summary>
    /// Whether nothing is set, so the character needs no entry.
    /// </summary>
    public bool Empty => Rules.Count == 0 && !Prioritised && Doing is null && Held.Count == 0 && Home is null;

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
