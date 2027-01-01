using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The production lines of the crafting benches: the list's order is the priority, and a bench works on the first line that is wanted and has
/// materials. The lines are the bills of the game's own queue, so a save opened without the mod keeps them; kept here are their order in the list,
/// how many were asked for and which are paused. Serial phases only.
/// </summary>
sealed class BenchLines
{
    /// <summary>
    /// What the game's bill of a line does not hold.
    /// </summary>
    sealed class Line(Guid id)
    {
        public Guid Id { get; } = id;

        /// <summary>
        /// How many were asked for, the made ones included, for <see cref="MakeMode.Amount"/>.
        /// </summary>
        public int Total { get; set; }

        /// <summary>
        /// The bill's settings while the line is paused; null for one that is not. The bill itself asks for nothing then.
        /// </summary>
        public CraftBillSettings? Paused { get; set; }

        /// <summary>
        /// The recipe's input the last look found missing; -1 for none.
        /// </summary>
        public int Missing { get; set; } = -1;

        /// <summary>
        /// Who may work the line.
        /// </summary>
        public WorkerLimits Limits { get; set; }

        /// <summary>
        /// Whether the last look found nobody at the bench who may work the line, though someone could work there.
        /// </summary>
        public bool NoWorker { get; set; }
    }

    /// <summary>
    /// The pieces left of a line without a limit. The game has no such mode for one recipe, so its bill counts down from here.
    /// </summary>
    const int Endless = 1_000_000_000;

    /// <summary>
    /// Part of a unit of material that does not count as missing.
    /// </summary>
    public const float Trifle = 0.001f;

    /// <summary>
    /// Each bench's lines, first to last, by its building.
    /// </summary>
    readonly SortedDictionary<string, List<Line>> _benches = new(StringComparer.Ordinal);

    /// <summary>
    /// The limits of the lines not open to everyone, by the bill's id; replaced whole, so the parallel phases read a settled one.
    /// </summary>
    volatile Dictionary<Guid, WorkerLimits> _limits = [];

    /// <summary>
    /// Whether no bench has a line.
    /// </summary>
    public bool Empty => _benches.Count == 0;

    #region Commands

    /// <summary>
    /// Changes a line; left alone when the bench is not the giver's or has no such line.
    /// </summary>
    public void Change(World world, SetLine command, ulong worker)
    {
        if (world.Players.SeatOf(command)?.Faction is not { } faction || world.Buildings.Find(command.Site)?.Owner != faction.Index) return;
        if (world.Machines.Find(command.Site)?.Craft is not { } state) return;

        // The line may have come in this very batch.
        Adopt(command.Site, state);
        if (!_benches.TryGetValue(command.Site, out var lines) || lines.FindIndex(l => l.Id == command.Line) is not (>= 0 and var at)) return;

        var line = lines[at];
        if (command.Change == LineChange.Move)
        {
            lines.RemoveAt(at);
            lines.Insert((int)Math.Clamp((long)at + command.Value, 0, lines.Count), line);
            return;
        }

        if (command.Change is LineChange.MinSkill or LineChange.MaxSkill or LineChange.Worker)
        {
            line.Limits = line.Limits.With(command.Change, command.Value, worker);
            return;
        }

        var job = state.Queue.Find(j => j.Bill?.Id == line.Id)!;
        var settings = line.Paused ?? job.Bill!.Settings;
        switch (command.Change)
        {
            case LineChange.Mode when Enum.IsDefined((MakeMode)command.Value):
                settings = InMode(line, settings, (MakeMode)command.Value);
                break;
            case LineChange.Step:
                settings = Stepped(line, settings, command.Value);
                break;
            case LineChange.Pause:
                line.Paused = line.Paused is null ? settings : null;
                break;
            default:
                return;
        }

        if (line.Paused is not null) line.Paused = settings;
        job.Bill = new(line.Id, line.Paused is null ? settings : Halted(settings));
        world.SystemOf<ProductionSystem>()?.RefreshCraftBills(world);
        world.Machines.Touch();
    }

    /// <summary>
    /// Adds copied lines at the end of a bench's, as many as it can make and has room for; <paramref name="lastingId"/> answers 0 for a character the
    /// giver may not choose, whose lines are left out.
    /// </summary>
    public void Paste(World world, PasteLines command, Func<CharacterId, ulong> lastingId)
    {
        if (world.Players.SeatOf(command)?.Faction is not { } faction || world.Buildings.Find(command.Site)?.Owner != faction.Index) return;
        if (world.Machines.Find(command.Site)?.Craft is not { } state || world.SystemOf<ProductionSystem>() is not { } production) return;

        MakeBills(world, command.Site, state);
        foreach (var copy in command.Lines)
        {
            ulong worker = copy.Worker.IsNone ? 0 : lastingId(copy.Worker);
            if (copy.Id == Guid.Empty || !Enum.IsDefined(copy.Mode) || worker == 0 && !copy.Worker.IsNone) continue;
            if (state.Queue.Exists(j => j.Bill?.Id == copy.Id)) continue;

            int amount = Limited(copy.Amount);
            var settings = new CraftBillSettings(copy.Name, copy.Mode == MakeMode.Unlimited ? Endless : amount, copy.Mode == MakeMode.Stock ? amount : null)
            {
                StockGrade = copy.Grade,
                ExactGrade = copy.ExactGrade,
            }.Normalize();

            // The game's own order checks the recipe, its research and the room.
            production.QueueCraft(world, new QueueCraft(command.Site, copy.Recipe)
            {
                BillId = copy.Id,
                BillSettings = copy.Paused ? Halted(settings) : settings,
                Tick = command.Tick,
                Seat = command.Seat,
            });
            Adopt(command.Site, state);
            if (!_benches.TryGetValue(command.Site, out var lines) || lines.Find(l => l.Id == copy.Id) is not { } line) continue;

            line.Total = copy.Mode == MakeMode.Amount ? amount : 0;
            line.Paused = copy.Paused ? settings : null;
            line.Limits = WorkerLimits.Of(copy.Min, copy.Max, worker);
        }
    }

    /// <summary>
    /// The settings of a paused line's bill, which asks for nothing.
    /// </summary>
    static CraftBillSettings Halted(CraftBillSettings settings) => settings with { Remaining = 0, StockTarget = null, ResumeAt = null };

    static CraftBillSettings InMode(Line line, CraftBillSettings settings, MakeMode mode)
    {
        if (ModeOf(settings) == mode) return settings;

        line.Total = mode == MakeMode.Amount ? 1 : 0;

        return settings with
        {
            Remaining = mode == MakeMode.Unlimited ? Endless : line.Total,
            StockTarget = mode == MakeMode.Stock ? 1 : null,
            ResumeAt = null,
        };
    }

    static CraftBillSettings Stepped(Line line, CraftBillSettings settings, int by)
    {
        if (ModeOf(settings) == MakeMode.Unlimited) return settings;
        if (settings.StockTarget is { } target) return settings with { StockTarget = Limited((long)target + by) };

        int made = Math.Max(0, line.Total - settings.Remaining);
        line.Total = Math.Max(Limited((long)line.Total + by), made);

        return settings with { Remaining = line.Total - made };
    }

    static int Limited(long count) => (int)Math.Clamp(count, 1, JobRule.MaxStock);

    static MakeMode ModeOf(CraftBillSettings settings) =>
        settings.StockTarget is not null ? MakeMode.Stock : settings.Remaining > Endless / 2 ? MakeMode.Unlimited : MakeMode.Amount;

    #endregion

    #region Lines of sets

    (CraftState State, Line Line, CraftJob Job)? Find(World world, string site, Guid id) =>
        world.Machines.Find(site)?.Craft is { } state && state.Queue.Find(j => j.Bill?.Id == id) is { } job
            && _benches.TryGetValue(site, out var lines) && lines.Find(l => l.Id == id) is { } line ? (state, line, job) : null;

    /// <summary>
    /// Whether a bench has a line.
    /// </summary>
    public bool Has(World world, string site, Guid id) => world.Machines.Find(site)?.Craft?.Queue.Exists(j => j.Bill?.Id == id) == true;

    /// <summary>
    /// The recipe of a line; null for one that is gone.
    /// </summary>
    public Meitou.Data.Gameplay.Construction.CraftOption? OptionOf(World world, string site, Guid id) =>
        world.Machines.Find(site)?.Craft?.Queue.Find(j => j.Bill?.Id == id)?.Option;

    /// <summary>
    /// A line that still makes something: its bench, and how many are left, <see cref="int.MaxValue"/> without a limit.
    /// </summary>
    public readonly record struct Want(string Site, Guid Line, CraftJob Job, int Left);

    /// <summary>
    /// The lines of all benches that are not paused and not done, first to last.
    /// </summary>
    public IEnumerable<Want> Wanted(World world)
    {
        foreach (var (site, lines) in _benches)
            foreach (var line in lines)
            {
                if (line.Paused is not null || world.Machines.Find(site)?.Craft?.Queue.Find(j => j.Bill?.Id == line.Id) is not { Runnable: true } job) continue;

                var settings = job.Bill!.Settings;
                int left = ModeOf(settings) switch
                {
                    MakeMode.Unlimited => int.MaxValue,
                    MakeMode.Stock => settings.StockTarget!.Value - Stock(world, site, line.Id),
                    _ => settings.Remaining,
                };
                if (left > 0) yield return new(site, line.Id, job, left);
            }
    }

    /// <summary>
    /// How many of what a line makes there are in its settlement, in the qualities it counts.
    /// </summary>
    public int Stock(World world, string site, Guid id) => Find(world, site, id) is var (state, line, job)
        ? CraftBillSettings.CountStock(state.BillStock, state.GradedBillStock, job.Option.Kind, job.Option.Item, job.Option.Level, line.Paused ?? job.Bill!.Settings) : 0;

    /// <summary>
    /// How many a line with a number to make has made.
    /// </summary>
    public int Made(World world, string site, Guid id) =>
        Find(world, site, id) is var (_, line, job) ? line.Total - (line.Paused ?? job.Bill!.Settings).Remaining : 0;

    /// <summary>
    /// Adds a line at the end of a bench's; false when it has no room or may not make that.
    /// </summary>
    public bool Add(World world, Machine machine, string recipe, Guid id, MakeMode mode, int amount, sbyte grade, bool exact)
    {
        if (machine.Craft is not { } state || world.SystemOf<ProductionSystem>() is not { } production) return false;

        MakeBills(world, machine.Site, state);
        production.QueueCraft(world, new QueueCraft(machine.Site, recipe)
        {
            BillId = id,
            BillSettings = new CraftBillSettings("", amount, mode == MakeMode.Stock ? amount : null) { StockGrade = grade, ExactGrade = exact },
            Tick = world.Tick,
        });
        Adopt(machine.Site, state);

        return Has(world, machine.Site, id);
    }

    /// <summary>
    /// Sets how many a line makes, the made ones included, and the qualities it counts; a paused one stays so.
    /// </summary>
    public void Set(World world, string site, Guid id, MakeMode mode, int amount, sbyte grade, bool exact)
    {
        if (Find(world, site, id) is not var (_, line, job)) return;

        var old = line.Paused ?? job.Bill!.Settings;
        int made = ModeOf(old) == MakeMode.Amount ? Math.Max(0, line.Total - old.Remaining) : 0;
        if (mode == MakeMode.Amount) line.Total = Math.Max(amount, made);
        var settings = (mode == MakeMode.Stock ? old with { StockTarget = amount, ResumeAt = null }
            : old with { Remaining = line.Total - made, StockTarget = null, ResumeAt = null }) with { StockGrade = grade, ExactGrade = exact };
        settings = settings.Normalize();
        if (settings == old) return;

        if (line.Paused is null) job.Bill = new(id, settings);
        else line.Paused = settings;
        world.SystemOf<ProductionSystem>()?.RefreshCraftBills(world);
        world.Machines.Touch();
    }

    /// <summary>
    /// The one character a line is for, by its lasting id; 0 for anyone.
    /// </summary>
    public ulong WorkerOf(World world, string site, Guid id) => Find(world, site, id) is var (_, line, _) ? line.Limits.Worker : 0;

    /// <summary>
    /// Gives a line to one character, or to anyone with 0.
    /// </summary>
    public void SetWorker(World world, string site, Guid id, ulong worker)
    {
        if (Find(world, site, id) is var (_, line, _)) line.Limits = line.Limits with { Worker = worker };
    }

    /// <summary>
    /// Moves lines of a bench together to the top of its list or to the end, in the order given.
    /// </summary>
    public void Place(string site, IReadOnlyList<Guid> ids, bool top)
    {
        if (!_benches.TryGetValue(site, out var lines)) return;

        Line[] moved = [.. ids.Select(id => lines.Find(l => l.Id == id)).OfType<Line>()];
        lines.RemoveAll(l => moved.Contains(l));
        lines.InsertRange(top ? 0 : lines.Count, moved);
    }

    /// <summary>
    /// Takes a line off a bench.
    /// </summary>
    public void Remove(World world, string site, Guid id)
    {
        world.SystemOf<ProductionSystem>()?.CancelCraft(world, new CancelCraft(site, -1) { BillId = id, Tick = world.Tick });
        if (world.Machines.Find(site)?.Craft is { } state) Adopt(site, state);
    }

    #endregion

    #region The regular look

    /// <summary>
    /// Brings the lines up to date with the game's queues and puts at the front of each what the bench is to work on.
    /// </summary>
    public void Look(World world, StockCheck stock, Crew crew)
    {
        if (world.SystemOf<ProductionSystem>() is not { } production) return;

        foreach (var machine in world.Machines.CraftStations)
        {
            if (machine.Craft is not { } state || world.Buildings.Find(machine.Site) is not { Complete: true } site) continue;
            if (!world.Players.IsHuman(site.Owner)) continue;

            MakeBills(world, machine.Site, state);
            Adopt(machine.Site, state);
            if (_benches.TryGetValue(machine.Site, out var lines)) Arrange(world, production, machine, lines, stock.Materials(machine), crew);
        }

        _limits = _benches.Values.SelectMany(l => l).Where(l => !l.Limits.Open).ToDictionary(l => l.Id, l => l.Limits);
    }

    /// <summary>
    /// Turns the crafts queued one by one, as the original's queue has them, into lines: neighbours of one recipe become one, without a limit when
    /// the queue repeats.
    /// </summary>
    static void MakeBills(World world, string site, CraftState state)
    {
        if (state.Queue.TrueForAll(j => j.Bill is not null)) return;

        for (int i = 0; i < state.Queue.Count; i++)
        {
            var job = state.Queue[i];
            if (job.Bill is not null) continue;

            int count = 1;
            while (i + 1 < state.Queue.Count && state.Queue[i + 1] is { Bill: null } next && next.Option.Key == job.Option.Key)
            {
                state.Queue.RemoveAt(i + 1);
                count++;
            }

            job.Bill = new(NewId(world, site, i), new("", state.Repeat ? Endless : count));
        }

        state.Repeat = false;
        state.QueueRevision++;
        world.Machines.Touch();
    }

    /// <summary>
    /// An id every machine of a shared game works out alike.
    /// </summary>
    static Guid NewId(World world, string site, int place) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{site}/{world.Tick}/{place}"))));

    /// <summary>
    /// Drops the lines whose bill is gone and adds the bills that are new at the end.
    /// </summary>
    void Adopt(string site, CraftState state)
    {
        if (!_benches.TryGetValue(site, out var lines)) lines = [];

        lines.RemoveAll(l => !state.Queue.Exists(j => j.Bill?.Id == l.Id));
        foreach (var job in state.Queue)
        {
            if (job.Bill is not { } bill) continue;
            if (lines.Find(l => l.Id == bill.Id) is not { } line) lines.Add(line = new(bill.Id));

            // Given something to make in the game's own window: no longer paused.
            if (line.Paused is not null && (bill.Settings.Remaining > 0 || bill.Settings.StockTarget is not null)) line.Paused = null;
            if (line.Paused is null && ModeOf(bill.Settings) == MakeMode.Amount) line.Total = Math.Max(line.Total, bill.Settings.Remaining);
        }

        if (lines.Count > 0) _benches[site] = lines;
        else _benches.Remove(site);
    }

    /// <summary>
    /// Orders the game's queue so that it works on the line that is due: the piece begun while its materials last, else the first line with
    /// materials for a whole piece, else the first that is wanted, so that its materials are looked for. A line nobody who could work there now may
    /// work comes after those someone may.
    /// </summary>
    static void Arrange(World world, ProductionSystem production, Machine machine, List<Line> lines, Func<string, float> has,
        Crew crew)
    {
        var state = machine.Craft!;
        var wanted = new List<CraftJob>();
        var stuck = new List<CraftJob>();
        var idle = new List<CraftJob>();
        var front = state.NextCraft;
        var able = lines.Exists(l => !l.Limits.Open) ? crew.At(machine.Site) : [];
        foreach (var line in lines)
        {
            line.NoWorker = able.Count > 0 && !able.Any(c => line.Limits.Fits(c, machine.Data.Stat));
            var job = state.Queue.Find(j => j.Bill?.Id == line.Id)!;
            line.Missing = Missing(job, has);
            (!job.Runnable ? idle : line.Missing >= 0 || line.NoWorker ? stuck : wanted).Add(job);
        }

        if (front is { Progress: > 0 } && GoesOn(front, has) && !lines.Find(l => l.Id == front.Bill!.Id)!.NoWorker)
        {
            if (!wanted.Remove(front)) stuck.Remove(front);
            wanted.Insert(0, front);
            lines.Find(l => l.Id == front.Bill!.Id)!.Missing = -1;
        }

        CraftJob[] order = [.. wanted, .. stuck, .. idle];
        if (order.SequenceEqual(state.Queue)) return;

        state.Queue.Clear();
        state.Queue.AddRange(order);
        state.QueueRevision++;
        if (state.NextCraft is { } next) production.Bind(world, machine, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// Whether the character may work the line the bench is on. Any thread.
    /// </summary>
    public bool Fits(Machine machine, CharacterCold cold) =>
        _limits is not { Count: > 0 } limits || machine.Craft?.NextCraft?.Bill is not { } bill
        || !limits.TryGetValue(bill.Id, out var limit) || limit.Fits(cold, machine.Data.Stat);

    /// <summary>
    /// Whether the limits leave the character any line of the bench, whatever it is on now.
    /// </summary>
    public bool MayWork(Machine machine, CharacterCold cold) =>
        !_benches.TryGetValue(machine.Site, out var lines) || lines.Count == 0 || lines.Exists(l => l.Limits.Fits(cold, machine.Data.Stat));

    /// <summary>
    /// Whether the bench would turn to a line the character may work if it came: it is on one, or it is on none that anyone there may work.
    /// Serial phases only.
    /// </summary>
    public bool WouldFit(Machine machine, CharacterCold cold, Crew crew)
    {
        if (Fits(machine, cold)) return true;
        if (machine.Craft is not { } state || !_benches.TryGetValue(machine.Site, out var lines)) return true;
        if (crew.At(machine.Site).Any(c => c != cold && Fits(machine, c))) return false;

        return lines.Exists(l => l.Missing < 0 && l.Limits.Fits(cold, machine.Data.Stat) && state.Queue.Exists(j => j.Bill?.Id == l.Id && j.Runnable));
    }

    /// <summary>
    /// The first input there is not enough of for the rest of the piece; -1 for none.
    /// </summary>
    static int Missing(CraftJob job, Func<string, float> has)
    {
        for (int i = 0; i < job.Recipe.Inputs.Count; i++)
            if (has(job.Recipe.Inputs[i].Item) + Trifle < job.Recipe.Inputs[i].PerItem * (1 - job.Progress)) return i;

        return -1;
    }

    /// <summary>
    /// Whether some of each input is left for the piece begun.
    /// </summary>
    static bool GoesOn(CraftJob job, Func<string, float> has)
    {
        foreach (var input in job.Recipe.Inputs)
            if (input.PerItem * (1 - job.Progress) > Trifle && has(input.Item) <= Trifle) return false;

        return true;
    }

    #endregion

    #region View, save and hash

    /// <summary>
    /// The lines for the windows.
    /// </summary>
    public IReadOnlyList<BenchView> View(World world)
    {
        var benches = new List<BenchView>();
        foreach (var (site, lines) in _benches)
        {
            if (world.Machines.Find(site)?.Craft is not { } state) continue;

            var views = new List<LineView>();
            foreach (var line in lines)
                if (state.Queue.Find(j => j.Bill?.Id == line.Id) is { } job) views.Add(View(world, state, line, job));
            benches.Add(new(site, views));
        }

        return benches;
    }

    static LineView View(World world, CraftState state, Line line, CraftJob job)
    {
        var settings = line.Paused ?? job.Bill!.Settings;
        var mode = ModeOf(settings);
        int stock = CraftBillSettings.CountStock(state.BillStock, state.GradedBillStock, job.Option.Kind, job.Option.Item, job.Option.Level, settings);
        var (amount, have) = mode switch
        {
            MakeMode.Stock => (settings.StockTarget!.Value, stock),
            MakeMode.Amount => (line.Total, line.Total - settings.Remaining),
            _ => (0, 0),
        };
        var standing = line.Paused is not null ? LineState.Paused
            : !job.Runnable ? LineState.Enough
            : line.Missing >= 0 ? LineState.Missing
            : line.NoWorker ? LineState.NoWorker
            : ReferenceEquals(state.NextCraft, job) ? LineState.Next
            : LineState.Waiting;

        return new(line.Id, job.Option.Key, mode, amount, have, standing, line.Missing, line.Limits.View(world));
    }

    /// <summary>
    /// Writes the lines to a save.
    /// </summary>
    public void Write(BinaryWriter writer)
    {
        writer.Write(_benches.Count);
        foreach (var (site, lines) in _benches)
        {
            writer.Write(site);
            writer.Write(lines.Count);
            foreach (var line in lines)
            {
                writer.Write(line.Id.ToByteArray());
                writer.Write(line.Total);
                line.Limits.Write(writer);
                writer.Write(line.Paused is not null);
                if (line.Paused is { } paused) Write(writer, paused);
            }
        }
    }

    static void Write(BinaryWriter writer, CraftBillSettings settings)
    {
        writer.Write(settings.Name);
        writer.Write(settings.Remaining);
        writer.Write(settings.StockTarget ?? -1);
        writer.Write(settings.ResumeAt ?? -1);
        writer.Write(settings.StockGrade);
        writer.Write(settings.ExactGrade);
    }

    /// <summary>
    /// Reads what <see cref="Write(BinaryWriter)"/> wrote.
    /// </summary>
    public void Read(BinaryReader reader)
    {
        _benches.Clear();
        _limits = [];
        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            var lines = _benches[reader.ReadString()] = [];
            for (int count = reader.ReadInt32(); count > 0; count--)
            {
                var line = new Line(new Guid(reader.ReadBytes(16))) { Total = Math.Max(0, reader.ReadInt32()), Limits = WorkerLimits.Read(reader) };
                if (reader.ReadBoolean()) line.Paused = ReadSettings(reader);
                lines.Add(line);
            }
        }
    }

    static CraftBillSettings ReadSettings(BinaryReader reader)
    {
        string name = reader.ReadString();
        int remaining = reader.ReadInt32(), target = reader.ReadInt32(), resume = reader.ReadInt32();

        return new CraftBillSettings(name, remaining, target < 0 ? null : target, resume < 0 ? null : resume)
        {
            StockGrade = reader.ReadSByte(),
            ExactGrade = reader.ReadBoolean(),
        }.Normalize();
    }

    /// <summary>
    /// Adds the lines to the state hash.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var (site, lines) in _benches)
        {
            foreach (char c in site) hasher.Add((int)c);
            foreach (var line in lines)
            {
                foreach (byte part in line.Id.ToByteArray()) hasher.Add((int)part);
                hasher.Add(line.Total);
                line.Limits.Hash(ref hasher);
                hasher.Add(line.Paused is null ? -1 : line.Paused.StockTarget ?? line.Paused.Remaining);
            }
        }
    }

    #endregion
}
