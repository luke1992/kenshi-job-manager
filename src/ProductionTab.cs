using System.Numerics;
using HarmonyLib;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Editor;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The Production screen, in place of the overview's Crafting tab in the Meitou interface: every machine of the player's that makes something, and
/// the chosen one's production lines. The Faithful interface keeps the original's tab.
/// </summary>
sealed class ProductionTab
{
    /// <summary>
    /// The overview's tab this screen replaces.
    /// </summary>
    public const int Tab = 3;

    /// <summary>
    /// Keeps the ids of this screen's widgets apart from the game's.
    /// </summary>
    const uint Scope = 0x4A4D_0000u;

    static readonly ulong MachineSearchId = KitMotion.Id(Scope + 1);
    static readonly ulong MachineScrollId = KitMotion.Id(Scope + 2);
    static readonly ulong LineScrollId = KitMotion.Id(Scope + 3);
    static readonly ulong RecipeSearchId = KitMotion.Id(Scope + 4);
    static readonly ulong RecipeScrollId = KitMotion.Id(Scope + 5);

    static readonly string[] Modes = ["Infinite", "In stock", "Make"];

    /// <summary>
    /// The screen the game's tab draws; null before the mod started.
    /// </summary>
    static ProductionTab? s_shown;

    string _machineSearch = "";
    string _recipeSearch = "";

    /// <summary>
    /// The machine chosen, by its building.
    /// </summary>
    string? _site;

    /// <summary>
    /// The bench the game had chosen last: another one means the player opened the tab from that bench's window.
    /// </summary>
    string? _gameChoice;

    #region In the game's place

    /// <summary>
    /// Draws <paramref name="screen"/> where the game draws its Crafting tab.
    /// </summary>
    public static void Replace(Harmony harmony, ProductionTab screen)
    {
        s_shown = screen;
        Patch(harmony, nameof(OverviewCraftTab.Draw), nameof(DrawInstead));
        Patch(harmony, nameof(OverviewCraftTab.Deactivate), nameof(Leave));
    }

    static void Patch(Harmony harmony, string name, string prefix)
    {
        var method = AccessTools.Method(typeof(OverviewCraftTab), name) ?? throw new MissingMethodException(nameof(OverviewCraftTab), name);
        harmony.Patch(method, new HarmonyMethod(typeof(ProductionTab), prefix));
    }

    static bool DrawInstead(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        s_shown!.Draw(canvas, player, r, s);

        return false;
    }

    static void Leave(KitCanvas canvas)
    {
        if (canvas.Input.EditingId == MachineSearchId || canvas.Input.EditingId == RecipeSearchId) canvas.Input.CancelEdit();
    }

    /// <summary>
    /// Shows the machine of <paramref name="site"/> the next time the screen is drawn.
    /// </summary>
    public void Choose(string site) => _site = site;

    #endregion

    #region Drawing

    void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var production = player.Production;
        if (production.CraftStation != _gameChoice)
        {
            _gameChoice = production.CraftStation;
            if (_gameChoice is not null) _site = _gameChoice;
        }

        var machines = Machines(player);
        var chosen = machines.Find(m => m.Site == _site) ?? machines.FirstOrDefault();
        if (chosen?.Site != _site)
        {
            _site = chosen?.Site;
            canvas.Input.SetScroll(LineScrollId, 0);
        }

        float gap = 10f * s;
        float left = MathF.Round(r.Width * 0.27f);
        DrawMachines(canvas, player, machines, new(r.X, r.Y, left, r.Height), s);

        var right = new UiRect(r.X + left + gap, r.Y, r.Width - left - gap, r.Height);
        if (chosen is null)
        {
            canvas.DrawCenteredText(Text.Of("No machines"), right, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        var options = chosen.Craft is null ? [] : player.Session.CurrentSnapshot.Crafts.GetValueOrDefault(chosen.Site) ?? [];
        float lines = chosen.Craft is null ? right.Height : MathF.Round(right.Height * 0.58f);
        DrawLines(canvas, player, chosen, options, new(right.X, right.Y, right.Width, lines), s);
        if (chosen.Craft is not null)
            DrawRecipes(canvas, player, chosen, options, new(right.X, right.Y + lines + gap, right.Width, right.Height - lines - gap), s);
    }

    /// <summary>
    /// The player's finished machines that make something, by type: the kind of work, then the skill, then machines of the same building together.
    /// </summary>
    static List<MachineSnapshot> Machines(PlayerInterface player)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var owned = snapshot.Buildings.Where(b => b.Complete && b.Owner == player.Viewer.Faction).Select(b => b.Id).ToHashSet(StringComparer.Ordinal);

        var stations = snapshot.Extra<WorkersView>()?.Stations.ToDictionary(s => s.Site) ?? [];

        return [.. snapshot.Machines.Where(m => !m.IsStorage && (m.Craft is not null || m.Output is not null) && owned.Contains(m.Site))
            .Select(m => (Machine: m, Name: player.Production.StationName(m), Station: stations.GetValueOrDefault(m.Site)))
            .GroupBy(m => (m.Machine.Record, m.Station.Kind, m.Station.Stat))
            .OrderBy(g => Array.IndexOf(WorkKinds.Order, g.Key.Kind)).ThenBy(g => g.Key.Stat)
            .ThenBy(g => g.Select(m => m.Name).Min(StringComparer.CurrentCultureIgnoreCase), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Key.Record, StringComparer.Ordinal)
            .SelectMany(g => g.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.Machine.Site, StringComparer.Ordinal))
            .Select(m => m.Machine)];
    }

    #endregion

    #region Machines

    void DrawMachines(KitCanvas canvas, PlayerInterface player, List<MachineSnapshot> machines, UiRect r, float s)
    {
        var well = Searched(canvas, Text.Of("Machines"), MachineSearchId, MachineScrollId, ref _machineSearch, r, s);
        var rows = new List<(string? Header, MachineSnapshot? Machine)>();
        foreach (var group in Groups(player, machines))
        {
            rows.Add((Text.Of("{1} ({2})", group.Name ?? Text.Of("Elsewhere"), group.Stations.Count), null));
            foreach (var machine in group.Stations) rows.Add((null, machine));
        }

        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        DrawList(canvas, MachineScrollId, well, rows.Count, 30f * s, 4f * s, s, (i, row) =>
        {
            if (rows[i].Machine is not { } machine)
            {
                DrawText(canvas, rows[i].Header!, row, 4f * s, 12f * s, canvas.Tokens.BrassLight);
                return;
            }

            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 6, machine.Site), row, selected: machine.Site == _site);
            var (mark, colour) = MarkOf(canvas, machine, view);
            float width = canvas.Renderer.MeasureText(mark, 10.5f * s);
            canvas.DrawRightText(mark, new(face.X, face.Y, face.Width - 7f * s, face.Height), 10.5f * s, colour);
            DrawText(canvas, player.Production.StationName(machine), new(face.X, face.Y, face.Width - width - 12f * s, face.Height), 8f * s, 12f * s, ink);
            if (!clicked) return;

            _site = machine.Site;
            canvas.Input.SetScroll(LineScrollId, 0);
        });
    }

    /// <summary>
    /// The machines by outpost, the one the player is at first.
    /// </summary>
    List<CraftStationGroup> Groups(PlayerInterface player, List<MachineSnapshot> machines)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var places = snapshot.Buildings.ToDictionary(b => b.Id, b => b.Position, StringComparer.Ordinal);

        int TownOf(string site)
        {
            var at = places[site];
            return snapshot.Outposts.Where(t => Vector3.DistanceSquared(t.Position, at) <= t.Radius * t.Radius)
                .OrderBy(t => Vector3.DistanceSquared(t.Position, at)).FirstOrDefault()?.Number ?? 0;
        }

        return CraftStationGroups.Of(machines, player.Production.StationName, TownOf, n => snapshot.Outposts.FirstOrDefault(t => t.Number == n)?.Name,
            player.TownPanel.ActiveTown()?.Number ?? 0, _machineSearch);
    }

    /// <summary>
    /// How a machine stands, for the list.
    /// </summary>
    static (string Text, Vector4 Colour) MarkOf(KitCanvas canvas, MachineSnapshot machine, WorkersView? view)
    {
        if (machine.Craft is null) return StateOf(canvas, machine, view?.OrderOf(machine.Site, machine.Output!.Value.Item));

        var lines = view?.BenchOf(machine.Site) ?? [];
        foreach (var line in lines)
            if (line.State == LineState.Next) return StateOf(canvas, machine, line, null);

        return lines.Count == 0 ? (Text.Of("Nothing to make"), canvas.Tokens.GreyedBright)
            : lines.Any(l => l.State == LineState.NoWorker) ? (Text.Of("No suitable worker"), canvas.Tokens.BadBright)
            : lines.Any(l => l.State == LineState.Missing) ? (Text.Of("No materials"), canvas.Tokens.BadBright)
            : (Text.Of("Done"), canvas.Tokens.GreyedBright);
    }

    #endregion

    #region Lines

    void DrawLines(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        float head = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Text.Of("Production: {1}", player.Production.StationName(machine)), new(r.X, r.Y, r.Width, head), s);
        var well = new UiRect(r.X, r.Y + head + 5f * s, r.Width, r.Height - head - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);

        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        if (machine.Craft is not { } craft)
        {
            var made = machine.Output!.Value;
            var order = view?.OrderOf(machine.Site, made.Item);
            var only = new LineView(Guid.Empty, made.Item, order?.Mode ?? MakeMode.Unlimited, order?.Amount ?? 0, order?.Have ?? 0,
                order?.Paused == true ? LineState.Paused : LineState.Next, -1, order?.Limits ?? new(0, 0, CharacterId.None, false));
            DrawList(canvas, LineScrollId, well, 1, LineHeight * s, 6f * s, s,
                (_, row) => DrawLine(canvas, player, machine, only, made.Name, 0, StateOf(canvas, machine, order), null, 0, 1, row, s));
            return;
        }

        var lines = view?.BenchOf(machine.Site) ?? [];
        if (lines.Count == 0) canvas.DrawCenteredText(Text.Of("Nothing to make. Pick a recipe below"), well, 12f * s, canvas.Tokens.GreyedBright);
        DrawList(canvas, LineScrollId, well, lines.Count, LineHeight * s, 6f * s, s, (i, row) =>
        {
            var line = lines[i];
            var option = options.FirstOrDefault(o => o.Key == line.Recipe);
            int at = Enumerable.Range(0, craft.Queue.Count).FirstOrDefault(k => craft.BillAt(k)?.Id == line.Id, -1);
            string name = at >= 0 ? craft.Queue[at].Name : option?.Name ?? line.Recipe;
            DrawLine(canvas, player, machine, line, name, at >= 0 ? craft.Queue[at].Progress : 0, StateOf(canvas, machine, line, option),
                option?.Product, i, lines.Count, row, s);
        });
    }

    /// <summary>
    /// The height of a line at scale 1: its name and state, its buttons, and who may work it.
    /// </summary>
    const float LineHeight = 90f;

    /// <summary>
    /// Draws a line: what is made and how it stands, then its mode, its number, and its pause, order and removal.
    /// </summary>
    static void DrawLine(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, LineView line, string name, float progress,
        (string Text, Vector4 Colour) state, InventoryItemView? product, int index, int count, UiRect r, float s)
    {
        bool paused = line.State == LineState.Paused;
        canvas.Renderer.Rect(r, UiTokens.Rgba(38, 32, 26, 0.9f), 3f * s, line.State == LineState.Next ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft, 1f);
        if (progress > 0.005f) canvas.ProgressBar(Id(7, line, index), new(r.X + 3f * s, r.Y + r.Height - 5f * s, r.Width - 6f * s, 3f * s), progress);

        float x = r.X + 8f * s, top = r.Y + 4f * s, text = 22f * s;
        x += DrawIcon(canvas, player, product, name, x, top + 1f * s, s);

        float stateWidth = canvas.Renderer.MeasureText(state.Text, 11.5f * s);
        canvas.DrawRightText(state.Text, new(r.X, top, r.Width - 8f * s, text), 11.5f * s, state.Colour);
        DrawText(canvas, name, new(x, top, r.X + r.Width - stateWidth - 20f * s - x, text), 0, 13f * s, paused ? canvas.Tokens.GreyedBright : canvas.Tokens.PaperLight);

        void Send(LineChange change, int value) =>
            player.Say(new SetLine(machine.Site, line.Id, change, value) { Tick = player.Session.CommandTick });

        float y = r.Y + 28f * s, h = 24f * s;
        int mode = canvas.SegmentedSwitch(Id(8, line, index), new(r.X + 8f * s, y, 230f * s, h), Modes, (int)line.Mode);
        if (mode != (int)line.Mode) Send(LineChange.Mode, mode);
        if (line.Mode != MakeMode.Unlimited)
        {
            int by = canvas.StepperPill(Id(9, line, index), new(r.X + 246f * s, y, 130f * s, h), Text.Of("{1}/{2}", line.Have, line.Amount), true, true,
                Text.Of(line.Mode == MakeMode.Stock ? "In stock / wanted. Shift: 10 at a time" : "Made / wanted. Shift: 10 at a time"), false);
            if (by != 0) Send(LineChange.Step, canvas.Input.ShiftHeld ? by * 10 : by);
        }

        float right = r.X + r.Width - 8f * s;
        if (machine.Craft is not null)
        {
            right -= 24f * s;
            if (canvas.ForgedButton(Id(10, line, index), new(right, y, 24f * s, h), "x", danger: true, fontSize: 11f, uppercase: false, tooltip: Text.Of("Remove")))
                player.Say(new CancelCraft(machine.Site, -1) { BillId = line.Id, Tick = player.Session.CommandTick });
            right -= 28f * s;
            if (index + 1 < count && canvas.ForgedChevronButton(Id(11, line, index), new(right, y, 24f * s, h), up: false, tooltip: Text.Of("Lower priority")))
                Send(LineChange.Move, 1);
            right -= 28f * s;
            if (index > 0 && canvas.ForgedChevronButton(Id(12, line, index), new(right, y, 24f * s, h), up: true, tooltip: Text.Of("Higher priority")))
                Send(LineChange.Move, -1);
            right -= 4f * s;
        }

        if (canvas.ForgedButton(Id(13, line, index), new(right - 70f * s, y, 70f * s, h), paused ? "Resume" : "Pause", selected: paused, fontSize: 11f, uppercase: false))
            Send(LineChange.Pause, 0);

        DrawLimits(canvas, player, machine, line, index, new(r.X + 8f * s, r.Y + 56f * s, r.Width - 16f * s, 24f * s), Send, s);
    }

    /// <summary>
    /// Draws who may work a line: the lowest and highest level of the machine's skill, and one character or anyone.
    /// </summary>
    static void DrawLimits(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, LineView line, int index, UiRect r,
        Action<LineChange, int> send, float s)
    {
        var limits = line.Limits;
        float x = r.X;
        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        int stat = view?.SkillOf(machine.Site) ?? 0;
        if (stat > 0)
        {
            string skill = EditorRaceStats.EditorStatName((StatsEnumerated)stat);
            DrawText(canvas, skill, new(x, r.Y, 104f * s, r.Height), 0, 11.5f * s, canvas.Tokens.Main);
            x += 108f * s;

            int step = canvas.Input.ShiftHeld ? 1 : 5;
            int min = canvas.StepperPill(Id(15, line, index), new(x, r.Y, 118f * s, r.Height),
                limits.Min == 0 ? Text.Of("No min") : Text.Of("Min {1}", limits.Min), limits.Min > 0, true, Text.Of("Lowest skill level. Shift: 1 at a time"), false);
            if (min != 0) send(LineChange.MinSkill, min * step);
            x += 124f * s;

            int max = canvas.StepperPill(Id(16, line, index), new(x, r.Y, 118f * s, r.Height),
                limits.Max == 0 ? Text.Of("No max") : Text.Of("Max {1}", limits.Max), true, limits.Max > 0, Text.Of("Highest skill level. Shift: 1 at a time"), false);
            if (max != 0) send(LineChange.MaxSkill, max * step);
            x += 126f * s;
        }

        var levels = view?.LevelsIn(stat);
        var people = player.Session.CurrentSnapshot.Characters.Where(c => c.Faction == player.Viewer.Faction && !c.Animal).OrderBy(c => c.Name).ToArray();
        int at = Array.FindIndex(people, c => !limits.Worker.IsNone && c.Id == limits.Worker);
        string[] names = [limits.Gone || !limits.Worker.IsNone && at < 0 ? Text.Of("Someone gone") : Text.Of("Anyone"), 
            .. people.Select(c => levels is not null && levels.TryGetValue(c.Id, out int level) ? Text.Of("{1} ({2})", c.Name, level) : c.Name)];
        canvas.Dropdown(Id(17, line, index), new(x, r.Y, MathF.Min(190f * s, r.X + r.Width - x), r.Height), names, at + 1,
            pick => player.Say(new SetLine(machine.Site, line.Id, LineChange.Worker, 0)
            {
                Worker = pick == 0 ? CharacterId.None : people[pick - 1].Id,
                Tick = player.Session.CommandTick,
            }), tooltip: Text.Of("The only one to work on this"));
    }

    /// <summary>
    /// The id of a line's widget: it stays with the line when the list is reordered.
    /// </summary>
    static ulong Id(uint part, LineView line, int index) => KitMotion.Id(Scope + part, line.Id == Guid.Empty ? line.Recipe : line.Id.ToString());

    /// <summary>
    /// How a bench's line stands, in words.
    /// </summary>
    static (string Text, Vector4 Colour) StateOf(KitCanvas canvas, MachineSnapshot machine, LineView line, CraftOptionView? option)
    {
        switch (line.State)
        {
            case LineState.Paused: return (Text.Of("Paused"), canvas.Tokens.GreyedBright);
            case LineState.Enough: return (line.Mode == MakeMode.Stock ? Text.Of("Enough in stock") : Text.Of("Done"), canvas.Tokens.GreyedBright);
            case LineState.Waiting: return (Text.Of("Waiting its turn"), canvas.Tokens.Main);
            case LineState.Missing:
                return ((uint)line.Missing < (uint)(option?.Inputs.Count ?? 0) ? Text.Of("Missing: {1}", option!.Inputs[line.Missing].Name)
                    : Text.Of("No materials"), canvas.Tokens.BadBright);
            case LineState.NoWorker: return (Text.Of("No suitable worker"), canvas.Tokens.BadBright);
            default: return Working(canvas, machine);
        }
    }

    /// <summary>
    /// How a machine that makes one thing stands, in words.
    /// </summary>
    static (string Text, Vector4 Colour) StateOf(KitCanvas canvas, MachineSnapshot machine, OrderView? order) =>
        order is { Paused: true } ? (Text.Of("Paused"), canvas.Tokens.GreyedBright)
            : order is { Held: true } held ? (held.Mode == MakeMode.Stock ? Text.Of("Enough in stock") : Text.Of("Done"), canvas.Tokens.GreyedBright)
            : Working(canvas, machine);

    static (string Text, Vector4 Colour) Working(KitCanvas canvas, MachineSnapshot machine) => machine.Status switch
    {
        1 => (Text.Of("Output full"), canvas.Tokens.BadBright),
        // The game leaves a machine its last status when the worker goes.
        _ when machine.Operators == 0 && !machine.IsAutomatic => (Text.Of("No worker"), canvas.Tokens.Main),
        2 => (Text.Of("Working"), canvas.Tokens.BrassLight),
        _ => (Text.Of("Not working"), canvas.Tokens.Main),
    };

    #endregion

    #region Recipes

    void DrawRecipes(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        var well = Searched(canvas, Text.Of("Add a recipe"), RecipeSearchId, RecipeScrollId, ref _recipeSearch, r, s);
        var rows = options.Where(o => OverviewCraftTab.Matches(o, _recipeSearch)).ToList();
        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        bool full = machine.Craft!.Queue.Count >= ProductionSystem.MaxCraftQueue;
        if (rows.Count == 0) canvas.DrawCenteredText(options.Count == 0 ? Text.Of("No recipes researched") : Text.Of("No matches"), well, 12f * s, canvas.Tokens.GreyedBright);

        DrawList(canvas, RecipeScrollId, well, rows.Count, 28f * s, 4f * s, s, (i, row) =>
        {
            var option = rows[i];
            string? why = !option.Unlocked ? Text.Of("Not researched") : full ? Text.Of("No room for more lines") : null;
            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 14, option.Key), row, disabled: why is not null, tooltip: why);
            string needs = string.Join(", ", option.Inputs.Select(n => Text.Of("{1} {2}", MathF.Round(n.PerItem, 1), n.Name)));
            float width = canvas.Renderer.MeasureText(needs, 11f * s);
            float makesWidth = 100f * s;
            if (view?.Makes(machine.Site, option) is { } makes)
                canvas.DrawRightText(Text.Of("Can make {1}", makes), new(face.X, face.Y, face.Width - 8f * s, face.Height), 11f * s,
                    makes > 0 ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright);
            canvas.DrawRightText(needs, new(face.X, face.Y, face.Width - 8f * s - makesWidth, face.Height), 11f * s, canvas.Tokens.GreyedBright);

            float x = face.X + 8f * s;
            x += DrawIcon(canvas, player, option.Product, option.Name, x, face.Y + 4f * s, s);
            DrawText(canvas, option.Name, new(x, face.Y, face.X + face.Width - width - makesWidth - 20f * s - x, face.Height), 0, 12f * s, ink);
            if (clicked) player.Say(new QueueCraft(machine.Site, option.Key) { BillId = Guid.NewGuid(), Tick = player.Session.CommandTick });
        });
    }

    #endregion

    #region Parts

    /// <summary>
    /// Draws a header, a search box and an empty well under them; answers the well.
    /// </summary>
    static UiRect Searched(KitCanvas canvas, string caption, ulong search, ulong scroll, ref string query, UiRect r, float s)
    {
        float head = 18f * s, box = 29f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, caption, new(r.X, r.Y, r.Width, head), s);
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, search, search ^ 1, new(r.X, r.Y + head + 5f * s, r.Width, box), query, Text.Of("Search"), s);
        if (typed != query) canvas.Input.SetScroll(scroll, 0);
        query = typed;

        float top = head + box + 11f * s;
        var well = new UiRect(r.X, r.Y + top, r.Width, MathF.Max(0, r.Height - top));
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);

        return well;
    }

    /// <summary>
    /// Draws the rows of a scrolled list that show; one partly out of it takes the pointer only inside.
    /// </summary>
    static void DrawList(KitCanvas canvas, ulong scrollId, UiRect well, int count, float height, float gap, float s, Action<int, UiRect> draw)
    {
        float pad = 6f * s;
        var inner = new UiRect(well.X + pad, well.Y + pad, well.Width - pad * 2 - 8f * s, MathF.Max(0, well.Height - pad * 2));
        float content = count * (height + gap);
        float scroll = canvas.Input.Scroll(scrollId, well, content, viewHeight: inner.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(inner);
        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow |= !inner.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        for (int i = 0; i < count; i++)
        {
            var row = new UiRect(inner.X, inner.Y + i * (height + gap) - scroll, inner.Width, height);
            if (row.Y + row.Height >= inner.Y && row.Y <= inner.Y + inner.Height) draw(i, row);
        }

        canvas.Input.BlockedByWindow = blocked;
        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, well, content, inner.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// Draws a product's icon, with the item's inventory tooltip under the pointer; answers the width it takes, 0 while there is no picture.
    /// </summary>
    static float DrawIcon(KitCanvas canvas, PlayerInterface player, InventoryItemView? product, string name, float x, float y, float s)
    {
        var box = new UiRect(x, y, 40f * s, 20f * s);
        if (product is null || !MeitouPanelHelpers.TryDrawItemIconHead(canvas, player, product.Record, product.Material, product.Colour, box)) return 0;

        canvas.Input.SetItemTooltip(box, name, product);

        return 46f * s;
    }

    static void DrawText(KitCanvas canvas, string text, UiRect r, float inset, float size, Vector4 colour) =>
        canvas.Renderer.DrawText(canvas.Renderer.FitText(text, MathF.Max(0, r.Width - inset), size), r.X + inset,
            r.Y + (r.Height - canvas.Renderer.LineHeight(size)) * 0.5f, size, colour);

    #endregion
}
