using Meitou.Data.Gameplay.Ai;

namespace JobManager;

/// <summary>
/// What the player set on one job, or on a whole kind of work (room and distance only).
/// </summary>
public readonly record struct JobRule
{
    /// <summary>
    /// The highest group, the farthest distance (world units, 10 a metre: the reach the game itself gives a job) and the largest stock.
    /// </summary>
    public const int MaxGroup = 8, MaxReach = 6500, MaxStock = 1_000_000;

    /// <summary>
    /// The job is passed over until resumed. On the whole of Hauling: nobody who works by priority puts away what it carries and does not need.
    /// </summary>
    public bool Paused { get; init; }

    /// <summary>
    /// The hauling job is passed over while its storage holds this many; 0 for no limit. Work at a machine has the machine's own order.
    /// </summary>
    public int StopAt { get; init; }

    /// <summary>
    /// The job is passed over while no storage in reach has room for what it makes.
    /// </summary>
    public bool WhileRoom { get; init; }

    /// <summary>
    /// The job is passed over while its building or character is farther than this from the worker, in world units; 0 for the game's own reach.
    /// </summary>
    public int Reach { get; init; }

    /// <summary>
    /// The group the job is in, 1 for A; 0 for none.
    /// </summary>
    public int Group { get; init; }

    /// <summary>
    /// Whether a job of this type takes <see cref="StopAt"/>.
    /// </summary>
    public static bool HasStock(TaskType type) => type == TaskType.OperateStorage;

    /// <summary>
    /// Whether anything can make the character pass over the job.
    /// </summary>
    public bool Limits => Paused || StopAt > 0 || WhileRoom || Reach > 0;

    /// <summary>
    /// The rule with one setting changed; a value out of range is brought into it.
    /// </summary>
    public JobRule With(JobSetting setting, int value) => setting switch
    {
        JobSetting.Paused => this with { Paused = value != 0 },
        JobSetting.StopAt => this with { StopAt = Math.Clamp(value, 0, MaxStock) },
        JobSetting.WhileRoom => this with { WhileRoom = value != 0 },
        JobSetting.Reach => this with { Reach = Math.Clamp(value, 0, MaxReach) },
        JobSetting.Group => this with { Group = Math.Clamp(value, 0, MaxGroup) },
        _ => this,
    };

    /// <summary>
    /// Writes the rule, for a save or the network.
    /// </summary>
    public void Write(BinaryWriter writer)
    {
        writer.Write((byte)Flags);
        writer.Write((byte)Group);
        writer.Write(StopAt);
        writer.Write(Reach);
    }

    /// <summary>
    /// Reads what <see cref="Write"/> wrote.
    /// </summary>
    public static JobRule Read(BinaryReader reader)
    {
        int flags = reader.ReadByte();
        var rule = new JobRule { Paused = (flags & 1) != 0, WhileRoom = (flags & 2) != 0 };

        return rule.With(JobSetting.Group, reader.ReadByte()).With(JobSetting.StopAt, reader.ReadInt32())
            .With(JobSetting.Reach, reader.ReadInt32());
    }

    /// <summary>
    /// The yes/no settings as bits, for the save, the network and the state hash.
    /// </summary>
    internal int Flags => (Paused ? 1 : 0) | (WhileRoom ? 2 : 0);
}

/// <summary>
/// The settings a player changes on a job.
/// </summary>
public enum JobSetting
{
    Paused,
    StopAt,
    WhileRoom,
    Reach,
    Group,
}

/// <summary>
/// Why a job is passed over now.
/// </summary>
public enum JobBlock : byte
{
    None,
    Paused,
    Enough,
    NoRoom,
    TooFar,
}
