using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The production of whole sets in the Meitou interface, on the Production screen beside the machines: every loadout of the Loadout Manager mod, how
/// many of it are made, and how each piece stands. Only with that mod.
/// </summary>
sealed class SetScreen(ModContext context, Action<string> showMachine)
{
    /// <summary>
    /// Keeps the ids of this screen's widgets apart from the game's and the other pages'.
    /// </summary>
    const uint Scope = 0x4A4D_3000u;

    static readonly ulong ScrollId = KitMotion.Id(Scope + 1);

    /// <summary>
    /// The height of a set's card and of its line of buttons, and the widest a piece gets, at scale 1.
    /// </summary>
    const float CardHeight = 158f, LineHeight = 26f, PieceWidth = 150f;

    static readonly string[] Modes = ["Off", "Make", "In stock", "Infinite"];
    static readonly int[] ModeValues = [EditSet.Off, (int)MakeMode.Amount, (int)MakeMode.Stock, (int)MakeMode.Unlimited];

    static readonly string[] Priorities = ["Low", "High"];

    /// <summary>
    /// The items as the inventory shows them, by record; null for one the data does not have.
    /// </summary>
    readonly Dictionary<string, InventoryItemView?> _items = new(StringComparer.Ordinal);

    /// <summary>
    /// The viewer's sets in the base shown, or those for whatever base can while all are shown; null without the mod they come from.
    /// </summary>
    public static SetView[]? SetsOf(PlayerInterface player) =>
        player.Session.CurrentSnapshot.Extra<WorkersView>()?.Sets?.Where(s => s.Faction == player.Viewer.Faction && s.Base == ColonyWindow.Colony.Base).ToArray();

    /// <summary>
    /// Draws the screen.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, SetView[] sets, UiRect r, float s)
    {
        float head = 22f * s;
        string shown = ColonyWindow.Colony.Base;
        int others = player.Session.CurrentSnapshot.Extra<WorkersView>()?.Sets?.Count(o => o.Faction == player.Viewer.Faction && o.Base != shown && o.Mode != EditSet.Off) ?? 0;
        string about = ColonyWindow.Colony.All(player).Count < 2 ? Text.Of("Whole loadouts to make. Each piece gets a line in the queue of a bench that can make it")
            : shown.Length == 0 ? Text.Of("Whole loadouts to make, each piece in whatever base can. Choose a base above to have all of it made there")
            : Text.Of("Whole loadouts to make in this base");
        if (others > 0) about = Text.Of(shown.Length == 0 ? "{1}. {2} more are made in single bases" : "{1}. {2} more are made elsewhere or in all bases", about, others);
        KitParts.DrawText(canvas, about, r with { Height = head }, 2f * s, 12f * s,
            canvas.Tokens.GreyedBright);
        var well = r with { Y = r.Y + head + 4f * s, Height = MathF.Max(0, r.Height - head - 4f * s) };
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        if (sets.Length == 0) canvas.DrawCenteredText(Text.Of("No loadouts yet. Make them in the Loadouts tab"), well, 13f * s, canvas.Tokens.GreyedBright);
        KitParts.DrawList(canvas, ScrollId, well, sets.Length, CardHeight * s, 6f * s, s, (i, row) => DrawSet(canvas, player, sets[i], row, s));
    }

    void DrawSet(KitCanvas canvas, PlayerInterface player, SetView set, UiRect r, float s)
    {
        bool on = set.Mode != EditSet.Off;
        string key = set.Set.ToString();
        void Send(SetChange change, int value, string record = "") => player.Say(new EditSet(set.Set, set.Base, change, value, record) { Tick = player.Session.CommandTick });

        canvas.Renderer.Rect(r, UiTokens.Rgba(38, 32, 26, 0.9f), 3f * s, on ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft, 1f);
        float y = r.Y + 7f * s, h = LineHeight * s, x = r.X + 10f * s;
        KitParts.DrawText(canvas, set.Name, new(x, y, 190f * s, h), 0, 14f * s, canvas.Tokens.PaperLight);
        x += 200f * s;
        if (set.Pieces.Count == 0)
        {
            KitParts.DrawText(canvas, Text.Of("This loadout allows no items yet"), new(x, y, r.X + r.Width - x, h), 0, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        int at = Array.IndexOf(ModeValues, set.Mode), mode = canvas.SegmentedSwitch(KitMotion.Id(Scope + 2, key), new(x, y, 310f * s, h), Modes, at);
        if (mode != at) Send(SetChange.Mode, ModeValues[mode]);
        x += 320f * s;
        if (set.Mode != (int)MakeMode.Unlimited)
        {
            int by = canvas.StepperPill(KitMotion.Id(Scope + 3, key), new(x, y, 130f * s, h), set.Amount == 1 ? Text.Of("1 set") : Text.Of("{1} sets", set.Amount), set.Amount > 1, true,
                Text.Of("Shift: 10 at a time"), false);
            if (by != 0) Send(SetChange.Step, canvas.Input.ShiftHeld ? by * 10 : by);
        }

        x += 142f * s;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 6, key), new(x, y, 104f * s, h), Text.Of("Best crafter"), selected: set.Best, fontSize: 11.5f, uppercase: false,
            tooltip: Text.Of("Gives each piece to the character with the highest skill at its bench, those who work there first"))) Send(SetChange.Best, 0);
        x += 114f * s;
        KitParts.DrawText(canvas, Text.Of("Priority"), new(x, y, 54f * s, h), 0, 12f * s, canvas.Tokens.PaperLight);
        x += 54f * s;
        int high = canvas.SegmentedSwitch(KitMotion.Id(Scope + 7, key), new(x, y, 124f * s, h), Priorities, set.High ? 1 : 0);
        if (high != (set.High ? 1 : 0)) Send(SetChange.High, high);
        if (canvas.Input.Hovers(new(x, y, 124f * s, h))) canvas.Input.SetTooltip(new(x, y, 124f * s, h), Text.Of("High: at the top of the benches' queues. Low: at the end"));

        if (on) canvas.DrawRightText(Standing(set), new(r.X, y, r.Width - 10f * s, h), 12f * s, canvas.Tokens.BrassLight);

        float width = MathF.Min(PieceWidth * s, (r.Width - 14f * s) / set.Pieces.Count);
        for (int i = 0; i < set.Pieces.Count; i++)
        {
            var piece = set.Pieces[i];
            DrawPiece(canvas, player, set, piece, new(r.X + 8f * s + i * width, y + h + 8f * s, width - 6f * s, r.Y + r.Height - y - h - 14f * s), s,
                record => Send(SetChange.Piece, piece.Slot, record));
        }
    }

    /// <summary>
    /// How many whole sets there are of the pieces that can be made.
    /// </summary>
    static string Standing(SetView set)
    {
        var made = set.Pieces.Where(p => p.State == PieceState.Placed).ToArray();
        if (made.Length == 0) return Text.Of("Nothing can be made");

        int whole = made.Min(p => p.Have);

        return set.Mode switch
        {
            (int)MakeMode.Amount => Text.Of("{1} of {2} made", whole, set.Amount),
            (int)MakeMode.Stock => Text.Of("{1} of {2} in stock", whole, set.Amount),
            _ => Text.Of("{1} in stock", whole),
        };
    }

    void DrawPiece(KitCanvas canvas, PlayerInterface player, SetView set, PieceView piece, UiRect r, float s, Action<string> choose)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var machine = piece.State == PieceState.Placed ? snapshot.Machines.FirstOrDefault(m => m.Site == piece.Site) : null;
        var line = snapshot.Extra<WorkersView>()?.BenchOf(piece.Site).FirstOrDefault(l => l.Id == piece.Line) ?? default;
        var option = machine is null ? null : snapshot.Crafts.GetValueOrDefault(piece.Site)?.FirstOrDefault(o => o.Key == line.Recipe);
        string key = set.Set + "/" + piece.Slot;

        canvas.Renderer.Rect(r, UiTokens.Rgba(22, 18, 14, 0.8f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
        KitParts.DrawText(canvas, piece.SlotName, new(r.X, r.Y + 2f * s, r.Width, 15f * s), 6f * s, 10.5f * s, canvas.Tokens.GreyedBright);

        var icon = new UiRect(r.X + 6f * s, r.Y + 19f * s, 44f * s, 26f * s);
        var item = option?.Product ?? ItemOf(piece.Record);
        if (item is not null && piece.State != PieceState.Skipped
            && MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, item.Material, item.Colour, icon)) canvas.Input.SetItemTooltip(icon, item.Name, item);
        if (piece.State == PieceState.Placed)
        {
            string count = piece.Want > 0 ? Text.Of("{1}/{2}", piece.Have, piece.Want) : piece.Have.ToString();
            canvas.DrawRightText(count, new(r.X, icon.Y, r.Width - 7f * s, icon.Height), 13f * s, canvas.Tokens.PaperLight);
        }

        string[] names = [.. piece.Allowed.Select(record => ItemOf(record)?.Name ?? record), Text.Of("Not made")];
        int at = piece.State == PieceState.Skipped ? names.Length - 1 : Math.Max(0, piece.Allowed.ToList().IndexOf(piece.Record));
        canvas.Dropdown(KitMotion.Id(Scope + 4, key), new(r.X + 4f * s, r.Y + 48f * s, r.Width - 8f * s, 22f * s), names, at,
            pick => choose(pick < piece.Allowed.Count ? piece.Allowed[pick] : ""), tooltip: Text.Of("Which of the allowed items is made"));

        var (says, colour) = StateOf(canvas, piece, machine, line, option, snapshot.Extra<WorkersView>());
        var foot = new UiRect(r.X, r.Y + 73f * s, r.Width, 17f * s);
        if (machine is not null)
        {
            var (_, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(Scope + 5, key), foot, Text.Of("{1}. Click to see the queue of {2}", says, player.Production.StationName(machine)));
            if (canvas.Input.Hovers(foot)) colour = canvas.Tokens.PaperLight;
            if (clicked) showMachine(piece.Site);
        }
        else if (canvas.Input.Hovers(foot)) canvas.Input.SetTooltip(foot, says);

        if (machine is not null && !line.Limits.Worker.IsNone && snapshot.Characters.FirstOrDefault(c => c.Id == line.Limits.Worker) is { } worker)
        {
            int stat = snapshot.Extra<WorkersView>()?.SkillOf(piece.Site) ?? 0;
            string level = snapshot.Extra<WorkersView>()?.LevelsIn(stat)?.TryGetValue(worker.Id, out int skill) == true ? Text.Of("{1} ({2})", worker.Name, skill) : worker.Name;
            KitParts.DrawText(canvas, level, foot with { Y = foot.Y + 15f * s, Width = r.Width - 4f * s }, 6f * s, 10.5f * s, canvas.Tokens.BrassLight);
        }

        KitParts.DrawText(canvas, says, foot with { Width = r.Width - 4f * s }, 6f * s, 10.5f * s, colour);
    }

    static (string Text, Vector4 Colour) StateOf(KitCanvas canvas, PieceView piece, MachineSnapshot? machine, LineView line, CraftOptionView? option, WorkersView? view)
    {
        switch (piece.State)
        {
            case PieceState.Skipped: return ("", canvas.Tokens.GreyedBright);
            case PieceState.NoBench: return (Text.Of("No bench can make it"), canvas.Tokens.BadBright);
            case PieceState.QueueFull: return (Text.Of("Bench queues are full"), canvas.Tokens.BadBright);
            case PieceState.Ready: return (Text.Of("Can be made"), canvas.Tokens.GreyedBright);
        }

        if (machine is null || line.Recipe is null) return ("", canvas.Tokens.GreyedBright);

        var (text, stand) = ProductionTab.StateOf(machine, line, option, view);

        // Sets without end stop each piece while the others catch up.
        if (line.State == LineState.Enough && piece.Want == 0) text = Text.Of("Waiting for the others");

        return (text, ProductionTab.ColourOf(canvas, stand));
    }

    InventoryItemView? ItemOf(string record)
    {
        if (_items.TryGetValue(record, out var known)) return known;

        return _items[record] = context.Population.Items.Create(record) is { } item ? InventoryItemView.Of(0, item) : null;
    }
}
