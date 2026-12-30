using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// On a selected machine's panel, a button that opens its production lines. The Faithful interface has no such screen: there a machine that makes
/// one thing gets a button for the mode and, with one set, a bar with the count and - and + buttons; a bench has the game's crafting tab.
/// </summary>
sealed class MachinePanel(ModContext context, ProductionTab production) : IUiExtension
{
    /// <inheritdoc/>
    public string Id => "job.manager.machine";

    /// <inheritdoc/>
    public void Register(UiRegistration registration)
    {
        registration.AddBuildingActions(Buttons);
        registration.AddBuildingRows(Bars);
    }

    IEnumerable<UiBuildingAction> Buttons(UiBuildingContext panel)
    {
        if (Machine(panel) is not { } machine) return [];
        if (context.MeitouUi.Active) return [new(Text.Of("Production"), Text.Of("What this machine makes, and how much"), () => Open(machine.Site))];
        if (machine is not { Craft: null, Output: { } made }) return [];

        var (caption, next) = OrderOf(panel, made)?.Mode switch
        {
            MakeMode.Stock => (Text.Of("Make: until in stock"), MakeMode.Amount),
            MakeMode.Amount => (Text.Of("Make: a set amount"), MakeMode.Unlimited),
            _ => (Text.Of("Make: infinite"), MakeMode.Stock),
        };

        return [new(caption, Text.Of("Click to change: infinite, until in stock, a set amount"), () => Send(panel, LineChange.Mode, (int)next))];
    }

    void Open(string site)
    {
        production.Choose(site);
        context.Interface.OpenScreen(ModScreen.Overview, new(Tab: ProductionTab.Tab));
    }

    IEnumerable<UiBuildingRow> Bars(UiBuildingContext panel)
    {
        if (Machine(panel) is not { Craft: null, Output: { } made } || OrderOf(panel, made) is not { Amount: > 0 } order) return [];

        bool stock = order.Mode == MakeMode.Stock;
        string name = stock ? Text.Of("{1} in stock", made.Name) : Text.Of("{1} made", made.Name);
        string tooltip = stock ? Text.Of("Stops while the outpost has this many, in storage, in machines or on their way. Shift: 10 at a time")
            : Text.Of("Stops once this many are made. Shift: 10 at a time");

        return [new(name, (float)order.Have / order.Amount, $"{order.Have}/{order.Amount}", tooltip) { Step = by => Send(panel, LineChange.Step, by) }];
    }

    /// <summary>
    /// The player's machine on the panel that makes something; null for another building.
    /// </summary>
    static MachineSnapshot? Machine(UiBuildingContext panel) =>
        panel.Building is { Owned: true, SiteId: { } site }
            ? panel.Snapshot.Machines.FirstOrDefault(m => m.Site == site && !m.IsStorage && (m.Craft is not null || m.Output is not null))
            : null;

    static OrderView? OrderOf(UiBuildingContext panel, MachineSlotView made) =>
        panel.Snapshot.Extra<WorkersView>()?.OrderOf(panel.Building.SiteId!, made.Item);

    static void Send(UiBuildingContext panel, LineChange change, int value) =>
        panel.Enqueue(new SetLine(panel.Building.SiteId!, Guid.Empty, change, value) { Tick = panel.Tick });
}
