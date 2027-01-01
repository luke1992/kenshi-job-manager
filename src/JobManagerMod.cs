using Meitou.Modding;
using Meitou.Simulation;

namespace JobManager;

/// <summary>
/// The mod's entry point.
/// </summary>
public sealed class JobManagerMod : IMod
{
    /// <inheritdoc/>
    public void Initialize(ModContext context)
    {
        context.AddSystem("bases", _ => new ColonyWindow.BasesSystem(), SystemAnchor.End);
        context.RegisterSnapshotExtra("bases", new ColonyWindow.BasesViewCodec());
        context.AddSystem("jobs", _ => new JobSystem(), SystemAnchor.End);
        context.AddSystem("crew", _ => new CrewSystem(), SystemAnchor.End);
        context.RegisterCommand("set-jobs", new SetJobsCodec(), (world, command) => Seats.May(world, command, command.Character));
        context.RegisterCommand("set-home", new SetHomeCodec(), (world, command) => Seats.May(world, command, command.Character));
        context.RegisterCommand("set-priority", new SetPriorityCodec(), (world, command) => Seats.May(world, command, command.Character));
        context.RegisterCommand("set-kind", new SetKindCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("set-up-all", new SetUpAllCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("set-line", new SetLineCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("paste-lines", new PasteLinesCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("edit-set", new EditSetCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("set-chains", new SetChainsCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("set-removed", new SetRemovedCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("free", new FreeCodec(), (world, command) => Seats.May(world, command, command.Character));
        ReservedJob.Hide(context.Harmony);
        ProductionCount.Watch(context.Harmony);
        HaulClaims.Watch(context.Harmony);
        StockpileGuard.Watch(context.Harmony);
        LootRange.Watch(context.Harmony);
        context.RegisterSnapshotExtra("workers", new WorkersViewCodec());
        context.RegisterSnapshotExtra("crew", new CrewViewCodec());

        var production = new ProductionTab(context);
        var priorities = new PriorityWindow(context);
        priorities.Register();
        new JobWindow(context, priorities).Register();
        ProductionTab.Replace(context.Harmony, production);
        production.Register(context);
        context.AddUi(new MachinePanel(context, production));
    }
}
