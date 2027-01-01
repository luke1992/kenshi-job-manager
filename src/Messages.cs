using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Network;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Gives a character the base it works in, or its whole squad but for those with one of their own: a base's key, "" for any place, or null for the
/// character to go with its squad again.
/// </summary>
public sealed record SetHome(CharacterId Character, string? Home, bool Squad) : SimCommand, IPausedCommand;

/// <summary>
/// Turns on or off that the giver's benches in the base of a key, "" for all bases, make the materials others lack.
/// </summary>
public sealed record SetChains(bool On, string Base) : SimCommand, IPausedCommand;

/// <summary>
/// Takes a resource of the land out of the giver's lists, or puts it back.
/// </summary>
public sealed record SetRemoved(string Site, bool Removed) : SimCommand, IPausedCommand;

/// <summary>
/// A resource of the land a player's characters have worked, and whether it was taken out of the lists.
/// </summary>
public sealed record NodeView(string Site, bool Removed);

/// <summary>
/// Ends all a stuck character is on, so that it chooses anew.
/// </summary>
public sealed record Free(CharacterId Character) : SimCommand, IPausedCommand;

/// <summary>
/// A production line for a material that is lacking, and the bench and the item it is for.
/// </summary>
public sealed record ChainView(Guid Line, string ForSite, string ForItem);

/// <summary>
/// Changes one setting on jobs of a character. Applied at once while the game is paused, like the game's own job buttons.
/// </summary>
public sealed record SetJobs(CharacterId Character, IReadOnlyList<JobRef> Jobs, JobSetting Setting, int Value) : SimCommand, IPausedCommand;

/// <summary>
/// Sets how much a kind of work matters to a character: 1 first to 4 last, 0 leaves it to the player.
/// </summary>
public sealed record SetPriority(CharacterId Character, WorkKind Kind, int Priority) : SimCommand, IPausedCommand
{
    /// <summary>
    /// The last priority.
    /// </summary>
    public const int Last = 4;
}

/// <summary>
/// Takes every job off the lists of the giver's whole faction and sets everyone's priorities by their skills (<see cref="Setup"/>).
/// </summary>
public sealed record SetUpAll : SimCommand, IPausedCommand;

/// <summary>
/// Changes the room or distance setting of a kind of work for the giver's faction.
/// </summary>
public sealed record SetKind(WorkKind Kind, JobSetting Setting, int Value) : SimCommand, IPausedCommand;

/// <summary>
/// How much a machine makes: all it can, a number of pieces, or until a number is in stock.
/// </summary>
public enum MakeMode : byte
{
    Unlimited,
    Stock,
    Amount,
}

/// <summary>
/// What <see cref="SetLine"/> changes.
/// </summary>
public enum LineChange : byte
{
    /// <summary>
    /// The mode, a <see cref="MakeMode"/>.
    /// </summary>
    Mode,

    /// <summary>
    /// How many, by the value.
    /// </summary>
    Step,

    /// <summary>
    /// Pauses the line, or lets it go on.
    /// </summary>
    Pause,

    /// <summary>
    /// The place in the list, by the value.
    /// </summary>
    Move,

    /// <summary>
    /// The lowest level of the skill, by the value.
    /// </summary>
    MinSkill,

    /// <summary>
    /// The highest level of the skill, by the value.
    /// </summary>
    MaxSkill,

    /// <summary>
    /// The one character the line is for, or anyone.
    /// </summary>
    Worker,
}

/// <summary>
/// Changes a production line of a machine: a bench's by its id, the only one of a machine that makes one thing by an empty id.
/// </summary>
public sealed record SetLine(string Site, Guid Line, LineChange Change, int Value) : SimCommand, IPausedCommand
{
    /// <summary>
    /// The character of <see cref="LineChange.Worker"/>; none for anyone.
    /// </summary>
    public CharacterId Worker { get; init; } = CharacterId.None;
}

/// <summary>
/// A production line as it is copied: its recipe's key, how many are wanted, who may work it, whether it is paused, and the name and the grades
/// counted as stock that the game's own window sets. <paramref name="Id"/> is the new line's.
/// </summary>
public readonly record struct LineCopy(Guid Id, string Recipe, MakeMode Mode, int Amount, int Min, int Max, CharacterId Worker, bool Paused, string Name,
    sbyte Grade, bool ExactGrade);

/// <summary>
/// Adds copied lines at the end of a bench's; those it cannot make, or has no room for, are left out.
/// </summary>
public sealed record PasteLines(string Site, IReadOnlyList<LineCopy> Lines) : SimCommand, IPausedCommand;

/// <summary>
/// What <see cref="EditSet"/> changes.
/// </summary>
public enum SetChange : byte
{
    /// <summary>
    /// The mode, a <see cref="MakeMode"/> or <see cref="EditSet.Off"/>.
    /// </summary>
    Mode,

    /// <summary>
    /// How many, by the value.
    /// </summary>
    Step,

    /// <summary>
    /// Whether each piece is for the character best at it, on or off.
    /// </summary>
    Best,

    /// <summary>
    /// The priority: the lines go to the top of the benches' queues, or to the end for a value of 0.
    /// </summary>
    High,

    /// <summary>
    /// The item made for the slot of the value; an empty one for nothing.
    /// </summary>
    Piece,
}

/// <summary>
/// Changes the production of a loadout of the giver's faction in the base of a key, "" for one at whatever base can.
/// </summary>
public sealed record EditSet(int Set, string Base, SetChange Change, int Value, string Record = "") : SimCommand, IPausedCommand
{
    /// <summary>
    /// The mode of a set that is not made.
    /// </summary>
    public const int Off = -1;
}

/// <summary>
/// How a piece of a set stands: one <see cref="Placed"/> has a line at a bench, which says the rest.
/// </summary>
public enum PieceState : byte
{
    Skipped,
    NoBench,
    QueueFull,
    Ready,
    Placed,
}

/// <summary>
/// A piece of a set: its slot, the item made and those it can be chosen from, how many there are and are wanted (0: no number), and its line.
/// </summary>
public sealed record PieceView(int Slot, string SlotName, string Record, IReadOnlyList<string> Allowed, PieceState State, int Have, int Want, string Site, Guid Line);

/// <summary>
/// A loadout as something to make in the base of a key, "" for any: its mode, a <see cref="MakeMode"/> or <see cref="EditSet.Off"/>, how many, whether each piece is for
/// the best at it, whether it goes to the top of the queues, and its pieces.
/// </summary>
public sealed record SetView(int Faction, int Set, string Base, string Name, int Mode, int Amount, bool Best, bool High, IReadOnlyList<PieceView> Pieces);

/// <summary>
/// Who may give the mod's commands.
/// </summary>
static class Seats
{
    /// <summary>
    /// Whether the seat that gave the command plays the character's faction.
    /// </summary>
    public static bool May(World world, SimCommand command, CharacterId character) =>
        world.Players.SeatOf(command) is { } seat
        && world.Characters.TryResolveNext(character, out int slot)
        && seat.Faction.Includes(world.Characters.Cold(slot));
}

/// <summary>
/// A job with something set on it, as the window shows it: <paramref name="Stock"/> is -1 when it has no stock condition.
/// </summary>
public readonly record struct JobView(JobRef Job, JobRule Rule, JobBlock Block, int Stock);

/// <summary>
/// A character's jobs with something set on them, its priorities in the order of <see cref="WorkKind"/>, what it does by them now, the key of its base, ""
/// for any place and null for none yet, and whether that is its own and not its squad's.
/// </summary>
public sealed record WorkerView(CharacterId Character, byte[] Priorities, IReadOnlyList<JobView> Jobs, JobRef? Doing, string? Home, bool OwnHome);

/// <summary>
/// A base, "" for all, in which a faction's benches make the materials others lack.
/// </summary>
public readonly record struct ChainingView(int Faction, string Base);

/// <summary>
/// The settings of a player faction's kinds of work, in the order of <see cref="WorkKind"/>.
/// </summary>
public sealed record KindsView(int Faction, IReadOnlyList<JobRule> Rules);

/// <summary>
/// A machine's order for the item it makes, how many are in stock (or made, for <see cref="MakeMode.Amount"/>), and whether it is not made now,
/// for the player's pause or because there is enough.
/// </summary>
public readonly record struct OrderView(string Site, string Item, MakeMode Mode, int Amount, int Have, bool Held, bool Paused, LimitsView Limits);

/// <summary>
/// Who may work a line, as the windows show it: levels of 0 are no limit, and <paramref name="Gone"/> is a character no longer found.
/// </summary>
public readonly record struct LimitsView(int Min, int Max, CharacterId Worker, bool Gone);

/// <summary>
/// A machine that makes something: the skill it uses, a number of the game's, 0 for none, and its kind of work.
/// </summary>
public readonly record struct StationView(string Site, int Stat, WorkKind Kind);

/// <summary>
/// The level of the players' characters in one skill that a machine uses.
/// </summary>
public sealed record LevelsView(int Stat, IReadOnlyDictionary<CharacterId, int> Levels);

/// <summary>
/// How a production line stands.
/// </summary>
public enum LineState : byte
{
    Waiting,
    Next,
    Enough,
    Missing,
    NoWorker,
    Paused,
}

/// <summary>
/// A bench's production line: its recipe's key, how many are wanted and there, and the recipe's input that is missing (-1 for none).
/// </summary>
public readonly record struct LineView(Guid Id, string Recipe, MakeMode Mode, int Amount, int Have, LineState State, int Missing,
    LimitsView Limits);

/// <summary>
/// A bench's production lines, first to last.
/// </summary>
public sealed record BenchView(string Site, IReadOnlyList<LineView> Lines);

/// <summary>
/// How much of each material the bench at <paramref name="Site"/> can use now, by item; one that is not there has none.
/// </summary>
public sealed record MaterialsView(string Site, IReadOnlyDictionary<string, float> Has);

/// <summary>
/// The materials the machine at <paramref name="Site"/> would use that are a stockpile, not to be spent.
/// </summary>
public sealed record KeptView(string Site, IReadOnlyList<string> Items);

/// <summary>
/// Everything set in the world, published for the windows.
/// </summary>
public sealed record WorkersView(IReadOnlyList<WorkerView> Workers, IReadOnlyList<KindsView> Kinds, IReadOnlyList<OrderView> Orders,
    IReadOnlyList<BenchView> Benches, IReadOnlyList<StationView> Stations, IReadOnlyList<LevelsView> Levels,
    IReadOnlyList<MaterialsView> Materials, IReadOnlyList<SetView>? Sets, IReadOnlyList<KeptView> Kept,
    IReadOnlyList<ChainView> Chains, IReadOnlyList<ChainingView> Chaining)
{
    /// <summary>
    /// The resources of the land among the stations.
    /// </summary>
    public IReadOnlyList<NodeView> Nodes { get; init; } = [];

    /// <summary>
    /// The resource of the land at a site; null for anything else.
    /// </summary>
    public NodeView? NodeAt(string site) => Nodes.FirstOrDefault(n => n.Site == site);

    /// <summary>
    /// What is set on <paramref name="character"/>; null for nothing.
    /// </summary>
    public WorkerView? Of(CharacterId character) => Workers.FirstOrDefault(w => w.Character == character);

    /// <summary>
    /// Whether a character is one of those the pages show: of the base chosen, or of no one base.
    /// </summary>
    public static bool Shows(WorkersView? view, CharacterId character) => view?.Of(character)?.Home is not { Length: > 0 } home || ColonyWindow.Colony.Shows(home);

    /// <summary>
    /// Whether the machine at <paramref name="site"/> goes without <paramref name="item"/> because it is a stockpile.
    /// </summary>
    public bool Keeps(string site, string item) => Kept.Any(k => k.Site == site && k.Items.Contains(item));

    /// <summary>
    /// The order of the machine at <paramref name="site"/> for <paramref name="item"/>; null for none.
    /// </summary>
    public OrderView? OrderOf(string site, string item)
    {
        foreach (var order in Orders)
            if (order.Site == site && order.Item == item) return order;

        return null;
    }

    /// <summary>
    /// The production lines of the bench at <paramref name="site"/>; empty for none.
    /// </summary>
    public IReadOnlyList<LineView> BenchOf(string site) => Benches.FirstOrDefault(b => b.Site == site)?.Lines ?? [];

    /// <summary>
    /// The skill the machine at <paramref name="site"/> uses; 0 for none.
    /// </summary>
    public int SkillOf(string site) => Stations.FirstOrDefault(s => s.Site == site).Stat;

    /// <summary>
    /// The kind of work of the machine at <paramref name="site"/>; null for one that makes nothing.
    /// </summary>
    public WorkKind? KindOf(string site)
    {
        foreach (var station in Stations)
            if (station.Site == site) return station.Kind;

        return null;
    }

    /// <summary>
    /// How many whole pieces of a recipe the bench at <paramref name="site"/> can make of what it can use now; null for one without materials.
    /// </summary>
    public int? Makes(string site, CraftOptionView option)
    {
        float? makes = null;
        for (int i = 0; i < Math.Min(option.Inputs.Count, option.IngredientRecords.Count); i++)
            if (PiecesOf(site, option, i) is { } pieces) makes = Math.Min(makes ?? float.MaxValue, pieces);

        return makes is { } least ? (int)Math.Min(least, 1e6f) : null;
    }

    /// <summary>
    /// For how many pieces of a recipe the bench at <paramref name="site"/> has the material <paramref name="input"/>; null when it takes none of it.
    /// </summary>
    public float? PiecesOf(string site, CraftOptionView option, int input) => option.Inputs[input].PerItem is > 0 and var each
        ? ((Materials.FirstOrDefault(m => m.Site == site)?.Has.GetValueOrDefault(option.IngredientRecords[input]) ?? 0) + BenchLines.Trifle) / each
        : null;

    /// <summary>
    /// The characters' levels in a skill; null when no machine uses it.
    /// </summary>
    public IReadOnlyDictionary<CharacterId, int>? LevelsIn(int stat) => Levels.FirstOrDefault(l => l.Stat == stat)?.Levels;
}

/// <summary>
/// <see cref="SetJobs"/> between a player's game and a server.
/// </summary>
sealed class SetJobsCodec : ICommandCodec<SetJobs>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetJobs command)
    {
        Wire.Write(writer, command.Character);
        writer.Write(command.Jobs.Count);
        foreach (var job in command.Jobs) Wire.Write(writer, job);
        writer.Write((byte)command.Setting);
        writer.Write(command.Value);
    }

    /// <inheritdoc/>
    public SetJobs Read(BinaryReader reader, long tick)
    {
        var character = Wire.ReadCharacter(reader);
        var jobs = Wire.ReadList(reader, Wire.ReadJob);

        return new(character, jobs, (JobSetting)reader.ReadByte(), reader.ReadInt32()) { Tick = tick };
    }
}

/// <summary>
/// <see cref="SetHome"/> between a player's game and a server.
/// </summary>
sealed class SetHomeCodec : ICommandCodec<SetHome>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetHome command)
    {
        Wire.Write(writer, command.Character);
        Wire.Write(writer, command.Home);
        writer.Write(command.Squad);
    }

    /// <inheritdoc/>
    public SetHome Read(BinaryReader reader, long tick) => new(Wire.ReadCharacter(reader), Wire.ReadText(reader), reader.ReadBoolean()) { Tick = tick };
}

/// <summary>
/// <see cref="SetPriority"/> between a player's game and a server.
/// </summary>
sealed class SetPriorityCodec : ICommandCodec<SetPriority>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetPriority command)
    {
        Wire.Write(writer, command.Character);
        writer.Write((byte)command.Kind);
        writer.Write((byte)command.Priority);
    }

    /// <inheritdoc/>
    public SetPriority Read(BinaryReader reader, long tick) =>
        new(Wire.ReadCharacter(reader), (WorkKind)reader.ReadByte(), reader.ReadByte()) { Tick = tick };
}

/// <summary>
/// <see cref="SetUpAll"/> between a player's game and a server.
/// </summary>
sealed class SetUpAllCodec : ICommandCodec<SetUpAll>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetUpAll command) { }

    /// <inheritdoc/>
    public SetUpAll Read(BinaryReader reader, long tick) => new() { Tick = tick };
}

/// <summary>
/// <see cref="SetKind"/> between a player's game and a server.
/// </summary>
sealed class SetKindCodec : ICommandCodec<SetKind>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetKind command)
    {
        writer.Write((byte)command.Kind);
        writer.Write((byte)command.Setting);
        writer.Write(command.Value);
    }

    /// <inheritdoc/>
    public SetKind Read(BinaryReader reader, long tick) =>
        new((WorkKind)reader.ReadByte(), (JobSetting)reader.ReadByte(), reader.ReadInt32()) { Tick = tick };
}

/// <summary>
/// <see cref="SetLine"/> between a player's game and a server.
/// </summary>
sealed class SetLineCodec : ICommandCodec<SetLine>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetLine command)
    {
        writer.Write(command.Site);
        writer.Write(command.Line.ToByteArray());
        writer.Write((byte)command.Change);
        writer.Write(command.Value);
        Wire.Write(writer, command.Worker);
    }

    /// <inheritdoc/>
    public SetLine Read(BinaryReader reader, long tick) =>
        new(reader.ReadString(), Wire.ReadGuid(reader), (LineChange)reader.ReadByte(), reader.ReadInt32()) { Worker = Wire.ReadCharacter(reader), Tick = tick };
}

/// <summary>
/// <see cref="PasteLines"/> between a player's game and a server.
/// </summary>
sealed class PasteLinesCodec : ICommandCodec<PasteLines>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, PasteLines command)
    {
        writer.Write(command.Site);
        writer.Write(command.Lines.Count);
        foreach (var line in command.Lines)
        {
            writer.Write(line.Id.ToByteArray());
            writer.Write(line.Recipe);
            writer.Write((byte)line.Mode);
            writer.Write(line.Amount);
            writer.Write(line.Min);
            writer.Write(line.Max);
            Wire.Write(writer, line.Worker);
            writer.Write(line.Paused);
            writer.Write(line.Name);
            writer.Write(line.Grade);
            writer.Write(line.ExactGrade);
        }
    }

    /// <inheritdoc/>
    public PasteLines Read(BinaryReader reader, long tick) => new(reader.ReadString(), Wire.ReadList(reader, ReadLine)) { Tick = tick };

    static LineCopy ReadLine(BinaryReader reader) =>
        new(Wire.ReadGuid(reader), reader.ReadString(), (MakeMode)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(),
            Wire.ReadCharacter(reader), reader.ReadBoolean(), reader.ReadString(), reader.ReadSByte(), reader.ReadBoolean());
}

/// <summary>
/// <see cref="SetChains"/> between a player's game and a server.
/// </summary>
sealed class SetChainsCodec : ICommandCodec<SetChains>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetChains command)
    {
        writer.Write(command.On);
        writer.Write(command.Base);
    }

    /// <inheritdoc/>
    public SetChains Read(BinaryReader reader, long tick) => new(reader.ReadBoolean(), reader.ReadString()) { Tick = tick };
}

/// <summary>
/// <see cref="SetRemoved"/> between a player's game and a server.
/// </summary>
sealed class SetRemovedCodec : ICommandCodec<SetRemoved>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, SetRemoved command)
    {
        writer.Write(command.Site);
        writer.Write(command.Removed);
    }

    /// <inheritdoc/>
    public SetRemoved Read(BinaryReader reader, long tick) => new(reader.ReadString(), reader.ReadBoolean()) { Tick = tick };
}

/// <summary>
/// <see cref="Free"/> between a player's game and a server.
/// </summary>
sealed class FreeCodec : ICommandCodec<Free>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, Free command) => Wire.Write(writer, command.Character);

    /// <inheritdoc/>
    public Free Read(BinaryReader reader, long tick) => new(Wire.ReadCharacter(reader)) { Tick = tick };
}

/// <summary>
/// <see cref="EditSet"/> between a player's game and a server.
/// </summary>
sealed class EditSetCodec : ICommandCodec<EditSet>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, EditSet command)
    {
        writer.Write(command.Set);
        writer.Write(command.Base);
        writer.Write((byte)command.Change);
        writer.Write(command.Value);
        writer.Write(command.Record);
    }

    /// <inheritdoc/>
    public EditSet Read(BinaryReader reader, long tick) =>
        new(reader.ReadInt32(), reader.ReadString(), (SetChange)reader.ReadByte(), reader.ReadInt32(), reader.ReadString()) { Tick = tick };
}

/// <summary>
/// <see cref="WorkersView"/> from a server to the players' games.
/// </summary>
sealed class WorkersViewCodec : ISnapshotExtraCodec<WorkersView>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, WorkersView view)
    {
        writer.Write(view.Workers.Count);
        foreach (var worker in view.Workers)
        {
            Wire.Write(writer, worker.Character);
            writer.Write(worker.Priorities);
            writer.Write(worker.Jobs.Count);
            foreach (var job in worker.Jobs)
            {
                Wire.Write(writer, job.Job);
                job.Rule.Write(writer);
                writer.Write((byte)job.Block);
                writer.Write(job.Stock);
            }

            writer.Write(worker.Doing is not null);
            if (worker.Doing is { } doing) Wire.Write(writer, doing);
            Wire.Write(writer, worker.Home);
            writer.Write(worker.OwnHome);
        }

        writer.Write(view.Kinds.Count);
        foreach (var kinds in view.Kinds)
        {
            writer.Write(kinds.Faction);
            writer.Write(kinds.Rules.Count);
            foreach (var rule in kinds.Rules) rule.Write(writer);
        }

        writer.Write(view.Orders.Count);
        foreach (var order in view.Orders)
        {
            writer.Write(order.Site);
            writer.Write(order.Item);
            writer.Write((byte)order.Mode);
            writer.Write(order.Amount);
            writer.Write(order.Have);
            writer.Write(order.Held);
            writer.Write(order.Paused);
            Write(writer, order.Limits);
        }

        writer.Write(view.Benches.Count);
        foreach (var bench in view.Benches)
        {
            writer.Write(bench.Site);
            writer.Write(bench.Lines.Count);
            foreach (var line in bench.Lines) Write(writer, line);
        }

        writer.Write(view.Stations.Count);
        foreach (var station in view.Stations)
        {
            writer.Write(station.Site);
            writer.Write(station.Stat);
            writer.Write((byte)station.Kind);
        }

        writer.Write(view.Levels.Count);
        foreach (var skill in view.Levels)
        {
            writer.Write(skill.Stat);
            writer.Write(skill.Levels.Count);
            foreach (var (character, level) in skill.Levels)
            {
                Wire.Write(writer, character);
                writer.Write(level);
            }
        }

        writer.Write(view.Materials.Count);
        foreach (var bench in view.Materials)
        {
            writer.Write(bench.Site);
            writer.Write(bench.Has.Count);
            foreach (var (item, amount) in bench.Has)
            {
                writer.Write(item);
                writer.Write(amount);
            }
        }

        writer.Write(view.Kept.Count);
        foreach (var kept in view.Kept)
        {
            writer.Write(kept.Site);
            writer.Write(kept.Items.Count);
            foreach (string item in kept.Items) writer.Write(item);
        }

        writer.Write(view.Chains.Count);
        foreach (var chain in view.Chains)
        {
            writer.Write(chain.Line.ToByteArray());
            writer.Write(chain.ForSite);
            writer.Write(chain.ForItem);
        }

        writer.Write(view.Chaining.Count);
        foreach (var chaining in view.Chaining)
        {
            writer.Write(chaining.Faction);
            writer.Write(chaining.Base);
        }

        writer.Write(view.Nodes.Count);
        foreach (var node in view.Nodes)
        {
            writer.Write(node.Site);
            writer.Write(node.Removed);
        }

        writer.Write(view.Sets is not null);
        if (view.Sets is null) return;

        writer.Write(view.Sets.Count);
        foreach (var set in view.Sets) Write(writer, set);
    }

    static void Write(BinaryWriter writer, SetView set)
    {
        writer.Write(set.Faction);
        writer.Write(set.Set);
        writer.Write(set.Base);
        writer.Write(set.Name);
        writer.Write(set.Mode);
        writer.Write(set.Amount);
        writer.Write(set.Best);
        writer.Write(set.High);
        writer.Write(set.Pieces.Count);
        foreach (var piece in set.Pieces)
        {
            writer.Write(piece.Slot);
            writer.Write(piece.SlotName);
            writer.Write(piece.Record);
            writer.Write(piece.Allowed.Count);
            foreach (string record in piece.Allowed) writer.Write(record);
            writer.Write((byte)piece.State);
            writer.Write(piece.Have);
            writer.Write(piece.Want);
            writer.Write(piece.Site);
            writer.Write(piece.Line.ToByteArray());
        }
    }

    static SetView ReadSet(BinaryReader reader) =>
        new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadString(), reader.ReadString(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean(), reader.ReadBoolean(), Wire.ReadList(reader, r =>
            new PieceView(r.ReadInt32(), r.ReadString(), r.ReadString(), Wire.ReadList(r, i => i.ReadString()), (PieceState)r.ReadByte(), r.ReadInt32(), r.ReadInt32(),
                r.ReadString(), Wire.ReadGuid(r))));

    /// <inheritdoc/>
    public WorkersView Read(BinaryReader reader)
    {
        var view = new WorkersView(Wire.ReadList(reader, ReadWorker), Wire.ReadList(reader, r => new KindsView(r.ReadInt32(), Wire.ReadList(r, JobRule.Read))),
            Wire.ReadList(reader, r => new OrderView(r.ReadString(), r.ReadString(), (MakeMode)r.ReadByte(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean(),
                r.ReadBoolean(), ReadLimits(r))),
            Wire.ReadList(reader, r => new BenchView(r.ReadString(), Wire.ReadList(r, ReadLine))),
            Wire.ReadList(reader, r => new StationView(r.ReadString(), r.ReadInt32(), (WorkKind)r.ReadByte())),
            Wire.ReadList(reader, ReadLevels), Wire.ReadList(reader, ReadMaterials), null,
            Wire.ReadList(reader, r => new KeptView(r.ReadString(), Wire.ReadList(r, i => i.ReadString()))),
            Wire.ReadList(reader, r => new ChainView(Wire.ReadGuid(r), r.ReadString(), r.ReadString())), Wire.ReadList(reader, r => new ChainingView(r.ReadInt32(), r.ReadString())))
        {
            Nodes = Wire.ReadList(reader, r => new NodeView(r.ReadString(), r.ReadBoolean())),
        };

        return reader.ReadBoolean() ? view with { Sets = Wire.ReadList(reader, ReadSet) } : view;
    }

    static MaterialsView ReadMaterials(BinaryReader reader)
    {
        string site = reader.ReadString();
        var has = new Dictionary<string, float>();
        foreach (var (item, amount) in Wire.ReadList(reader, r => (r.ReadString(), r.ReadSingle()))) has[item] = amount;

        return new(site, has);
    }

    static LevelsView ReadLevels(BinaryReader reader)
    {
        int stat = reader.ReadInt32();
        var levels = new Dictionary<CharacterId, int>();
        foreach (var (character, level) in Wire.ReadList(reader, r => (Wire.ReadCharacter(r), r.ReadInt32()))) levels[character] = level;

        return new(stat, levels);
    }

    static void Write(BinaryWriter writer, LineView line)
    {
        writer.Write(line.Id.ToByteArray());
        writer.Write(line.Recipe);
        writer.Write((byte)line.Mode);
        writer.Write(line.Amount);
        writer.Write(line.Have);
        writer.Write((byte)line.State);
        writer.Write((sbyte)line.Missing);
        Write(writer, line.Limits);
    }

    static void Write(BinaryWriter writer, LimitsView limits)
    {
        writer.Write((byte)limits.Min);
        writer.Write((byte)limits.Max);
        Wire.Write(writer, limits.Worker);
        writer.Write(limits.Gone);
    }

    static LimitsView ReadLimits(BinaryReader reader) => new(reader.ReadByte(), reader.ReadByte(), Wire.ReadCharacter(reader), reader.ReadBoolean());

    static LineView ReadLine(BinaryReader reader) =>
        new(Wire.ReadGuid(reader), reader.ReadString(), (MakeMode)reader.ReadByte(), reader.ReadInt32(), reader.ReadInt32(),
            (LineState)reader.ReadByte(), reader.ReadSByte(), ReadLimits(reader));

    static WorkerView ReadWorker(BinaryReader reader)
    {
        var character = Wire.ReadCharacter(reader);
        byte[] priorities = reader.ReadBytes(WorkKinds.Count);
        if (priorities.Length != WorkKinds.Count) throw new EndOfStreamException();

        return new(character, priorities,
            Wire.ReadList(reader, r => new JobView(Wire.ReadJob(r), JobRule.Read(r), (JobBlock)r.ReadByte(), r.ReadInt32())),
            reader.ReadBoolean() ? Wire.ReadJob(reader) : null, Wire.ReadText(reader), reader.ReadBoolean());
    }
}

/// <summary>
/// The parts the codecs share.
/// </summary>
static class Wire
{
    /// <summary>
    /// The longest list read from another machine.
    /// </summary>
    const int MaxList = 4096;

    public static void Write(BinaryWriter writer, CharacterId id)
    {
        writer.Write(id.Slot);
        writer.Write(id.Generation);
    }

    public static CharacterId ReadCharacter(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32());

    public static Guid ReadGuid(BinaryReader reader) => reader.ReadBytes(16) is { Length: 16 } id ? new(id) : throw new EndOfStreamException();

    public static void Write(BinaryWriter writer, JobRef job)
    {
        writer.Write((int)job.Type);
        writer.Write(job.Site);
        Write(writer, job.Target);
    }

    public static JobRef ReadJob(BinaryReader reader) => new((TaskType)reader.ReadInt32(), reader.ReadString(), ReadCharacter(reader));

    /// <summary>
    /// A text that may be missing.
    /// </summary>
    public static void Write(BinaryWriter writer, string? text)
    {
        writer.Write(text is not null);
        if (text is not null) writer.Write(text);
    }

    public static string? ReadText(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    public static IReadOnlyList<T> ReadList<T>(BinaryReader reader, Func<BinaryReader, T> read)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > MaxList) throw new InvalidDataException($"a list of {count}");

        var list = new List<T>(count);
        for (int i = 0; i < count; i++) list.Add(read(reader));

        return list;
    }
}
