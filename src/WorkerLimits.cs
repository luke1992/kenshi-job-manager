using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Who may work a production line: the lowest and highest level of the machine's skill (0 for no limit) and the one character it is for, by its
/// lasting id (0 for anyone). The level is the character's own, wounds and gear left out, so a line does not change hands with them.
/// </summary>
readonly record struct WorkerLimits(int Min, int Max, ulong Worker)
{
    /// <summary>
    /// The highest level a limit takes.
    /// </summary>
    const int Highest = 100;

    /// <summary>
    /// The limits a player's command names, within what they may be.
    /// </summary>
    public static WorkerLimits Of(int min, int max, ulong worker)
    {
        min = Math.Clamp(min, 0, Highest);

        return new(min, max <= 0 ? 0 : Math.Clamp(max, Math.Max(min, 1), Highest), worker);
    }

    /// <summary>
    /// Whether anyone may work the line.
    /// </summary>
    public bool Open => this == default;

    /// <summary>
    /// The character's level in a skill, a number of the game's, as the limits count it.
    /// </summary>
    public static int LevelOf(CharacterCold cold, int stat) => (int)(cold.Stats?[(StatsEnumerated)stat] ?? 0);

    /// <summary>
    /// Whether the character may work the line at a machine that uses the skill <paramref name="stat"/>.
    /// </summary>
    public bool Fits(CharacterCold cold, int stat)
    {
        if (Worker != 0 && cold.LastingId.Value != Worker) return false;
        if (Min == 0 && Max == 0 || stat <= 0) return true;

        int level = LevelOf(cold, stat);

        return (Min == 0 || level >= Min) && (Max == 0 || level <= Max);
    }

    /// <summary>
    /// The limits after one of the player's changes; <paramref name="worker"/> is the lasting id of the character it names.
    /// </summary>
    public WorkerLimits With(LineChange change, int by, ulong worker) => change switch
    {
        LineChange.MinSkill => this with { Min = (int)Math.Clamp((long)Min + by, 0, Max == 0 ? Highest : Max) },
        LineChange.MaxSkill => this with { Max = HighestAfter(by) },
        LineChange.Worker => this with { Worker = worker },
        _ => this,
    };

    int HighestAfter(int by)
    {
        if (Max == 0) return by < 0 ? Highest : 0;

        long max = (long)Max + by;

        return max > Highest ? 0 : (int)Math.Max(max, Math.Max(Min, 1));
    }

    /// <summary>
    /// The limits for the windows.
    /// </summary>
    public LimitsView View(World world)
    {
        var id = Worker == 0 ? CharacterId.None : world.LastingIds.Find(new(Worker));

        return new(Min, Max, id, Worker != 0 && id.IsNone);
    }

    public void Write(BinaryWriter writer)
    {
        writer.Write((byte)Min);
        writer.Write((byte)Max);
        writer.Write(Worker);
    }

    public static WorkerLimits Read(BinaryReader reader) =>
        new(Math.Min((int)reader.ReadByte(), Highest), Math.Min((int)reader.ReadByte(), Highest), reader.ReadUInt64());

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(Min);
        hasher.Add(Max);
        hasher.Add(Worker);
    }
}

/// <summary>
/// The characters who could work at each bench now: those at it, and those with the job on it whom no earlier job of their list keeps away. Worked
/// out once per look, for the benches with a limited line only. Serial phases only.
/// </summary>
sealed class Crew(World world, Func<CharacterCold, int, bool> passedOver)
{
    Dictionary<string, List<CharacterCold>>? _at;

    /// <summary>
    /// Those who could work at <paramref name="site"/>.
    /// </summary>
    public IReadOnlyList<CharacterCold> At(string site) => (_at ??= Find()).GetValueOrDefault(site) ?? [];

    Dictionary<string, List<CharacterCold>> Find()
    {
        var at = new Dictionary<string, List<CharacterCold>>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (world.Characters.Cold(slot) is not { DiedTick: < 0 } cold || world.Players.OfCharacter(cold) is null) continue;
            if (!ProductionSystem.Able(cold)) continue;

            foreach (string site in Sites(slot, cold))
            {
                if (!at.TryGetValue(site, out var crew)) at[site] = crew = [];
                if (!crew.Contains(cold)) crew.Add(cold);
            }
        }

        return at;
    }

    IEnumerable<string> Sites(int slot, CharacterCold cold)
    {
        if (cold.OperateSite is { } here) yield return here;

        for (int k = 0; k < cold.Jobs.Count; k++)
        {
            if (passedOver(cold, k)) continue;

            var job = cold.Jobs[k];
            bool bench = job.Type == Meitou.Data.Gameplay.Ai.TaskType.OperateMachinery && job.Site is { } site && world.Machines.Find(site)?.Craft is not null;
            if (bench) yield return job.Site!;
            else if (world.Decisions.JobCheck(world, slot, k).Can) yield break;
        }
    }
}
