using System.Numerics;
using System.Text;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Keeps what is set on the characters' jobs, makes the AI pass over those that are to wait, and finds work by priority for those whose own jobs leave them free. A job
/// passed over stays in its place in the list; the character takes the next one that can run. Changed in the serial phases only.
/// </summary>
sealed class JobSystem : IPausedCommandHandler, IChooserOwner, IGoalDesireFilter, IProductionHold, Meitou.Simulation.Items.IStorageFilter,
    ISnapshotSource, IModSaveData, IStateHashed, IWorkforce
{
    /// <summary>
    /// The version of the save data's layout.
    /// </summary>
    const int SaveVersion = 12;

    /// <summary>
    /// The layout before it, which held one job by priority without its role: still read.
    /// </summary>
    const int OneJobVersion = 6;

    /// <summary>
    /// The layout before the orders of sets: still read.
    /// </summary>
    const int NoSetsVersion = 7;

    /// <summary>
    /// The layout before it told who was on the way to put things away: still read.
    /// </summary>
    const int NoTripsVersion = 8;

    /// <summary>
    /// The layout before the chains: still read.
    /// </summary>
    const int NoChainsVersion = 9;

    /// <summary>
    /// The layout before the bases: still read.
    /// </summary>
    const int NoBasesVersion = 10;
    /// <summary>
    /// The layout before resources could be taken out of the lists: still read.
    /// </summary>
    const int NoRemovedVersion = 11;

    /// <summary>
    /// The bit that tells, beside the trip under way, that a character's work led it away from home.
    /// </summary>
    const int StrayedBit = 2;

    /// <summary>
    /// Ticks between two looks at stocks, distances and new buildings: one second of game time.
    /// </summary>
    const int LookEvery = 30;

    /// <summary>
    /// What is set, by the character's lasting id.
    /// </summary>
    readonly Dictionary<ulong, Worker> _workers = [];

    /// <summary>
    /// Room and distance of each kind of work, by the player faction's place in the world's roster.
    /// </summary>
    readonly SortedDictionary<int, JobRule[]> _kinds = [];

    /// <summary>
    /// The orders on machines.
    /// </summary>
    readonly MachineOrders _orders = new();

    /// <summary>
    /// The production lines of the crafting benches.
    /// </summary>
    readonly BenchLines _benches = new();

    /// <summary>
    /// The production of the Loadout Manager mod's loadouts.
    /// </summary>
    readonly SetOrders _sets = new();

    /// <summary>
    /// The lines for materials the benches lack.
    /// </summary>
    readonly Chains _chains = new();

    /// <summary>
    /// The storages as the last look found them.
    /// </summary>
    StockCheck? _stock;

    /// <summary>
    /// The resources that are not to be spent. The Stock Overview mod offers to mark them when it finds this property.
    /// </summary>
    public Stockpiles Stockpiles { get; } = new();

    /// <summary>
    /// The marks the last view was made with.
    /// </summary>
    IReadOnlySet<string>?[] _marks = [];

    /// <summary>
    /// The resources of the land the player took out of the lists.
    /// </summary>
    readonly RemovedNodes _removed = new();

    /// <summary>
    /// Their sites, another set when any changed.
    /// </summary>
    public IReadOnlySet<string> RemovedSites => _removed.Sites;

    /// <summary>
    /// Who fetches which goods.
    /// </summary>
    public HaulClaims Claims { get; } = new();

    /// <summary>
    /// Whether work is to be found for the character by its priorities: not while it is under way with a caravan. Any thread.
    /// </summary>
    public static bool Works(World world, CharacterCold cold, Worker worker) => worker.Prioritised && world.SystemOf<ICrews>()?.Travels(cold) != true;

    /// <summary>
    /// Whether the character has work by priority. A pure read.
    /// </summary>
    public bool WorksByPriority(CharacterCold cold) => _workers.TryGetValue(cold.LastingId.Value, out var worker) && worker.Prioritised;

    /// <summary>
    /// What is kept of a character; null for nothing. A pure read, any thread.
    /// </summary>
    internal Worker? WorkerOf(CharacterCold cold) => _workers.GetValueOrDefault(cold.LastingId.Value);

    /// <summary>
    /// The key of the base a character works in; "" for any place. A pure read, any thread.
    /// </summary>
    public string HomeOf(World world, CharacterCold cold) => WorkerOf(cold)?.Home ?? "";

    /// <summary>
    /// Who could work at the benches, as the last look found it.
    /// </summary>
    Crew? _crew;

    /// <summary>
    /// How many characters could work at a station by the priorities and limits set, as far as asked since the last look.
    /// </summary>
    readonly Dictionary<(string Site, WorkKind Kind), int> _able = [];

    /// <summary>
    /// Commands that came while no lasting id could be given (between a save made in pause and the next tick), applied at the next inputs.
    /// </summary>
    readonly List<SimCommand> _waiting = [];

    /// <summary>
    /// Whether the next inputs look again whatever the tick: after a load or a command.
    /// </summary>
    bool _look = true;

    /// <summary>
    /// The view last published; null when something changed since.
    /// </summary>
    WorkersView? _view;

    #region Commands

    /// <inheritdoc/>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (_waiting.Count > 0)
        {
            var waiting = _waiting.ToArray();
            _waiting.Clear();
            foreach (var command in waiting) Apply(world, command);
        }

        foreach (var command in commands)
        {
            TakeOver(world, command);
            if (command is AddJob { Site: { } worked } && world.Players.SeatOf(command) is { } seat && world.Buildings.Find(worked)?.Owner == seat.Faction.Index
                && _removed.PutBack(worked)) Relist(world);
            Apply(world, command);
        }

        // The game's own systems ran first: a job this batch took off a list is noticed now, also while the clock is stopped.
        bool now = GivenOrders.Any(commands);
        if (now) _materials = null;
        if (now || _look) Look(world);
        FindWork(world, everyone: now);
        SeeOff(world);
    }

    /// <summary>
    /// A job the player gives that the character does by priority already: the game refused it as listed, so it becomes the player's.
    /// </summary>
    static void TakeOver(World world, SimCommand command)
    {
        var (ordered, site, characters) = command switch
        {
            AddJob add => (add.Type, add.Site, add.Characters),
            AddOrderJob add => (add.Ordered, null, add.Characters),
            _ => default((Meitou.Data.Gameplay.Ai.TaskType, string?, IReadOnlyList<CharacterId>?)),
        };
        if (characters is null || PermaJobs.JobOf(ordered) is not { } type) return;

        foreach (var id in world.Ordered(command, characters))
        {
            if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;
            int at = cold.Jobs.FindIndex(j => ReservedJob.RoleOf(j) is not null && j.Type == type && (site is null || j.Site == site));
            if (at < 0) continue;

            // The job that finishes it comes with it, as when the game adds the two.
            bool work = ReservedJob.RoleOf(cold.Jobs[at]) == HeldRole.Work;
            ReservedJob.Unmark(cold, at);
            if (work && ReservedJob.IndexIn(cold, HeldRole.Companion) is >= 0 and var companion) ReservedJob.Unmark(cold, companion);
        }
    }

    /// <inheritdoc/>
    public void SlowWorld(World world)
    {
        if (world.Tick % LookEvery == 0) _look = true;
    }

    /// <summary>
    /// Carries out one of the mod's commands; any other is left alone.
    /// </summary>
    void Apply(World world, SimCommand command)
    {
        if (command is SetLine line)
        {
            if (line.Change is LineChange.Mode or LineChange.Step && (_sets.Owns(line.Line) || _chains.Owns(line.Line))) return;

            ulong only = 0;
            if (line.Change == LineChange.Worker && !line.Worker.IsNone)
            {
                if (!Seats.May(world, line, line.Worker)) return;
                if (!GiveIds(world, line.Worker, []))
                {
                    _waiting.Add(line);
                    return;
                }

                only = LastingIdOf(world, line.Worker);
            }

            if (line.Line == Guid.Empty) _orders.Change(world, line, only);
            else _benches.Change(world, line, only);
            return;
        }

        if (command is EditSet edit)
        {
            if (RosterPlace(world, world.Players.SeatOf(edit)?.Faction) is >= 0 and var at) _sets.Change(world, _benches, at, edit);
            _look = true;
            return;
        }

        if (command is SetChains chains)
        {
            if (RosterPlace(world, world.Players.SeatOf(chains)?.Faction) is >= 0 and var chained) _chains.Switch(world, _benches, chained, chains.Base, chains.On);
            _look = true;
            return;
        }

        if (command is Free free)
        {
            if (Seats.May(world, free, free.Character)) SetFree(world, free.Character);
            return;
        }

        if (command is SetRemoved removed)
        {
            if (_removed.Change(world, removed)) Relist(world);
            return;
        }

        if (command is SetHome home)
        {
            SetHome(world, home);
            return;
        }

        if (command is PasteLines paste)
        {
            // One of another faction, or no longer there, is nobody's to choose: the line is left out by the bench.
            var workers = paste.Lines.Select(l => l.Worker).Where(w => Seats.May(world, paste, w)).Distinct().ToList();
            if (workers.TrueForAll(w => GiveIds(world, w, []))) _benches.Paste(world, paste, w => workers.Contains(w) ? LastingIdOf(world, w) : 0);
            else _waiting.Add(paste);
            return;
        }

        if (command is SetUpAll all)
        {
            if (!SetUp(world, all)) _waiting.Add(all);
            return;
        }

        if (command is SetKind of && Enum.IsDefined(of.Kind) 
            && (of.Setting is JobSetting.WhileRoom or JobSetting.Reach || of is { Kind: WorkKind.Hauling or WorkKind.Medic, Setting: JobSetting.Paused }))
        {
            if (RosterPlace(world, world.Players.SeatOf(of)?.Faction) is >= 0 and var place)
                KindsOf(place)[(int)of.Kind] = KindsOf(place)[(int)of.Kind].With(of.Setting, of.Value);
            return;
        }

        CharacterId character;
        if (command is SetJobs set && Enum.IsDefined(set.Setting)) character = set.Character;
        else if (command is SetPriority to && Enum.IsDefined(to.Kind)) character = to.Character;
        else return;

        if (!Seats.May(world, command, character)) return;
        if (!world.Characters.TryResolveNext(character, out int slot) || world.Characters.Cold(slot) is not { } cold) return;

        if (!GiveIds(world, character, cold.Jobs))
        {
            _waiting.Add(command);
            return;
        }

        if (!_workers.TryGetValue(cold.LastingId.Value, out var worker)) _workers[cold.LastingId.Value] = worker = new();
        if (command is SetJobs jobs) Change(world, cold, worker, jobs);
        else if (command is SetPriority priority) Change(cold, worker, priority);
        _look = true;
    }

    /// <summary>
    /// Has the bases and the work looked at again at once.
    /// </summary>
    void Relist(World world)
    {
        Bases.Look(world);
        _view = null;
        _look = true;
    }

    /// <summary>
    /// Gives a character, or its squad but for those with a base of their own, another base.
    /// </summary>
    void SetHome(World world, SetHome command)
    {
        if (!Seats.May(world, command, command.Character) || !world.Characters.TryResolveNext(command.Character, out int slot)) return;
        if (world.Characters.Cold(slot) is not { } cold || world.Players.OfCharacter(cold) is not { } faction) return;
        if (command.Home is { Length: > 0 } key && Bases.Of(world).Find(faction.Index, key) is null) return;

        var squad = new List<Worker>();
        for (int s = 0; s < world.Characters.HighWater; s++)
        {
            if (!world.Characters.Next[s].Alive || world.Characters.Cold(s) is not { DiedTick: < 0 } other || other.SquadId != cold.SquadId
                || !ReferenceEquals(world.Players.OfCharacter(other), faction) || Meitou.Simulation.Factions.SquadRegistry.IsAnimal(other)) continue;
            if (EntryOf(world, s) is not { } worker)
            {
                _waiting.Add(command);
                return;
            }

            if (command.Squad ? !worker.OwnHome : s != slot) squad.Add(worker);
        }

        if (command.Squad)
            foreach (var worker in squad) Homes.Move(worker, command.Home, own: false);
        else if (EntryOf(world, slot) is { } one) Homes.Move(one, command.Home ?? Homes.HomeOf(squad), own: command.Home is not null);
        _look = true;
    }

    /// <summary>
    /// What is kept of the character in a slot, a new entry when there is none; null when it can be given no lasting id now.
    /// </summary>
    Worker? EntryOf(World world, int slot)
    {
        if (!GiveIds(world, world.Characters.IdOf(slot), [])) return null;

        ulong id = world.Characters.Cold(slot)!.LastingId.Value;
        return _workers.TryGetValue(id, out var worker) ? worker : _workers[id] = new();
    }

    /// <summary>
    /// Ends all a stuck character is on, its orders too, so that it chooses anew; one that does not get on takes a step back first.
    /// </summary>
    void SetFree(World world, CharacterId character)
    {
        if (!world.Characters.TryResolveNext(character, out int slot) || world.Characters.Cold(slot) is not { DiedTick: < 0 } cold) return;

        var crew = world.SystemOf<CrewSystem>();
        if (crew?.StuckOf(character) == StuckOn.Way) StuckWatch.StepBack(world, slot);
        crew?.Watch.Forget(character);

        Meitou.Simulation.Player.PlayerOrders.Stop(world, slot, cold);
        Fallback.Drop(world, slot, cold);
        if (_workers.TryGetValue(cold.LastingId.Value, out var worker))
        {
            (worker.Trip, worker.HomeWalk, worker.SentFor, worker.Leg, worker.SettledUntil) = (null, null, null, null, 0);
            worker.Stops.Clear();
            // One that stands too far from its work goes home.
            worker.Strayed |= WayHome.Nearest(world, cold, world.Characters.Next[slot].Position) is { Far: > WayHome.Away };
        }

        DecisionSystem.Request(cold);
        _look = true;
    }

    static void Change(World world, CharacterCold cold, Worker worker, SetJobs command)
    {
        var named = command.Jobs.ToHashSet();
        foreach (var job in cold.Jobs)
        {
            if (!named.Contains(JobRef.Of(job))) continue;
            if (command.Setting == JobSetting.StopAt && !JobRule.HasStock(job.Type)) continue;

            var name = Saved(world, job);
            worker[name] = worker[name].With(command.Setting, command.Value);
        }

        DecisionSystem.Request(cold);
    }

    /// <summary>
    /// Empties the job lists of the giver's faction and sets everyone's priorities by skill; false when no lasting ids can be given now.
    /// </summary>
    bool SetUp(World world, SetUpAll command)
    {
        if (world.Players.SeatOf(command)?.Faction is not { } faction) return true;

        var slots = new List<int>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (!world.Characters.Next[slot].Alive || world.Characters.Cold(slot) is not { DiedTick: < 0 } cold) continue;
            if (faction.Includes(cold) && !Meitou.Simulation.Factions.SquadRegistry.IsAnimal(cold)) slots.Add(slot);
        }

        if (!slots.TrueForAll(slot => GiveIds(world, world.Characters.IdOf(slot), []))) return false;

        var stations = world.Machines.All.Where(m => WorkKinds.IsTrade(m.Data) && world.Buildings.Find(m.Site) is { Complete: true } site && site.Owner == faction.Index
                && !Bases.IsRemoved(world, m.Site))
            .SelectMany(m => WorkKinds.Stations.Where(k => WorkKinds.JobsAt(m.Data, k).Length > 0).Select(k => (k, m))).ToArray();

        // Each base's people are shared out among its own stations.
        foreach (var at in slots.GroupBy(slot => HomeOf(world, world.Characters.Cold(slot)!)).ToArray())
            SetUp(world, [.. at], [.. stations.Where(s => at.Key.Length == 0 || Bases.KeyOf(world, s.m.Site) is var place && (place.Length == 0 || place == at.Key))]);

        _look = true;
        return true;
    }

    void SetUp(World world, int[] slots, (WorkKind, Machine)[] stations)
    {
        CharacterCold[] crew = [.. slots.Select(slot => world.Characters.Cold(slot)!)];
        byte[][] priorities = new Setup(crew, stations, MayWork).Priorities();
        for (int i = 0; i < crew.Length; i++)
        {
            for (int k = crew[i].Jobs.Count - 1; k >= 0; k--)
                if (ReservedJob.RoleOf(crew[i].Jobs[k]) is null) ProductionSystem.RemoveJob(world, slots[i], k);

            if (!_workers.TryGetValue(crew[i].LastingId.Value, out var worker)) _workers[crew[i].LastingId.Value] = worker = new();
            worker.Rules.Clear();
            worker.SettledUntil = 0;
            priorities[i].CopyTo(worker.Priorities, 0);
            Meitou.Simulation.Player.Orders.SetJobs(crew[i], true);
        }
    }

    /// <summary>
    /// Whether the limits set leave the character something to work at the machine.
    /// </summary>
    bool MayWork(Machine machine, CharacterCold cold) => machine.Craft is null ? _orders.Fits(machine, cold) : _benches.MayWork(machine, cold);

    static void Change(CharacterCold cold, Worker worker, SetPriority command)
    {
        worker.Priorities[(int)command.Kind] = (byte)Math.Clamp(command.Priority, 0, SetPriority.Last);
        worker.SettledUntil = 0;

        // As giving a job does: with the jobs switch off nothing would be worked.
        if (command.Priority > 0) Meitou.Simulation.Player.Orders.SetJobs(cold, true);
    }

    /// <summary>
    /// The settings of each kind of work of a player faction.
    /// </summary>
    JobRule[] KindsOf(int place) => _kinds.TryGetValue(place, out var kinds) ? kinds : _kinds[place] = new JobRule[WorkKinds.Count];

    /// <summary>
    /// The settings of a kind of work for the character's faction. A pure read, any thread.
    /// </summary>
    public JobRule RuleOf(World world, CharacterCold cold, WorkKind kind) =>
        _kinds.TryGetValue(Math.Max(0, RosterPlace(world, world.Players.OfCharacter(cold))), out var kinds) ? kinds[(int)kind] : default;

    /// <summary>
    /// A player faction's place in the roster; -1 for none.
    /// </summary>
    static int RosterPlace(World world, Meitou.Simulation.Player.PlayerFaction? faction)
    {
        for (int i = 0; faction is not null && i < world.Players.Factions.Count; i++)
            if (ReferenceEquals(world.Players.Factions[i], faction)) return i;

        return -1;
    }

    /// <summary>
    /// Gives the character and those its jobs follow their lasting ids; false when the game gives none now (a save is being made).
    /// </summary>
    static bool GiveIds(World world, CharacterId character, IEnumerable<PermaJob> jobs)
    {
        try
        {
            GiveId(world, character);
            foreach (var job in jobs) GiveId(world, job.Character);

            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gives <paramref name="character"/> a lasting id unless it has one, which needs no asking.
    /// </summary>
    static void GiveId(World world, CharacterId character)
    {
        if (!character.IsNone && LastingIdOf(world, character) == 0) world.LastingIds.GetOrGive(character);
    }

    #endregion

    #region The AI's choice

    /// <inheritdoc/>
    public void Register(ChooserRegistry chooser) => chooser.DesireFilter(this);

    /// <inheritdoc/>
    public float Desire(World world, in GoalDesireAsk ask)
    {
        if (ask.Kind != GoalDesireKind.Job) return ask.Desire;
        if (!world.Characters.TryResolveNext(ask.Character, out int slot) || world.Characters.Cold(slot) is not { } cold) return ask.Desire;
        if (ask.Job < 0 || ask.Job >= cold.Jobs.Count) return ask.Desire;
        var role = ReservedJob.RoleOf(cold.Jobs[ask.Job]);
        if (role == HeldRole.Watch || role is null && Fallback.BringsBody(cold, ReservedJob.IndexIn(cold))) return 0;
        if (cold.Jobs[ask.Job] is { Type: Meitou.Data.Gameplay.Ai.TaskType.OperateMachinery, Site: { } site } && !Fits(world, site, cold)) return 0;
        if (!_workers.TryGetValue(cold.LastingId.Value, out var worker)) return ask.Desire;
        if (worker.Resting && !BedRest.Allows(WorkKinds.Of(world, cold.Jobs[ask.Job]))) return 0;
        if (worker.Blocked.Count == 0) return ask.Desire;

        return worker.Blocked.ContainsKey(Saved(world, cold.Jobs[ask.Job])) ? 0 : ask.Desire;
    }

    /// <inheritdoc/>
    public bool Holds(World world, in ProductionHoldAsk ask) => _orders.Holds(ask.Site, ask.Item) || Stockpiles.Stops(world, ask.Site, ask.Item);

    /// <inheritdoc/>
    public bool Allows(World world, CharacterId who, string storage, Meitou.Simulation.Items.StorageUse use, string? record) =>
        Stockpiles.Allows(world, who, storage, use, record) && (record is null || InReach(world, who, storage));

    /// <summary>
    /// Whether a storage is where the character's work by priority may take things from and to: in its base. What else it does goes as the game has it.
    /// </summary>
    bool InReach(World world, CharacterId who, string storage)
    {
        if (!world.Characters.TryResolveNext(who, out int slot) || world.Characters.Cold(slot) is not { } cold || WorkerOf(cold) is not { Home.Length: > 0 } worker) return true;

        bool byPriority = Fallback.Asked is { } asked && cold.Jobs.Contains(asked)
            || cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job >= 0 && run.Job < cold.Jobs.Count && ReservedJob.RoleOf(cold.Jobs[run.Job]) is not null;

        return !byPriority || Homes.Includes(world, worker, storage);
    }

    /// <summary>
    /// Whether the character may work what the machine at <paramref name="site"/> makes now. Any thread.
    /// </summary>
    public bool Fits(World world, string site, CharacterCold cold) =>
        world.Machines.Find(site) is not { } machine || (machine.Craft is null ? _orders.Fits(machine, cold) : _benches.Fits(machine, cold));

    /// <summary>
    /// A bench finished a piece: which line is next is looked at before it goes on.
    /// </summary>
    public void Finished() => _look = true;

    /// <summary>
    /// Counts what a machine just made; an order done with it stops the machine at the next inputs.
    /// </summary>
    public void Made(string site, string item, int count) => _look |= _orders.Made(site, item, count);

    #endregion

    #region The regular look

    /// <summary>
    /// Brings every character's list and passed over jobs up to date. A character out of the world keeps what it has.
    /// </summary>
    void Look(World world)
    {
        _look = false;
        _view = null;
        _stock = null;
        _able.Clear();
        StockpileGuard.Know(world);
        Homes.Settle(world, slot => EntryOf(world, slot));
        var stock = new StockCheck(world, Stockpiles);
        _orders.Look(world, stock, _chains.Least);
        _crew = new(world, (cold, k) => _workers.TryGetValue(cold.LastingId.Value, out var w) && w.Blocked.ContainsKey(Saved(world, cold.Jobs[k])));
        _sets.Look(world, _benches, (faction, machine, now) => BestAt(world, faction, machine, now));
        _benches.Look(world, stock, _crew);
        if (world.SystemOf<ProductionSystem>() is { } production) _chains.Look(world, _benches, stock, Stockpiles, faction => SetOrders.Offers(world, production, faction));
        if (_workers.Count == 0) return;

        _stock = stock;
        foreach (var (character, worker) in _workers.OrderBy(w => w.Key).ToArray())
        {
            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;

            Remember(cold, worker);
            Tidy(world, cold, worker);
            worker.Blocked = BlockedNow(world, slot, cold, worker, stock);
            if (worker.Empty) _workers.Remove(character);
        }
    }

    /// <summary>
    /// Looks for work by priority for the characters whose turn it is, a part of them each tick, or for <paramref name="everyone"/>.
    /// </summary>
    void FindWork(World world, bool everyone)
    {
        if (_stock is null) return;

        Fallback? fallback = null;
        if (everyone || world.Tick % LookEvery == 0) Claims.Plan.Look(world, Haulers(world), machine => IsHeld(world, machine), Stockpiles);
        var lost = Claims.Look(world, _workers);
        foreach (var (character, worker) in _workers.OrderBy(w => w.Key))
        {
            if (!everyone && !lost.Contains(character) && (world.Tick + (long)(character % LookEvery)) % LookEvery != 0) continue;

            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;

            // Counted again after each change, so two characters looking in the same tick do not take the same place.
            fallback = new(world, _stock, Sent(world), Claims, WouldFit, (machine, kind) => AbleAt(world, machine, kind));
            var before = worker.Doing;
            var kinds = KindsOf(Math.Max(0, RosterPlace(world, world.Players.OfCharacter(cold))));
            worker.Resting = Works(world, cold, worker) && !kinds[(int)WorkKind.Medic].Paused && BedRest.Wanted(world, slot, cold, worker);
            fallback.Look(slot, cold, worker, kinds);
            if (worker.Resting) BedRest.Send(world, slot, cold);
            worker.Doing = ReservedJob.IndexIn(cold) is >= 0 and var at ? Saved(world, cold.Jobs[at]) : null;
            worker.Held = [.. cold.Jobs.Select(j => (Job: j, Role: ReservedJob.RoleOf(j))).Where(h => h.Role is not null)
                .Select(h => new HeldJob((int)h.Job.Type, h.Job.Site ?? "", h.Role!.Value))];
            if (worker.Doing == before) continue;

            if (worker.Doing is { } doing && (Meitou.Data.Gameplay.Ai.TaskType)doing.Type == Meitou.Data.Gameplay.Ai.TaskType.OperateStorage)
                Claims.Send(world, character, cold, worker, doing.Site);

            // Whom a bench can count on changed, and so may its line.
            _view = null;
            _look = true;
        }
    }

    /// <summary>
    /// Those who work by priority and are in the world.
    /// </summary>
    CharacterCold[] Haulers(World world) =>
        [.. _workers.Where(w => w.Value is { Prioritised: true, Resting: false }).OrderBy(w => w.Key).Select(w => world.LastingIds.Find(new(w.Key)))
            .Select(id => !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null).OfType<CharacterCold>()
            .Where(c => world.SystemOf<ICrews>()?.Travels(c) != true)];

    /// <summary>
    /// Whether the machine is to make no more of its item now.
    /// </summary>
    bool IsHeld(World world, Machine machine) =>
        machine.Output is { Recipe.Item: var item } && (_orders.Holds(machine.Site, item) || Stockpiles.Stops(world, machine.Site, item));

    /// <summary>
    /// Sends those who work by priority home when their work led them away, or to put away what they carry and do not need, and goes on with the trips
    /// under way.
    /// </summary>
    void SeeOff(World world)
    {
        PutAway? putAway = null;
        foreach (var (character, worker) in _workers.OrderBy(w => w.Key))
        {
            bool turn = worker.Prioritised && (world.Tick + (long)(character % LookEvery)) % LookEvery == 0;
            if (worker.Trip is null && !worker.TripLoaded && !turn) continue;

            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;

            // One that leaves with a caravan goes nowhere else.
            if (worker.Prioritised && !Works(world, cold, worker))
            {
                (worker.Trip, worker.TripLoaded) = (null, false);
                continue;
            }

            if (worker.TripLoaded)
            {
                worker.TripLoaded = false;
                if (worker.Prioritised) Treatment.StopWalk(world, slot, cold, order: null);
            }

            var hauling = KindsOf(Math.Max(0, RosterPlace(world, world.Players.OfCharacter(cold))))[(int)WorkKind.Hauling];
            if (turn) new WayHome(world).Look(slot, cold, worker);
            putAway ??= new(world);
            if (worker.Trip is not null) putAway.Step(slot, cold, worker, hauling.Reach);
            else if (!hauling.Paused) putAway.Start(slot, cold, worker, hauling.Reach);
        }
    }

    /// <summary>
    /// How each kind of work the character has a priority on stands for it now, first to last; empty for one without priorities. Serial phases only.
    /// </summary>
    public IReadOnlyList<WorkView> Explain(World world, int slot, CharacterCold cold)
    {
        if (_stock is null || !_workers.TryGetValue(cold.LastingId.Value, out var worker) || !worker.Prioritised || DecisionSystem.Down(cold)) return [];

        return new Fallback(world, _stock, Sent(world), Claims, WouldFit, (machine, kind) => AbleAt(world, machine, kind))
            .Explain(slot, cold, worker, KindsOf(Math.Max(0, RosterPlace(world, world.Players.OfCharacter(cold)))),
                machine => IsHeld(world, machine));
    }

    /// <summary>
    /// Whether a bench of the player faction at <paramref name="place"/> in the roster can make an item in the base of a key, "" for all.
    /// </summary>
    public bool CanMakeAt(World world, int place, string at, string item) => OffersFor(world, place, at, item).Any();

    /// <summary>
    /// Adds a line for <paramref name="count"/> of an item to the bench with the shortest queue that can make it in the base of a key, "" for all; false
    /// when none can.
    /// </summary>
    public bool RequestAt(World world, int place, string at, string item, int count)
    {
        var id = new Guid(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"request/{place}/{item}/{count}/{world.Tick}"))));
        _look = true;

        return OffersFor(world, place, at, item).Any(o => _benches.Add(world, o.Machine, o.Option.Key, id, MakeMode.Amount, Math.Clamp(count, 1, JobRule.MaxStock), CraftBillSettings.AnyStockGrade, false));
    }

    static IEnumerable<SetOrders.Offer> OffersFor(World world, int place, string at, string item) =>
        world.SystemOf<ProductionSystem>() is { } production && place >= 0 && place < world.Players.Factions.Count
            ? SetOrders.Offers(world, production, world.Players.Factions[place])[item].Where(o => at.Length == 0 || Bases.KeyOf(world, o.Machine.Site) == at).OrderByDescending(o => o.Option.Level).ThenBy(o => o.Machine.Craft!.Queue.Count)
                .ThenBy(o => o.Machine.Site, StringComparer.Ordinal) : [];

    /// <summary>
    /// How many characters could work at the machine as things are set: those with a priority on its kind of work whom its limits let.
    /// </summary>
    int AbleAt(World world, Machine machine, WorkKind kind)
    {
        if (_able.TryGetValue((machine.Site, kind), out int known)) return known;

        int able = 0, owner = world.Buildings.Find(machine.Site)?.Owner ?? -1;
        foreach (var (character, worker) in _workers)
        {
            if (worker.Priorities[(int)kind] == 0 || !Homes.Includes(world, worker, machine.Site)) continue;

            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { DiedTick: < 0 } cold) continue;
            if (Fallback.Owns(world, cold, owner) && MayWork(machine, cold)) able++;
        }

        return _able[(machine.Site, kind)] = able;
    }

    /// <summary>
    /// The character of a player faction with the highest level in a machine's skill, by its lasting id, <paramref name="now"/> among equals; 0 for
    /// none. Those who work there, by a priority on its kind of work or a job on it, come before those who would never go.
    /// </summary>
    ulong BestAt(World world, int faction, Machine machine, ulong now)
    {
        var kind = WorkKinds.KindOf(machine.Data);
        (bool Comes, int Level, bool Now, ulong Id) best = default;
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
        {
            if (world.Characters.Cold(slot) is not { DiedTick: < 0, Stats: not null } cold || world.Players.OfCharacter(cold)?.Index != faction
                || Meitou.Simulation.Factions.SquadRegistry.IsAnimal(cold) || !GiveIds(world, world.Characters.IdOf(slot), [])) continue;
            if (!Homes.Includes(world, WorkerOf(cold), machine.Site)) continue;

            ulong id = cold.LastingId.Value;
            bool comes = cold.Jobs.Exists(j => j.Site == machine.Site) || _workers.TryGetValue(id, out var worker) && worker.Priorities[(int)kind] > 0;
            var one = (comes, WorkerLimits.LevelOf(cold, machine.Data.Stat), id == now, id);
            if (best.Id == 0 || (one.comes, one.Item2, one.Item3).CompareTo((best.Comes, best.Level, best.Now)) > 0) best = one;
        }

        return best.Id;
    }

    /// <summary>
    /// Whether sending the character to the machine makes sense by the limits on its lines.
    /// </summary>
    bool WouldFit(Machine machine, CharacterCold cold) =>
        machine.Craft is null ? _orders.Fits(machine, cold) : _benches.WouldFit(machine, cold, _crew!);

    /// <summary>
    /// How many characters the priorities sent to each building.
    /// </summary>
    Dictionary<string, int> Sent(World world)
    {
        var sent = new Dictionary<string, int>();
        foreach (var worker in _workers.Values)
            if (worker.Doing is { Site.Length: > 0 } job) sent[job.Site] = sent.GetValueOrDefault(job.Site) + 1;

        return sent;
    }

    /// <summary>
    /// After a load: the jobs the priorities had given came back as the list's own, and get their marks again.
    /// </summary>
    static void Remember(CharacterCold cold, Worker worker)
    {
        if (!worker.Loaded) return;

        worker.Loaded = false;
        foreach (var held in worker.Held)
        {
            int at = cold.Jobs.FindLastIndex(j => (int)j.Type == held.Type && (j.Site ?? "") == held.Site && ReservedJob.RoleOf(j) is null);
            if (at >= 0) cold.Jobs[at] = ReservedJob.Mark(cold.Jobs[at], held.Role);
        }

        if (ReservedJob.IndexIn(cold) < 0) worker.Doing = null;
    }

    /// <summary>
    /// Forgets what was set on jobs taken off the list, so the same job given again starts afresh.
    /// </summary>
    static void Tidy(World world, CharacterCold cold, Worker worker)
    {
        // After a load a follow job may not have found its character yet: nothing of this list is forgotten until it has.
        if (cold.Jobs.Any(j => PermaJobs.Follows(j.Type) && (j.Character.IsNone || LastingIdOf(world, j.Character) == 0))) return;

        var listed = cold.Jobs.Where(j => ReservedJob.RoleOf(j) is null).Select(j => Saved(world, j)).ToHashSet();
        foreach (var job in worker.Rules.Keys.ToArray())
            if (!listed.Contains(job)) worker.Rules.Remove(job);
    }

    /// <summary>
    /// What the stock settings of <paramref name="rule"/> say of a job with these goods; nothing for a job without goods.
    /// </summary>
    internal static JobBlock StockBlock(JobRule rule, (int Stock, bool Room)? goods) =>
        rule.StopAt > 0 && goods?.Stock >= rule.StopAt ? JobBlock.Enough
            : rule.WhileRoom && goods?.Room == false ? JobBlock.NoRoom
            : JobBlock.None;

    static Dictionary<SavedJob, JobBlock> BlockedNow(World world, int slot, CharacterCold cold, Worker worker, StockCheck stock)
    {
        var blocked = new Dictionary<SavedJob, JobBlock>();
        worker.Stock.Clear();
        for (int i = 0; i < cold.Jobs.Count; i++)
        {
            var name = Saved(world, cold.Jobs[i]);
            var rule = worker[name];
            if (!rule.Limits) continue;

            var goods = rule.StopAt > 0 || rule.WhileRoom ? stock.Of(cold.Jobs[i]) : null;
            if (rule.StopAt > 0 && goods is { } counted) worker.Stock[name] = counted.Stock;

            var block = rule.Paused ? JobBlock.Paused
                : StockBlock(rule, goods) is not JobBlock.None and var full ? full
                : rule.Reach > 0 && !Runs(cold, i) && Beyond(world, slot, cold.Jobs[i], rule.Reach) ? JobBlock.TooFar
                : JobBlock.None;
            if (block != JobBlock.None) blocked[name] = block;
        }

        return blocked;
    }

    /// <summary>
    /// Whether the character is on job <paramref name="index"/>: the distance counts when it is picked, so a haul from afar is not dropped halfway.
    /// </summary>
    static bool Runs(CharacterCold cold, int index) => cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job == index;

    /// <summary>
    /// Whether the job's building or character is farther than <paramref name="reach"/>; false for a job on neither.
    /// </summary>
    static bool Beyond(World world, int slot, PermaJob job, int reach)
    {
        Vector3 target;
        if (job.Site is { } id && world.Buildings.Find(id) is { } site) target = site.Position;
        else if (!job.Character.IsNone && world.Characters.TryResolveNext(job.Character, out int other)) target = world.Characters.Next[other].Position;
        else return false;

        return Vector3.DistanceSquared(target, world.Characters.Next[slot].Position) > (float)reach * reach;
    }

    /// <summary>
    /// The lasting id a character has; 0 for none.
    /// </summary>
    static ulong LastingIdOf(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot)?.LastingId.Value ?? 0 : 0;

    /// <summary>
    /// The name <paramref name="job"/> is kept under.
    /// </summary>
    static SavedJob Saved(World world, PermaJob job) => new((int)job.Type, job.Site ?? "", LastingIdOf(world, job.Character));

    #endregion

    #region View

    /// <inheritdoc/>
    public object? Publish(World world)
    {
        var marks = Stockpiles.All(world);
        if (!marks.SequenceEqual(_marks)) (_marks, _view) = (marks, null);

        return Nothing(world) ? null : _view ??= View(world);
    }

    /// <summary>
    /// Whether there is nothing for the windows to show.
    /// </summary>
    bool Nothing(World world) => _workers.Count == 0 && _kinds.Count == 0 && _orders.Empty && _benches.Empty && _sets.View is null && !Stations(world).Any();

    /// <summary>
    /// The players' machines that make something.
    /// </summary>
    static IEnumerable<StationView> Stations(World world) =>
        world.Machines.All.Where(m => (m.Craft is not null || m.Output is not null)
            && world.Buildings.Find(m.Site) is { Complete: true } site && world.Players.IsHuman(site.Owner))
            .Select(m => new StationView(m.Site, Math.Max(0, m.Data.Stat), WorkKinds.KindOf(m.Data)));

    /// <summary>
    /// What the benches have to work with and when it was counted: anew after an order, otherwise every <see cref="MaterialsEvery"/> ticks.
    /// </summary>
    MaterialsView[]? _materials;
    long _materialsAt;

    const int MaterialsEvery = 90;

    MaterialsView[] MaterialsNow(World world)
    {
        if (_materials is null || world.Tick - _materialsAt is < 0 or >= MaterialsEvery) (_materials, _materialsAt) = (Materials(world), world.Tick);

        return _materials;
    }

    /// <summary>
    /// What the players' benches can use of the materials of their recipes, counted as for a line that misses some.
    /// </summary>
    MaterialsView[] Materials(World world)
    {
        if (world.SystemOf<ProductionSystem>() is not { } production) return [];

        var stock = _stock ?? new StockCheck(world, Stockpiles);
        var benches = new List<MaterialsView>();
        foreach (var machine in world.Machines.All)
        {
            if (machine.Craft is null || world.Buildings.Find(machine.Site) is not { Complete: true } site || !world.Players.IsHuman(site.Owner)) continue;

            var has = stock.Materials(machine);
            var items = production.CraftOptions(world, machine.Site).SelectMany(o => o.IngredientRecords).Distinct();
            benches.Add(new(machine.Site, items.Select(i => (Item: i, Has: has(i))).Where(i => i.Has > 0).ToDictionary(i => i.Item, i => i.Has)));
        }

        return [.. benches];
    }

    /// <summary>
    /// The levels, as the limits count them, of the players' characters in the skills <paramref name="stations"/> use and those of
    /// <see cref="WorkKinds.OwnSkills"/>.
    /// </summary>
    static LevelsView[] Levels(World world, StationView[] stations)
    {
        var crew = new List<(CharacterId Id, CharacterCold Cold)>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (world.Characters.Cold(slot) is { DiedTick: < 0, Stats: not null } cold && world.Players.OfCharacter(cold) is not null
                && !Meitou.Simulation.Factions.SquadRegistry.IsAnimal(cold)) crew.Add((world.Characters.IdOf(slot), cold));

        return [.. stations.Select(s => s.Stat).Where(stat => stat > 0).Concat(WorkKinds.OwnSkills.Select(own => (int)own.Skill)).Distinct().Order()
            .Select(stat => new LevelsView(stat, crew.ToDictionary(c => c.Id, c => WorkerLimits.LevelOf(c.Cold, stat))))];
    }


    WorkersView View(World world)
    {
        var workers = new List<WorkerView>();
        foreach (var (character, worker) in _workers.OrderBy(w => w.Key))
        {
            var id = world.LastingIds.Find(new(character));
            if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) continue;

            var jobs = new List<JobView>();
            foreach (var job in cold.Jobs)
            {
                var name = Saved(world, job);
                if (worker.Rules.TryGetValue(name, out var rule))
                    jobs.Add(new(JobRef.Of(job), rule, worker.Blocked.GetValueOrDefault(name), worker.Stock.GetValueOrDefault(name, -1)));
            }

            JobRef? doing = ReservedJob.IndexIn(cold) is >= 0 and var at ? JobRef.Of(cold.Jobs[at]) : null;
            workers.Add(new(id, [.. worker.Priorities], jobs, doing, worker.Home, worker.OwnHome));
        }

        var kinds = _kinds.Where(k => k.Key < world.Players.Factions.Count)
            .Select(k => new KindsView(world.Players.Factions[k.Key].Index, [.. k.Value])).ToArray();

        StationView[] stations = [.. Stations(world)];

        return new(workers, kinds, _orders.View(world), _benches.View(world), stations, Levels(world, stations), MaterialsNow(world), _sets.View, Stockpiles.View(world), _chains.View(), _chains.Chaining(world)) { Nodes = _removed.View(world) };
    }

    #endregion

    #region Save and hash

    /// <inheritdoc/>
    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(SaveVersion);
        writer.Write(_workers.Count);
        foreach (var (character, worker) in _workers.OrderBy(w => w.Key))
        {
            writer.Write(character);
            writer.Write((byte)WorkKinds.Count);
            writer.Write(worker.Priorities);
            writer.Write(worker.Rules.Count);
            foreach (var (job, rule) in worker.Rules.OrderBy(r => r.Key))
            {
                writer.Write(job.Type);
                writer.Write(job.Site);
                writer.Write(job.Target);
                rule.Write(writer);
            }

            writer.Write((byte)worker.Held.Count);
            foreach (var held in worker.Held)
            {
                writer.Write(held.Type);
                writer.Write(held.Site);
                writer.Write((byte)held.Role);
            }

            // One byte that was a yes or no: the walk home counts as a trip, for both are begun again after a load.
            writer.Write((byte)((worker.Trip is not null || worker.HomeWalk is not null ? 1 : 0) | (worker.Strayed ? StrayedBit : 0)));
            Wire.Write(writer, worker.Home);
            writer.Write(worker.OwnHome);
        }

        writer.Write(_kinds.Count);
        foreach (var (place, kinds) in _kinds)
        {
            writer.Write(place);
            writer.Write((byte)kinds.Length);
            foreach (var rule in kinds) rule.Write(writer);
        }

        _orders.Write(writer);
        _benches.Write(writer);
        _sets.Write(writer);
        _chains.Write(writer);
        _removed.Write(writer);
    }

    /// <inheritdoc/>
    public void Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        int version = reader.ReadInt32();
        if (version is not (SaveVersion or NoRemovedVersion or NoBasesVersion or NoChainsVersion or NoTripsVersion or NoSetsVersion or OneJobVersion)) throw new InvalidDataException($"Job Manager save data of version {version}; this mod reads up to {SaveVersion}");

        _workers.Clear();
        _kinds.Clear();
        _view = null;
        _look = true;
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            var worker = _workers[reader.ReadUInt64()] = new();
            byte[] priorities = reader.ReadBytes(reader.ReadByte());
            for (int k = 0; k < Math.Min(priorities.Length, WorkKinds.Count); k++) worker.Priorities[k] = Math.Min(priorities[k], (byte)SetPriority.Last);
            for (int rules = reader.ReadInt32(); rules > 0; rules--)
            {
                var job = new SavedJob(reader.ReadInt32(), reader.ReadString(), reader.ReadUInt64());
                worker[job] = JobRule.Read(reader);
            }

            // The older layout's yes or no reads as a count of one or none.
            var held = new HeldJob[reader.ReadByte()];
            for (int h = 0; h < held.Length; h++)
                held[h] = new(reader.ReadInt32(), reader.ReadString(), version == OneJobVersion ? HeldRole.Work : (HeldRole)reader.ReadByte());

            // Older layouts do not tell: a walk under way counts as one to a storage, which the next trip replaced anyway.
            int ways = version <= NoTripsVersion ? 1 : reader.ReadByte();
            worker.TripLoaded = (ways & 1) != 0;
            worker.Strayed = (ways & StrayedBit) != 0;
            if (version > NoBasesVersion) (worker.Home, worker.OwnHome) = (Wire.ReadText(reader), reader.ReadBoolean());
            worker.Held = held;
            worker.Loaded = held.Length > 0;
            if (held.Any(h => h.Role == HeldRole.Work && WorkKinds.MovesBodies((Meitou.Data.Gameplay.Ai.TaskType)h.Type))) worker.ResumesUntil = long.MaxValue;
            if (held.FirstOrDefault(h => h.Role == HeldRole.Work) is { Site: not null } doing) worker.Doing = new(doing.Type, doing.Site, 0);
        }

        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            var kinds = KindsOf(reader.ReadInt32());
            int count = reader.ReadByte();
            for (int k = 0; k < count; k++)
            {
                var rule = JobRule.Read(reader);
                if (k < kinds.Length) kinds[k] = rule;
            }
        }

        _orders.Read(reader);
        _benches.Read(reader);
        if (version >= NoTripsVersion) _sets.Read(reader, version > NoBasesVersion);
        else _sets.Clear();
        if (version > NoChainsVersion) _chains.Read(reader, version > NoBasesVersion);
        else _chains.Clear();
        if (version > NoRemovedVersion) _removed.Read(reader);
        else _removed.Clear();
    }

    /// <inheritdoc/>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var (character, worker) in _workers.OrderBy(w => w.Key))
        {
            hasher.Add(character);
            foreach (char c in worker.Home ?? "") hasher.Add((int)c);
            foreach (byte priority in worker.Priorities) hasher.Add((int)priority);
            foreach (var (job, rule) in worker.Rules.OrderBy(r => r.Key))
            {
                hasher.Add(job.Type);
                foreach (char c in job.Site) hasher.Add((int)c);
                hasher.Add(job.Target);
                Hash(ref hasher, rule);
            }
        }

        foreach (var (place, kinds) in _kinds)
        {
            hasher.Add(place);
            foreach (var rule in kinds) Hash(ref hasher, rule);
        }

        _orders.Hash(ref hasher);
        _benches.Hash(ref hasher);
        _sets.Hash(ref hasher);
        _chains.Hash(ref hasher);
        _removed.Hash(ref hasher);
    }

    static void Hash(ref StateHasher hasher, JobRule rule)
    {
        hasher.Add(rule.Flags);
        hasher.Add(rule.Group);
        hasher.Add(rule.StopAt);
        hasher.Add(rule.Reach);
    }

    #endregion
}
