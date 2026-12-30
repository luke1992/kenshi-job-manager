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
    /// The stations of one kind that use one skill, and how many of the crew are given them as their main work.
    /// </summary>
    readonly record struct Post(WorkKind Kind, StatsEnumerated Stat, int Share);

    /// <summary>
    /// What a level at the benches counts for more than the same one elsewhere: a smith's skill serves at the stations that beat plates too.
    /// </summary>
    const float BenchesFirst = 0.5f;

    /// <summary>
    /// Gives everyone a main work so that together they are at the highest levels, each post up to its share of all the places; then a kind left
    /// with nobody gets the one who loses the fewest levels by it, among those their own kind can spare. The second work is the best of what is left.
    /// </summary>
    void ShareStations()
    {
        var posts = Posts();
        if (posts.Length == 0) return;

        var main = Improved(posts, HighestFirst(posts));
        Staff(posts, main);

        var kinds = posts.Select(p => p.Kind).Distinct().ToArray();
        for (int who = 0; who < crew.Count; who++)
        {
            if (main[who] is { } own) _priorities[who][(int)own.Kind] = 1;

            var second = kinds.Where(k => k != WorkKind.Turrets && k != main[who]?.Kind && MayWork(who, k)).OrderByDescending(k => Level(who, k)).ThenBy(k => k)
                .Select(k => (WorkKind?)k).FirstOrDefault();
            if (second is { } next) _priorities[who][(int)next] = main[who] is null ? (byte)1 : Second;
        }
    }

    /// <summary>
    /// The posts there are. A gunner stays at the turret, so only a crew that can spare one has any.
    /// </summary>
    Post[] Posts()
    {
        int total = stations.Sum(s => Places(s.Machine));

        return [.. stations.GroupBy(s => (s.Kind, Stat: (StatsEnumerated)s.Machine.Data.Stat)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Stat)
            .Select(g =>
            {
                int share = (crew.Count * g.Sum(s => Places(s.Machine)) + total - 1) / total;
                return new Post(g.Key.Kind, g.Key.Stat, g.Key.Kind == WorkKind.Turrets ? Math.Min(share, crew.Count / Few) : share);
            })
            .Where(p => p.Share > 0)];

        static int Places(Machine machine) => Math.Max(1, machine.Data.MaxOperators);
    }

    /// <summary>
    /// A post for each of the crew, the highest level first; null for one no post is left for.
    /// </summary>
    Post?[] HighestFirst(Post[] posts)
    {
        var main = new Post?[crew.Count];
        foreach (var (who, post, _) in Enumerable.Range(0, crew.Count).SelectMany(i => posts.Select(p => (Who: i, Post: p, Worth: Worth(i, p))))
            .Where(p => p.Worth is not null).OrderByDescending(p => p.Worth).ThenBy(p => p.Post.Kind).ThenBy(p => p.Post.Stat).ThenBy(p => p.Who))
            if (main[who] is null && main.Count(m => m == post) < post.Share) main[who] = post;

        return main;
    }

    /// <summary>
    /// The posts after every change that raises the crew's levels together: one moved to a post with a place left, or two that change places.
    /// </summary>
    Post?[] Improved(Post[] posts, Post?[] main)
    {
        const float least = 0.01f;
        for (bool better = true; better;)
        {
            better = false;
            for (int who = 0; who < crew.Count; who++)
            {
                foreach (var post in posts)
                {
                    if (main[who] is not { } own || post == own || main.Count(m => m == post) >= post.Share) continue;
                    if (Worth(who, post) is not { } there || there <= Worth(who, own) + least) continue;

                    main[who] = post;
                    better = true;
                }

                for (int other = who + 1; other < crew.Count; other++)
                {
                    if (main[who] is not { } mine || main[other] is not { } theirs || mine == theirs) continue;
                    if (Worth(who, theirs) + Worth(other, mine) is not { } swapped || swapped <= Worth(who, mine) + Worth(other, theirs) + least) continue;

                    (main[who], main[other]) = (theirs, mine);
                    better = true;
                }
            }
        }

        return main;
    }

    /// <summary>
    /// Gives each kind left with nobody the one who loses the fewest levels by it, the less skilled of two, from a kind with more than one.
    /// </summary>
    void Staff(Post[] posts, Post?[] main)
    {
        foreach (var kind in posts.Select(p => p.Kind).Distinct().ToArray())
        {
            if (main.Any(m => m?.Kind == kind)) continue;

            var best = Enumerable.Range(0, crew.Count).Where(i => main[i] is { } own && main.Count(m => m?.Kind == own.Kind) > 1)
                .SelectMany(i => posts.Where(p => p.Kind == kind && Worth(i, p) is not null).Select(p => (Who: i, Post: p, Worth: Worth(i, p)!.Value)))
                .OrderBy(p => Worth(p.Who, main[p.Who]!.Value) - p.Worth).ThenBy(p => p.Worth).ThenBy(p => p.Who).ToArray();
            if (best.Length > 0) main[best[0].Who] = best[0].Post;
        }
    }

    /// <summary>
    /// What the character is worth at the post: its level there; null where the limits leave it no station.
    /// </summary>
    float? Worth(int who, Post post)
    {
        if (!_worth.TryGetValue((who, post), out var worth))
        {
            bool craft = post.Kind == WorkKind.Crafting && post.Stat is not (StatsEnumerated.None or StatsEnumerated.Labouring or StatsEnumerated.Science);
            bool may = stations.Any(s => s.Kind == post.Kind && (StatsEnumerated)s.Machine.Data.Stat == post.Stat && mayWork(s.Machine, crew[who]));
            _worth[(who, post)] = worth = may ? Skill(who, post.Stat) + (craft ? BenchesFirst : 0) : null;
        }

        return worth;
    }

    readonly Dictionary<(int Who, Post Post), float?> _worth = [];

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
