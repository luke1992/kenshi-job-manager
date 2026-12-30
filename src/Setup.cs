using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Works out everyone's priorities from their skills and the faction's machines. Each character gets a main work at a station, shared out by the
/// places there are, then a second one; the rest it does last. What needs no skill is the same for everyone.
/// </summary>
sealed class Setup(IReadOnlyList<CharacterCold> crew, IReadOnlyList<(WorkKind Kind, Machine Machine)> stations, Func<Machine, CharacterCold, bool> mayWork)
{
    /// <summary>
    /// The fighting level under which nobody is made a guard: a guard goes for any enemy it sees.
    /// </summary>
    const float LowestGuard = 20;

    /// <summary>
    /// The priority of a second work, and of one left for when there is nothing else.
    /// </summary>
    const byte Second = 3, Last = 4;

    /// <summary>
    /// One character in so many gets the works few are needed for: guard, medic, engineer, turrets.
    /// </summary>
    const int Few = 4;

    readonly byte[][] _priorities = [.. crew.Select(_ => new byte[WorkKinds.Count])];

    /// <summary>
    /// The priorities by character, in the order of the crew, and in each by <see cref="WorkKind"/>.
    /// </summary>
    public byte[][] Priorities()
    {
        foreach (byte[] own in _priorities)
        {
            own[(int)WorkKind.Rescue] = 1;
            own[(int)WorkKind.Hauling] = 2;
            own[(int)WorkKind.Loot] = 3;
            own[(int)WorkKind.Corpses] = 3;
            own[(int)WorkKind.Train] = Last;
            own[(int)WorkKind.Medic] = Last;
            own[(int)WorkKind.Engineer] = Last;
            foreach (var kind in WorkKinds.Stations)
                if (kind != WorkKind.Turrets) own[(int)kind] = Last;
        }

        foreach (int best in Best(WorkKind.Medic)) _priorities[best][(int)WorkKind.Medic] = 1;
        foreach (int best in Best(WorkKind.Engineer)) _priorities[best][(int)WorkKind.Engineer] = 1;
        foreach (int best in Best(WorkKind.Guard))
            if (Level(best, WorkKind.Guard) >= LowestGuard) _priorities[best][(int)WorkKind.Guard] = 1;

        ShareStations();
        return _priorities;
    }

    /// <summary>
    /// The best quarter of the crew at <paramref name="kind"/>, at least one.
    /// </summary>
    IEnumerable<int> Best(WorkKind kind) =>
        Enumerable.Range(0, crew.Count).OrderByDescending(i => Level(i, kind)).Take((crew.Count + Few - 1) / Few);

    /// <summary>
    /// Gives the main works, the highest level first, up to each kind's share of all the places; then a kind left with nobody gets the one who
    /// loses the fewest levels by it, among those their own kind can spare, and the less skilled of two.
    /// The second work is the best of what is left. Where one skill is a character's best at two kinds, as a smith's is at the
    /// benches and at the stations that beat plates, the benches win, unless the skill is one that other work is for.
    /// </summary>
    void ShareStations()
    {
        var places = stations.GroupBy(s => s.Kind).ToDictionary(g => g.Key, g => g.Sum(s => Math.Max(1, s.Machine.Data.MaxOperators)));
        if (places.Count == 0) return;

        int total = places.Values.Sum();
        var pairs = Enumerable.Range(0, crew.Count)
            .SelectMany(i => places.Keys.Where(kind => MayWork(i, kind)).Select(kind => (Who: i, Kind: kind, Level: Level(i, kind))))
            .OrderByDescending(p => p.Level).ThenBy(p => p.Kind != WorkKind.Crafting ? 1 : IsCraftsman(p.Who, p.Level) ? 0 : 2).ThenBy(p => p.Kind).ThenBy(p => p.Who).ToArray();

        var main = new Dictionary<int, WorkKind>();
        var given = new Dictionary<WorkKind, int>();
        var levels = new Dictionary<int, float>();
        foreach (var (who, kind, level) in pairs)
        {
            if (main.ContainsKey(who) || given.GetValueOrDefault(kind) >= Most(kind)) continue;

            main[who] = kind;
            levels[who] = level;
            given[kind] = given.GetValueOrDefault(kind) + 1;
        }

        foreach (var kind in places.Keys.Where(k => !given.ContainsKey(k) && Most(k) > 0).Order())
        {
            var spare = pairs.Where(p => p.Kind == kind && main.TryGetValue(p.Who, out var own) && given[own] > 1)
                .OrderBy(p => levels[p.Who] - p.Level).ThenBy(p => p.Level).ThenBy(p => p.Who).ToArray();
            if (spare.Length == 0) continue;

            int who = spare[0].Who;
            given[main[who]]--;
            main[who] = kind;
            given[kind] = 1;
            levels[who] = spare[0].Level;
        }

        foreach (var (who, kind) in main) _priorities[who][(int)kind] = 1;
        foreach (var own in pairs.Where(p => p.Kind != WorkKind.Turrets && main.GetValueOrDefault(p.Who, WorkKind.Turrets) != p.Kind).GroupBy(p => p.Who))
            _priorities[own.Key][(int)own.First().Kind] = main.ContainsKey(own.Key) ? Second : (byte)1;

        // A gunner stays at the turret, so only a crew that can spare one has any.
        int Most(WorkKind kind)
        {
            int share = (crew.Count * places[kind] + total - 1) / total;

            return kind == WorkKind.Turrets ? Math.Min(share, crew.Count / Few) : share;
        }
    }

    /// <summary>
    /// Whether the character's best level at the benches, <paramref name="best"/>, is in a craft: not in the labour or science a few of them take.
    /// </summary>
    bool IsCraftsman(int who, float best) => stations.Any(s => s.Kind == WorkKind.Crafting && mayWork(s.Machine, crew[who])
        && (StatsEnumerated)s.Machine.Data.Stat is not (StatsEnumerated.None or StatsEnumerated.Labouring or StatsEnumerated.Science)
        && Skill(who, (StatsEnumerated)s.Machine.Data.Stat) >= best);

    /// <summary>
    /// Whether the limits set on the stations of <paramref name="kind"/> leave the character one to work.
    /// </summary>
    bool MayWork(int who, WorkKind kind) => stations.Any(s => s.Kind == kind && mayWork(s.Machine, crew[who]));

    /// <summary>
    /// The character's level at <paramref name="kind"/>: at stations, the best among the skills of those it may work.
    /// </summary>
    float Level(int who, WorkKind kind) => kind switch
    {
        WorkKind.Medic => Skill(who, StatsEnumerated.Medic),
        WorkKind.Engineer => Skill(who, StatsEnumerated.Engineering),
        WorkKind.Turrets => Skill(who, StatsEnumerated.Turrets),
        WorkKind.Guard => Math.Max(Skill(who, StatsEnumerated.MartialArts),
            (Skill(who, StatsEnumerated.MeleeAttack) + Skill(who, StatsEnumerated.MeleeDefence)) / 2),
        _ => stations.Where(s => s.Kind == kind && mayWork(s.Machine, crew[who])).Select(s => Skill(who, (StatsEnumerated)s.Machine.Data.Stat))
            .DefaultIfEmpty(0).Max(),
    };

    float Skill(int who, StatsEnumerated stat) => stat == StatsEnumerated.None ? 0 : crew[who].Stats?[stat] ?? 0;
}
