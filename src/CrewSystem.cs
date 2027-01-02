using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Network;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// How a kind of work stands for a character: ready, or what keeps it from it. Of several causes the last here is shown, as the closest to being ready.
/// </summary>
public enum WorkState : byte
{
    NoStation,
    Limits,
    Staffed,
    Trained,
    Nothing,
    Held,
    TooFar,
    NoRoom,
    Stuck,
    Ready,
}

/// <summary>
/// A kind of work a character has a priority on: how it stands, the building it is about, empty for none, and for <see cref="WorkState.Stuck"/> the
/// game's cause.
/// </summary>
public readonly record struct WorkView(WorkKind Kind, WorkState State, string Site, JobStuck Stuck);

/// <summary>
/// What a character is on: the job of its list it runs, null for none, whether the priorities gave it, whether it follows an order instead, and
/// its work by priority, first to last, and what it is stuck on.
/// </summary>
public sealed record CrewMember(CharacterId Character, JobRef? Running, bool ByPriority, bool Ordered, IReadOnlyList<WorkView> Work, StuckOn Stuck);

/// <summary>
/// The characters of all player factions.
/// </summary>
public sealed record CrewView(IReadOnlyList<CrewMember> Members)
{
    /// <summary>
    /// What <paramref name="character"/> is on; null when it is not known yet.
    /// </summary>
    public CrewMember? Of(CharacterId character) => Members.FirstOrDefault(m => m.Character == character);
}

/// <summary>
/// Finds out for the crew page what everyone is on and what keeps them from their work. It only looks.
/// </summary>
sealed class CrewSystem : IPausedCommandHandler, ISnapshotSource
{
    /// <summary>
    /// Ticks between two looks at what everyone is on.
    /// </summary>
    const int LookEvery = 15;

    /// <summary>
    /// The ticks in which the work of everyone is looked at once, one character at a time: three seconds of game time.
    /// </summary>
    const int Round = 90;

    /// <summary>
    /// The work by priority of each character as last looked at: one character at a time, since it asks about every machine.
    /// </summary>
    readonly Dictionary<CharacterId, IReadOnlyList<WorkView>> _work = [];

    /// <summary>
    /// Tells who is stuck, and what each is stuck on as last looked at.
    /// </summary>
    public StuckWatch Watch { get; } = new();
    readonly Dictionary<CharacterId, StuckOn> _stuck = [];

    public StuckOn StuckOf(CharacterId character) => _stuck.GetValueOrDefault(character);

    int _next, _wait;
    CrewView? _view;

    /// <inheritdoc/>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (world.SystemOf<JobSystem>() is not { } jobs) return;

        foreach (var command in commands)
        {
            if (command is SetPriority set) _work.Remove(set.Character);
            else if (command is SetUpAll or SetKind) _work.Clear();
        }

        var crew = Crew(world);
        if (crew.Count == 0) return;

        bool turn = --_wait <= 0;
        if (turn) (_next, _wait) = ((_next + 1) % crew.Count, Round / crew.Count);
        for (int i = 0; i < crew.Count; i++)
            if (turn && i == _next || !_work.ContainsKey(crew[i].Id)) _work[crew[i].Id] = jobs.Explain(world, crew[i].Slot, crew[i].Cold);

        if (world.Tick % LookEvery == 0)
            foreach (var (id, slot, cold) in crew) _stuck[id] = Watch.Look(world, id, slot, cold, _work[id]);
        foreach (var command in commands)
            if (command is Free free) _stuck.Remove(free.Character);

        if (_view is null || GivenOrders.Any(commands) || world.Tick % LookEvery == 0) _view = new([.. crew.Select(c => Member(c.Id, c.Cold))]);
    }

    /// <inheritdoc/>
    public object? Publish(World world) => _view;

    static List<(CharacterId Id, int Slot, CharacterCold Cold)> Crew(World world)
    {
        var crew = new List<(CharacterId, int, CharacterCold)>();
        for (int slot = 0; slot < world.Characters.HighWater; slot++)
            if (world.Characters.Cold(slot) is { IsPlayer: true, DiedTick: < 0 } cold && world.Players.OfCharacter(cold) is not null && !SquadRegistry.IsAnimal(cold))
                crew.Add((world.Characters.IdOf(slot), slot, cold));

        return crew;
    }

    CrewMember Member(CharacterId id, CharacterCold cold)
    {
        var job = cold.Running is { Source: TaskSource.Job, Implicit: false } run && run.Job >= 0 && run.Job < cold.Jobs.Count ? cold.Jobs[run.Job] : null;

        return new(id, job is null ? null : JobRef.Of(job), job is not null && ReservedJob.RoleOf(job) is not null, cold.Running is { Source: TaskSource.Order }, _work[id], _stuck.GetValueOrDefault(id));
    }
}

/// <summary>
/// <see cref="CrewView"/> between a server and a player's game.
/// </summary>
sealed class CrewViewCodec : ISnapshotExtraCodec<CrewView>
{
    /// <inheritdoc/>
    public void Write(BinaryWriter writer, CrewView view)
    {
        writer.Write(view.Members.Count);
        foreach (var member in view.Members)
        {
            Wire.Write(writer, member.Character);
            writer.Write(member.Running is not null);
            if (member.Running is { } job) Wire.Write(writer, job);
            writer.Write(member.ByPriority);
            writer.Write(member.Ordered);
            writer.Write(member.Work.Count);
            foreach (var work in member.Work)
            {
                writer.Write((byte)work.Kind);
                writer.Write((byte)work.State);
                writer.Write(work.Site);
                writer.Write((byte)work.Stuck.Kind);
                writer.Write(work.Stuck.Item ?? "");
            }

            writer.Write((byte)member.Stuck);
        }
    }

    /// <inheritdoc/>
    public CrewView Read(BinaryReader reader) => new(Wire.ReadList(reader, r =>
        new CrewMember(Wire.ReadCharacter(r), r.ReadBoolean() ? Wire.ReadJob(r) : null, r.ReadBoolean(), r.ReadBoolean(), Wire.ReadList(r, ReadWork), (StuckOn)r.ReadByte())));

    static WorkView ReadWork(BinaryReader reader) =>
        new((WorkKind)reader.ReadByte(), (WorkState)reader.ReadByte(), reader.ReadString(),
            new((JobStuckKind)reader.ReadByte(), reader.ReadString() is { Length: > 0 } item ? item : null));
}
