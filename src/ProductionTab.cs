using System.Numerics;
using ColonyWindow;
using HarmonyLib;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Editor;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The Production screen, in place of the overview's Crafting tab in the Meitou interface: every machine of the player's that makes something, and
/// the chosen one's production lines; a switch turns to the work priorities. The Faithful interface keeps the original's tab.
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
    static readonly ulong PageId = KitMotion.Id(Scope + 26);

    static readonly string[] Modes = ["Infinite", "In stock", "Make"];

    /// <summary>
    /// The screen the game's tab draws; null before the mod started.
    /// </summary>
    static ProductionTab? s_shown;

    /// <summary>
    /// How a machine or a line stands, in the order the list by state goes.
    /// </summary>
    internal enum Stand
    {
        Problem,
        Waiting,
        Idle,
        Working,
    }

    /// <summary>
    /// The orders of the machine list.
    /// </summary>
    enum Sort
    {
        Type,
        Name,
        State,
    }

    static readonly Stand[] Stands = [Stand.Problem, Stand.Waiting, Stand.Idle, Stand.Working];

    string _machineSearch = "";

    /// <summary>
    /// What the machine list is narrowed to, null for all, and its order.
    /// </summary>
    WorkKind? _kind;
    Stand? _stand;
    Sort _sort;

    /// <summary>
    /// Whether the list shows the resources taken out of it instead, of all bases.
    /// </summary>
    bool _shelf;

    string _recipeSearch = "";

    /// <summary>
    /// The pages of the screen, in the order of its switch.
    /// </summary>
    enum Page
    {
        Machines,
        Priorities,
        Crew,
        Sets,
    }

    static readonly string[] Pages = ["Machines", "Priorities", "Crew"];

    /// <summary>
    /// The pages while the Loadout Manager mod is there.
    /// </summary>
    static readonly string[] PagesWithSets = [.. Pages, "Sets"];

    readonly PriorityScreen _priorities = new();
    readonly CrewScreen _crew = new();
    readonly SetScreen _sets;
    Page _page;

    /// <summary>
    /// The machine chosen, by its building.
    /// </summary>
    string? _site;

    /// <summary>
    /// The bench the game had chosen last: another one means the player opened the tab from that bench's window.
    /// </summary>
    string? _gameChoice;

    public ProductionTab(ModContext context)
    {
        _colony = new(context);
        _sets = new(context, Choose);
    }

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
        s_shown!.Draw(canvas, player, r, s, true);

        return false;
    }

    static void Leave(KitCanvas canvas)
    {
        if (canvas.Input.EditingId == MachineSearchId || canvas.Input.EditingId == RecipeSearchId) canvas.Input.CancelEdit();
        PriorityScreen.Leave(canvas);
        CrewScreen.Leave(canvas);
    }

    /// <summary>
    /// Shows the machine of <paramref name="site"/> the next time the screen is drawn.
    /// </summary>
    public void Choose(string site)
    {
        _site = site;
        _page = Page.Machines;
    }

    /// <summary>
    /// The panel of the window all mods share, and the places of its tabs among theirs.
    /// </summary>
    const string WindowId = "production";
    const int CrewTab = 10, PrioritiesTab = 20, MachinesTab = 30, SetsTab = 40;

    readonly Colony _colony;
    Alerts _alerts = null!;

    /// <summary>
    /// Registers the screen's pages as tabs of the shared window, and Ctrl+K for the crew.
    /// </summary>
    public void Register(ModContext context)
    {
        _alerts = new(_colony, CrewScreen.Warnings);
        _alerts.Register(context);
        _colony.Start(_alerts.Look);
        _colony.AddPanel(WindowId, (canvas, player, _, r) =>
        {
            float pad = 10f * canvas.Scale;
            Draw(canvas, player, new(r.X + pad, r.Y + pad, r.Width - pad * 2, r.Height - pad * 2), canvas.Scale, false);
        });
        AddTab(CrewTab, Page.Crew, Text.Of("Crew"), Text.Of("What everyone does, and why the idle ones do not"), alerts: () => _alerts.Count);
        AddTab(PrioritiesTab, Page.Priorities, Text.Of("Priorities"), Text.Of("Work priorities of all characters"));
        AddTab(MachinesTab, Page.Machines, Text.Of("Machines"), Text.Of("All machines and what they make"));
        AddTab(SetsTab, Page.Sets, Text.Of("Sets"), Text.Of("Whole loadouts to make"), () => _colony.Player() is { } player && SetScreen.SetsOf(player) is not null);
        context.AddKeyAction("crew", "Job Manager: crew", _ => Colony.Toggle(CrewTab), Binding.Of(Key.K).With(KeyModifiers.Ctrl));
    }

    void AddTab(int order, Page page, string name, string tooltip, Func<bool>? shown = null, Func<int>? alerts = null) =>
        _colony.AddTab(order, name, tooltip, WindowId, alerts, shown: shown, chosen: () => _page == page, choose: () => _page = page);

    /// <summary>
    /// Opens the window on a machine.
    /// </summary>
    public void OpenMachine(string site)
    {
        Choose(site);
        Colony.Go(MachinesTab);
    }

    /// <summary>
    /// Opens the window on the work priorities.
    /// </summary>
    public static void OpenPriorities() => Colony.Go(PrioritiesTab);

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the page chosen, under a switch of the pages where there are no tabs.
    /// </summary>
    void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s, bool pageSwitch)
    {
        var production = player.Production;
        if (production.CraftStation != _gameChoice)
        {
            _gameChoice = production.CraftStation;
            if (_gameChoice is not null) Choose(_gameChoice);
        }

        var sets = SetScreen.SetsOf(player);
        string[] pages = sets is null ? Pages : PagesWithSets;
        if ((int)_page >= pages.Length) _page = Page.Machines;
        if (pageSwitch)
        {
            _colony.DrawBases(canvas, new(r.X + r.Width - 200f * s, r.Y, 200f * s, 24f * s));
            DrawPageSwitch(canvas, pages, ref r, s);
        }

        if (_page != Page.Machines)
        {
            if (_page == Page.Priorities) _priorities.Draw(canvas, player, r, s);
            else if (_page == Page.Crew) _crew.Draw(canvas, player, r, s);
            else _sets.Draw(canvas, player, sets!, r, s);
            return;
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
        float chains = 30f * s;
        DrawMachines(canvas, player, machines, new(r.X, r.Y, left, r.Height - chains), s);
        DrawChains(canvas, player, new(r.X, r.Y + r.Height - chains + 6f * s, left, chains - 6f * s), s);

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

    static void DrawChains(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        string shown = Colony.Base;
        var chaining = player.Session.CurrentSnapshot.Extra<WorkersView>()?.Chaining.Where(c => c.Faction == player.Viewer.Faction).ToArray() ?? [];
        bool on = chaining.Any(c => c.Base.Length == 0 || c.Base == shown) || shown.Length == 0 && chaining.Length > 0;
        string tooltip = Text.Of("When a bench lacks a material that another machine of its base can make, a line for it is added\n"
            + "at the top there, and goes when it is no longer needed. Machines held at a stock limit go on for it too");
        if (canvas.TickBox(KitMotion.Id(Scope + 31), r with { Width = r.Height }, on, tooltip))
            player.Say(new SetChains(!on, shown) { Tick = player.Session.CommandTick });
        KitParts.DrawText(canvas, Text.Of("Make missing materials too"), r with { X = r.X + r.Height + 8f * s, Width = r.Width - r.Height - 8f * s }, 0, 12f * s, canvas.Tokens.PaperLight);
    }

    void DrawPageSwitch(KitCanvas canvas, string[] pages, ref UiRect r, float s)
    {
        float bar = 24f * s;
        var page = (Page)canvas.SegmentedSwitch(PageId, new(r.X, r.Y, 130f * pages.Length * s, bar), pages, (int)_page);
        if (page != _page) Leave(canvas);
        _page = page;
        r = new(r.X, r.Y + bar + 9f * s, r.Width, r.Height - bar - 9f * s);
    }

    /// <summary>
    /// The player's finished machines that make something, by type: the kind of work, then the skill, then machines of the same building together.
    /// </summary>
    List<MachineSnapshot> Machines(PlayerInterface player)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var removed = snapshot.Extra<WorkersView>()?.Nodes.Where(n => n.Removed).Select(n => n.Site).ToHashSet(StringComparer.Ordinal) ?? [];
        _shelf &= removed.Count > 0;
        var bases = snapshot.Extra<BasesView>();
        var owned = snapshot.Buildings.Where(b => b.Complete && b.Owner == player.Viewer.Faction && removed.Contains(b.Id) == _shelf
            && (_shelf || Colony.Base.Length == 0 || bases?.Of(b.Id)?.Key == Colony.Base)).Select(b => b.Id).ToHashSet(StringComparer.Ordinal);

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
        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        var marks = machines.ToDictionary(m => m.Site, m => MarkOf(m, view));
        var well = Searched(canvas, Text.Of("Machines"), MachineSearchId, MachineScrollId, ref _machineSearch, r, s, 54f * s);
        DrawFilters(canvas, machines, view, new(r.X, well.Y - 54f * s, r.Width, 54f * s), s);
        machines = Narrowed(player, machines, view, marks);
        var rows = new List<(string? Header, MachineSnapshot? Machine)>();
        foreach (var group in Groups(player, machines))
        {
            rows.Add((Text.Of("{1} ({2})", group.Name ?? (_shelf ? Text.Of("Removed") : Text.Of("Elsewhere")), group.Stations.Count), null));
            foreach (var machine in group.Stations) rows.Add((null, machine));
        }

        if (rows.Count == 0) canvas.DrawCenteredText(Text.Of("No matches"), well, 12f * s, canvas.Tokens.GreyedBright);
        KitParts.DrawList(canvas, MachineScrollId, well, rows.Count, 42f * s, 4f * s, s, (i, row) =>
        {
            if (rows[i].Machine is not { } machine)
            {
                KitParts.DrawText(canvas, rows[i].Header!, row, 4f * s, 12f * s, canvas.Tokens.BrassLight);
                return;
            }

            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 6, machine.Site), row, selected: machine.Site == _site);
            var (mark, stand) = marks[machine.Site];
            float width = canvas.Renderer.MeasureText(mark, 10.5f * s);
            float upper = face.Y + 3f * s, half = face.Height / 2 - 3f * s;
            canvas.DrawRightText(mark, new(face.X, upper, face.Width - 7f * s, half), 10.5f * s, ColourOf(canvas, stand));
            KitParts.DrawText(canvas, RowName(player, machine), new(face.X, upper, face.Width - width - 12f * s, half), 8f * s, 12f * s, ink);

            string[] made = MadeAt(player.Session.CurrentSnapshot, machine, view);
            string first = made.Length < 2 ? made.FirstOrDefault() ?? "" : Text.Of("{1} (+{2})", made[0], made.Length - 1);
            KitParts.DrawText(canvas, first, new(face.X, upper + half, face.Width - 7f * s, half), 8f * s, 10.5f * s, canvas.Tokens.Main);
            if (canvas.Input.Hovers(row)) canvas.Input.SetTooltip(row, string.Join('\n', made));
            if (!clicked) return;

            bool twice = _clicked.Site == machine.Site && Environment.TickCount64 - _clicked.At < TwiceWithin;
            _clicked = (machine.Site, Environment.TickCount64);
            _site = machine.Site;
            canvas.Input.SetScroll(LineScrollId, 0);
            if (twice) Show(player, machine.Site);
        });
    }

    /// <summary>
    /// The machine of the list last clicked and when, and the milliseconds a second click counts with it.
    /// </summary>
    (string Site, long At) _clicked = ("", 0);
    const int TwiceWithin = 450;

    /// <summary>
    /// Whether the camera may go to the machine: the game keeps it near the player's characters.
    /// </summary>
    static bool CanShow(PlayerInterface player, string site) =>
        player.Session.CurrentSnapshot.Buildings.FirstOrDefault(b => b.Id == site) is { } building && player.Session.Camera.InRange(building.Position);

    /// <summary>
    /// Closes the screen, selects the machine and moves the camera there.
    /// </summary>
    void Show(PlayerInterface player, string site)
    {
        if (!CanShow(player, site)) return;

        var building = player.Session.CurrentSnapshot.Buildings.First(b => b.Id == site);
        player.FaithfulScreens.Close("overview");
        _colony.Close(WindowId);
        player.FocusPosition(player.BuildingSelection.SelectHouse(site, building.Position) ?? building.Position);
    }

    /// <summary>
    /// Draws what the machine list is narrowed to, kind of work and state, and its order under them.
    /// </summary>
    void DrawFilters(KitCanvas canvas, List<MachineSnapshot> machines, WorkersView? view, UiRect r, float s)
    {
        float gap = 4f * s, height = 23f * s, half = (r.Width - gap) / 2;
        WorkKind[] kinds = [.. WorkKinds.Order.Where(k => machines.Exists(m => view?.KindOf(m.Site) == k))];
        if (_kind is { } gone && !kinds.Contains(gone)) _kind = null;

        void Pick(uint part, UiRect at, string[] names, int now, Action<int> set, string tooltip) =>
            canvas.Dropdown(KitMotion.Id(Scope + part), at, names, now, pick =>
            {
                set(pick);
                canvas.Input.SetScroll(MachineScrollId, 0);
            }, tooltip: tooltip);

        Pick(18, new(r.X, r.Y, half, height), [Text.Of("All types"), .. kinds.Select(PriorityWindow.Name)],
            _kind is { } kind ? Array.IndexOf(kinds, kind) + 1 : 0, pick => _kind = pick == 0 ? null : kinds[pick - 1], Text.Of("Show one kind of work"));
        string[] shelf = view?.Nodes.Any(n => n.Removed) == true ? [Text.Of("Removed")] : [];
        Pick(19, new(r.X + half + gap, r.Y, half, height), [Text.Of("Any state"), .. Stands.Select(NameOf), .. shelf],
            _shelf ? Stands.Length + 1 : _stand is { } stand ? Array.IndexOf(Stands, stand) + 1 : 0, pick =>
            {
                _shelf = pick > Stands.Length;
                _stand = pick == 0 || _shelf ? null : Stands[pick - 1];
            }, Text.Of("Show machines in one state, or the resources you removed"));
        Pick(20, new(r.X, r.Y + height + gap, r.Width, height), [Text.Of("Sort by type"), Text.Of("Sort by name"), Text.Of("Sort by state")],
            (int)_sort, pick => _sort = (Sort)pick, Text.Of("Order within each base"));
    }

    /// <summary>
    /// The machines the filters leave, in the order chosen; <paramref name="machines"/> come by type.
    /// </summary>
    List<MachineSnapshot> Narrowed(PlayerInterface player, List<MachineSnapshot> machines, WorkersView? view,
        Dictionary<string, (string Text, Stand Stand)> marks)
    {
        var left = machines.Where(m => (_kind is null || view?.KindOf(m.Site) == _kind) && (_stand is null || marks[m.Site].Stand == _stand));

        return _sort switch
        {
            Sort.Name => [.. left.OrderBy(player.Production.StationName, StringComparer.CurrentCultureIgnoreCase)],
            Sort.State => [.. left.OrderBy(m => marks[m.Site].Stand)],
            _ => [.. left],
        };
    }

    static string NameOf(Stand stand) => stand switch
    {
        Stand.Problem => Text.Of("Problem"),
        Stand.Waiting => Text.Of("Not working"),
        Stand.Idle => Text.Of("Nothing to do"),
        _ => Text.Of("Working"),
    };

    internal static Vector4 ColourOf(KitCanvas canvas, Stand stand) => stand switch
    {
        Stand.Problem => canvas.Tokens.BadBright,
        Stand.Waiting => canvas.Tokens.Main,
        Stand.Idle => canvas.Tokens.GreyedBright,
        _ => canvas.Tokens.BrassLight,
    };

    /// <summary>
    /// The machines by base, the one the player is at first.
    /// </summary>
    List<CraftStationGroup> Groups(PlayerInterface player, List<MachineSnapshot> machines)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var view = snapshot.Extra<BasesView>();
        var all = Colony.All(player).ToList();
        int active = view?.Near(player.Viewer.Faction, player.Session.Camera.Current.Target, float.MaxValue) is { } near ? all.IndexOf(near) + 1 : 0;

        return CraftStationGroups.Of(machines, m => FoundProduct(snapshot, m) ?? player.Production.StationName(m), site => view?.Of(site) is { } at ? all.IndexOf(at) + 1 : 0,
            n => n > 0 && n <= all.Count ? all[n - 1].Name : null, active, _machineSearch);
    }

    /// <summary>
    /// The first thing the machine can make that the search finds, the one whose name begins with it before others; null for none or without a search.
    /// </summary>
    string? FoundProduct(WorldSnapshot snapshot, MachineSnapshot machine)
    {
        string query = _machineSearch.Trim();
        if (query.Length == 0) return null;
        if (machine.Craft is null)
            return machine.Output is { } made && made.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ? made.Name : null;

        return (snapshot.Crafts.GetValueOrDefault(machine.Site) ?? []).Where(o => OverviewCraftTab.Matches(o, query)).Select(o => o.Name)
            .OrderBy(name => name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).FirstOrDefault();
    }

    /// <summary>
    /// A machine's name in the list, with what the search found it by when that is not the name.
    /// </summary>
    string RowName(PlayerInterface player, MachineSnapshot machine)
    {
        string name = player.Production.StationName(machine);

        return !name.Contains(_machineSearch.Trim(), StringComparison.CurrentCultureIgnoreCase) && FoundProduct(player.Session.CurrentSnapshot, machine) is { } product
            ? Text.Of("{1}: {2}", name, product) : name;
    }

    /// <summary>
    /// Which of a bench's lines tells most about it: the one worked, then what <see cref="MarkOf"/> says it waits for.
    /// </summary>
    static readonly LineState[] Shown =
        [LineState.Next, LineState.NoWorker, LineState.Missing, LineState.Waiting, LineState.Paused, LineState.Enough];

    /// <summary>
    /// How much a machine makes and who may work it, for the list: a bench's lines each with what they make, the one that tells most first.
    /// </summary>
    static string[] MadeAt(WorldSnapshot snapshot, MachineSnapshot machine, WorkersView? view)
    {
        if (machine.Craft is not { } craft)
        {
            return view?.OrderOf(machine.Site, machine.Output!.Value.Item) is { } order
                ? [Rule(snapshot, order.Mode, order.Have, order.Amount, order.Limits)] : [Text.Of(Modes[0])];
        }

        var names = Enumerable.Range(0, craft.Queue.Count).Where(i => craft.BillAt(i) is not null)
            .ToDictionary(i => craft.BillAt(i)!.Id, i => craft.Queue[i].Name);

        return [.. (view?.BenchOf(machine.Site) ?? []).OrderBy(l => Array.IndexOf(Shown, l.State))
            .Select(l => Text.Of("{1}: {2}", names.GetValueOrDefault(l.Id, l.Recipe), Rule(snapshot, l.Mode, l.Have, l.Amount, l.Limits)))];
    }

    /// <summary>
    /// A line's mode, its number and its limits, in words.
    /// </summary>
    static string Rule(WorldSnapshot snapshot, MakeMode mode, int have, int amount, LimitsView limits)
    {
        var parts = new List<string> { mode == MakeMode.Unlimited ? Text.Of(Modes[0]) : Text.Of("{1} {2}/{3}", Text.Of(Modes[(int)mode]), have, amount) };
        if (limits is { Min: > 0, Max: > 0 }) parts.Add(Text.Of("Skill {1}-{2}", limits.Min, limits.Max));
        else if (limits.Min > 0) parts.Add(Text.Of("Skill min {1}", limits.Min));
        else if (limits.Max > 0) parts.Add(Text.Of("Skill max {1}", limits.Max));

        if (limits.Gone || !limits.Worker.IsNone)
            parts.Add(snapshot.Characters.FirstOrDefault(c => c.Id == limits.Worker)?.Name is { } name && !limits.Gone ? name : Text.Of("Someone gone"));

        return string.Join(", ", parts);
    }

    /// <summary>
    /// How a machine stands, for the list.
    /// </summary>
    static (string Text, Stand Stand) MarkOf(MachineSnapshot machine, WorkersView? view)
    {
        if (machine.Craft is null) return StateOf(machine, view?.OrderOf(machine.Site, machine.Output!.Value.Item), view);

        var lines = view?.BenchOf(machine.Site) ?? [];
        foreach (var line in lines)
            if (line.State == LineState.Next) return StateOf(machine, line, null, view);

        return lines.Count == 0 ? (Text.Of("Nothing to make"), Stand.Idle)
            : lines.Any(l => l.State == LineState.NoWorker) ? (Text.Of("No suitable worker"), Stand.Problem)
            : lines.Any(l => l.State == LineState.Missing) ? (view!.Kept.Any(k => k.Site == machine.Site) ? Text.Of("No materials to spend") : Text.Of("No materials"), Stand.Problem)
            : (Text.Of("Done"), Stand.Idle);
    }

    #endregion

    #region Lines

    /// <summary>
    /// Draws the button that takes a resource of the land out of the lists, or puts it back.
    /// </summary>
    static void DrawRemove(KitCanvas canvas, PlayerInterface player, NodeView node, UiRect r)
    {
        string tooltip = node.Removed ? Text.Of("Puts it back among your machines")
            : Text.Of("Takes this resource out of your machines and bases, and ends the jobs there. To get it back, choose Removed\n"
                + "in the list of states, or give someone a job there");
        if (canvas.ForgedButton(KitMotion.Id(Scope + 32), r, node.Removed ? Text.Of("Restore") : Text.Of("Remove"), fontSize: 11f, uppercase: false, tooltip: tooltip))
            player.Say(new SetRemoved(node.Site, !node.Removed) { Tick = player.Session.CommandTick });
    }

    void DrawLines(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        var node = player.Session.CurrentSnapshot.Extra<WorkersView>()?.NodeAt(machine.Site);
        float head = 18f * s, buttons = machine.Craft is not null ? 172f * s : node is not null ? 78f * s : 0;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Text.Of("Production: {1}", player.Production.StationName(machine)),
            new(r.X, r.Y, r.Width - buttons - 78f * s, head), s);
        bool near = CanShow(player, machine.Site);
        if (canvas.ForgedButton(KitMotion.Id(Scope + 27), new(r.X + r.Width - buttons - 70f * s, r.Y - 2f * s, 70f * s, 21f * s), Text.Of("Show"), disabled: !near,
            fontSize: 11f, uppercase: false, tooltip: near ? Text.Of("Moves the camera to the machine. A double click in the list does too")
                : Text.Of("Too far from your characters for the camera"))) Show(player, machine.Site);
        if (node is not null) DrawRemove(canvas, player, node, new(r.X + r.Width - 70f * s, r.Y - 2f * s, 70f * s, 21f * s));

        var well = new UiRect(r.X, r.Y + head + 5f * s, r.Width, r.Height - head - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);

        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        if (machine.Craft is null)
        {
            var made = machine.Output!.Value;
            var order = view?.OrderOf(machine.Site, made.Item);
            var only = new LineView(Guid.Empty, made.Item, order?.Mode ?? MakeMode.Unlimited, order?.Amount ?? 0, order?.Have ?? 0,
                order?.Paused == true ? LineState.Paused : LineState.Next, -1, order?.Limits ?? new(0, 0, CharacterId.None, false));
            KitParts.DrawList(canvas, LineScrollId, well, 1, LineHeight * s, 6f * s, s,
                (_, row) => DrawLine(canvas, player, machine, only, made.Name, 0, StateOf(machine, order, view), null, 0, 1, row, s));
            return;
        }

        var lines = view?.BenchOf(machine.Site) ?? [];
        DrawCopying(canvas, player, machine, lines, options, new(r.X + r.Width - buttons + 8f * s, r.Y - 2f * s, buttons - 8f * s, 21f * s), s);
        if (lines.Count == 0) canvas.DrawCenteredText(Text.Of("Nothing to make. Pick a recipe below"), well, 12f * s, canvas.Tokens.GreyedBright);
        DrawBench(canvas, player, machine, lines, options, well, s);
    }

    /// <summary>
    /// Draws a bench's lines, which can be dragged by their names to another place.
    /// </summary>
    void DrawBench(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, IReadOnlyList<LineView> lines,
        IReadOnlyList<CraftOptionView> options, UiRect well, float s)
    {
        float height = LineHeight * s, gap = 6f * s, pitch = height + gap;
        var inner = KitParts.Inner(well, s);
        ScrollForDrag(canvas, inner, lines.Count * pitch, s);
        float top = inner.Y - canvas.Input.ScrollOffset(LineScrollId);
        Guid[] ids = [.. lines.Select(l => l.Id)];

        // A line made or removed meanwhile gives the held one another place.
        if (canvas.Input.RightJustPressed || !ids.AsSpan().SequenceEqual(_ids)) _drag.Cancel();
        _ids = ids;
        if (_drag.Begin(canvas, machine.Site, ids, top, pitch) is { } move)
            player.Say(new SetLine(machine.Site, ids[move.From], LineChange.Move, move.To - move.From) { Tick = player.Session.CommandTick });

        void Draw(int i, UiRect row)
        {
            var line = lines[i];
            var craft = machine.Craft!;
            var option = options.FirstOrDefault(o => o.Key == line.Recipe);
            int at = Enumerable.Range(0, craft.Queue.Count).FirstOrDefault(k => craft.BillAt(k)?.Id == line.Id, -1);
            string name = at >= 0 ? craft.Queue[at].Name : option?.Name ?? line.Recipe;
            DrawLine(canvas, player, machine, line, name, at >= 0 ? craft.Queue[at].Progress : 0, StateOf(machine, line, option, player.Session.CurrentSnapshot.Extra<WorkersView>()),
                option?.Product, i, lines.Count, row, s);
        }

        canvas.Renderer.PushClip(inner);
        _drag.DrawTargetSlot(canvas, inner, top, pitch, height, s);
        canvas.Renderer.PopClip();
        KitParts.DrawList(canvas, LineScrollId, well, lines.Count, height, gap, s, (i, row) =>
        {
            if (i == _drag.Lifted) return;

            var (_, pressed, _, _, _) = canvas.Input.Interact(Id(23, lines[i], i), new(row.X, row.Y, row.Width, 27f * s), silent: true);
            Draw(i, row);
            _drag.Hold(i, pressed && lines.Count > 1, canvas.Input.Pointer.Y, row.Y);
        }, (i, row) => i == _drag.Lifted ? row : row with { Y = _drag.RowY(canvas.Motion, i, ids[i], top, pitch) });
        _drag.End(ids);

        if (_drag.Lifted is not (>= 0 and var lifted)) return;

        // Its buttons do nothing while it is carried.
        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow = true;
        Draw(lifted, _drag.LiftedBox(canvas, ids[lifted], inner, top, height, s));
        canvas.Input.BlockedByWindow = blocked;
    }

    readonly QueueRowDrag<string, Guid> _drag = new();

    /// <summary>
    /// The lines last drawn, in order.
    /// </summary>
    Guid[] _ids = [];

    /// <summary>
    /// Scrolls the lines while one is carried to the list's upper or lower edge.
    /// </summary>
    void ScrollForDrag(KitCanvas canvas, UiRect inner, float content, float s)
    {
        if (_drag.Lifted < 0) return;

        float y = canvas.Input.Pointer.Y, edge = 26f * s;
        int way = y < inner.Y + edge ? -1 : y > inner.Y + inner.Height - edge ? 1 : 0;
        if (way == 0) return;

        float offset = canvas.Input.ScrollOffset(LineScrollId) + way * 420f * s * canvas.Motion.DeltaTime;
        canvas.Input.SetScroll(LineScrollId, Math.Clamp(offset, 0, MathF.Max(0, content - inner.Height)));
    }

    /// <summary>
    /// The lines copied, and the game they were copied in: its characters mean nothing in another.
    /// </summary>
    LineCopy[] _copied = [];
    object? _copiedIn;

    /// <summary>
    /// Draws the buttons that copy a bench's lines and add the copied ones to it.
    /// </summary>
    void DrawCopying(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, IReadOnlyList<LineView> lines,
        IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        if (!ReferenceEquals(_copiedIn, player.Session)) _copied = [];

        // The lines of sets and chains stay with them.
        var ofSets = SetScreen.SetsOf(player)?.SelectMany(set => set.Pieces).Select(p => p.Line).ToHashSet() ?? [];
        ofSets.UnionWith(player.Session.CurrentSnapshot.Extra<WorkersView>()?.Chains.Select(c => c.Line) ?? []);
        lines = [.. lines.Where(l => !ofSets.Contains(l.Id))];
        float width = (r.Width - 4f * s) / 2;
        if (canvas.ForgedButton(KitMotion.Id(Scope + 24), new(r.X, r.Y, width, r.Height), "Copy queue", disabled: lines.Count == 0, fontSize: 11f,
            uppercase: false, tooltip: Text.Of("Copy these lines for another machine")))
        {
            _copied = [.. lines.Select(l => CopyOf(machine.Craft!, l))];
            _copiedIn = player.Session;
        }

        var makeable = options.Where(o => o.Unlocked).Select(o => o.Key).ToHashSet();
        LineCopy[] fit = [.. _copied.Where(l => makeable.Contains(l.Recipe)).Take(ProductionSystem.MaxCraftQueue - machine.Craft!.Queue.Count)];
        string tip = _copied.Length == 0 ? Text.Of("Copy a machine's queue first")
            : fit.Length == _copied.Length ? Text.Of("Add the copied lines to this queue: {1}", fit.Length)
            : Text.Of("Lines that can be added here: {1} of {2}", fit.Length, _copied.Length);
        if (canvas.ForgedButton(KitMotion.Id(Scope + 25), new(r.X + width + 4f * s, r.Y, width, r.Height), "Paste queue", disabled: fit.Length == 0,
            fontSize: 11f, uppercase: false, tooltip: tip))
            player.Say(new PasteLines(machine.Site, [.. fit.Select(l => l with { Id = Guid.NewGuid() })]) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// A line as it is copied. One for a character no longer found is copied paused, not opened to everyone.
    /// </summary>
    static LineCopy CopyOf(CraftView craft, LineView line)
    {
        var settings = Enumerable.Range(0, craft.Queue.Count).Select(craft.BillAt).FirstOrDefault(b => b?.Id == line.Id)?.Settings ?? new("", 1);
        var limits = line.Limits;

        return new(Guid.Empty, line.Recipe, line.Mode, line.Amount, limits.Min, limits.Max, limits.Gone ? CharacterId.None : limits.Worker,
            line.State == LineState.Paused || limits.Gone, settings.Name, settings.StockGrade, settings.ExactGrade);
    }

    /// <summary>
    /// The height of a line at scale 1: its name and state, its buttons, and who may work it.
    /// </summary>
    const float LineHeight = 90f;

    /// <summary>
    /// Draws a line: what is made and how it stands, then its mode, its number, and its pause, order and removal.
    /// </summary>
    static void DrawLine(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, LineView line, string name, float progress,
        (string Text, Stand Stand) state, InventoryItemView? product, int index, int count, UiRect r, float s)
    {
        bool paused = line.State == LineState.Paused;
        canvas.Renderer.Rect(r, UiTokens.Rgba(38, 32, 26, 0.9f), 3f * s, line.State == LineState.Next ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft, 1f);
        if (progress > 0.005f) canvas.ProgressBar(Id(7, line, index), new(r.X + 3f * s, r.Y + r.Height - 5f * s, r.Width - 6f * s, 3f * s), progress);

        float x = r.X + 8f * s, top = r.Y + 4f * s, text = 22f * s;
        if (count > 1) x += DrawGrip(canvas, new(x, top + 4f * s, 8f * s, 14f * s), s);
        x += DrawIcon(canvas, player, product, name, x, top + 1f * s, s);

        float stateWidth = canvas.Renderer.MeasureText(state.Text, 11.5f * s);
        canvas.DrawRightText(state.Text, new(r.X, top, r.Width - 8f * s, text), 11.5f * s, ColourOf(canvas, state.Stand));
        KitParts.DrawText(canvas, name, new(x, top, r.X + r.Width - stateWidth - 20f * s - x, text), 0, 13f * s, paused ? canvas.Tokens.GreyedBright : canvas.Tokens.PaperLight);

        void Send(LineChange change, int value) =>
            player.Say(new SetLine(machine.Site, line.Id, change, value) { Tick = player.Session.CommandTick });

        float y = r.Y + 28f * s, h = 24f * s;
        var set = line.Id == Guid.Empty ? null : SetScreen.SetsOf(player)?.FirstOrDefault(set => set.Pieces.Any(p => p.Line == line.Id));
        var chain = line.Id == Guid.Empty ? null : player.Session.CurrentSnapshot.Extra<WorkersView>()?.Chains.FirstOrDefault(c => c.Line == line.Id);
        bool own = set is null && chain is null;
        if (set is not null)
        {
            // How many are made, and of what, is the set's: here its line is put in order, paused and limited.
            string wanted = Text.Of(line.Mode == MakeMode.Stock ? "Set {1}: {2} of {3} in stock" : "Set {1}: {2} of {3} made", set.Name, line.Have, line.Amount);
            if (canvas.ForgedButton(Id(30, line, index), new(r.X + 8f * s, y, 368f * s, h), wanted, fontSize: 11.5f, uppercase: false,
                tooltip: Text.Of("Part of a set. Click to change how many are made"))) s_shown!._page = Page.Sets;
        }
        else if (chain is not null)
        {
            string wanted = Text.Of("For {1}: {2} of {3} in stock", ItemName(player, chain.ForItem), line.Have, line.Amount);
            if (canvas.ForgedButton(Id(32, line, index), new(r.X + 8f * s, y, 368f * s, h), wanted, fontSize: 11.5f, uppercase: false,
                tooltip: Text.Of("Added because this material was missing. Click to see what it is for"))) s_shown!.Choose(chain.ForSite);
        }
        else
        {
            int mode = canvas.SegmentedSwitch(Id(8, line, index), new(r.X + 8f * s, y, 230f * s, h), Modes, (int)line.Mode);
            if (mode != (int)line.Mode) Send(LineChange.Mode, mode);
        }

        if (own && line.Mode != MakeMode.Unlimited)
        {
            int by = canvas.StepperPill(Id(9, line, index), new(r.X + 246f * s, y, 130f * s, h), Text.Of("{1}/{2}", line.Have, line.Amount), true, true,
                Text.Of(line.Mode == MakeMode.Stock ? "In the outpost / wanted: in storage, in machines and on their way. Shift: 10 at a time" : "Made / wanted. Shift: 10 at a time"), false);
            if (by != 0) Send(LineChange.Step, canvas.Input.ShiftHeld ? by * 10 : by);
        }

        float right = r.X + r.Width - 8f * s;
        if (machine.Craft is not null)
        {
            if (own)
            {
                right -= 28f * s;
                if (canvas.ForgedButton(Id(10, line, index), new(right + 4f * s, y, 24f * s, h), "x", danger: true, fontSize: 11f, uppercase: false, tooltip: Text.Of("Remove")))
                    player.Say(new CancelCraft(machine.Site, -1) { BillId = line.Id, Tick = player.Session.CommandTick });
            }

            right -= 24f * s;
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
    /// The name of an item some bench of the player's can make.
    /// </summary>
    static string ItemName(PlayerInterface player, string item)
    {
        foreach (var options in player.Session.CurrentSnapshot.Crafts.Values)
            foreach (var option in options)
                if (option.Key == item || option.Key.StartsWith(item + "|", StringComparison.Ordinal)) return option.Name;

        return player.Session.CurrentSnapshot.Machines.FirstOrDefault(m => m.Output?.Item == item)?.Output?.Name ?? Text.Of("another bench");
    }

    /// <summary>
    /// Draws the dots a line is dragged by; answers the width they take.
    /// </summary>
    static float DrawGrip(KitCanvas canvas, UiRect r, float s)
    {
        for (int i = 0; i < 6; i++)
            canvas.Renderer.Rect(new(r.X + i % 2 * 4f * s, r.Y + i / 2 * 5f * s, 2f * s, 2f * s), canvas.Tokens.GreyedBright, 0);

        return r.Width + 6f * s;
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
            KitParts.DrawText(canvas, skill, new(x, r.Y, 104f * s, r.Height), 0, 11.5f * s, canvas.Tokens.Main);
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
        var people = player.Session.CurrentSnapshot.Characters.Where(c => c.Faction == player.Viewer.Faction && !c.Animal)
            .OrderByDescending(c => levels?.GetValueOrDefault(c.Id) ?? 0).ThenBy(c => c.Name).ToArray();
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
    internal static (string Text, Stand Stand) StateOf(MachineSnapshot machine, LineView line, CraftOptionView? option, WorkersView? view)
    {
        switch (line.State)
        {
            case LineState.Paused: return (Text.Of("Paused"), Stand.Idle);
            case LineState.Enough: return (line.Mode == MakeMode.Stock ? Text.Of("Enough in stock") : Text.Of("Done"), Stand.Idle);
            case LineState.Waiting: return (Text.Of("Waiting its turn"), Stand.Waiting);
            case LineState.Missing when option is not null && (uint)line.Missing < (uint)option.IngredientRecords.Count
                && view?.Keeps(machine.Site, option.IngredientRecords[line.Missing]) == true:
                return (Text.Of("Stockpiled: {1}", option.Inputs[line.Missing].Name), Stand.Problem);
            case LineState.Missing:
                return ((uint)line.Missing < (uint)(option?.Inputs.Count ?? 0) ? Text.Of("Missing: {1}", option!.Inputs[line.Missing].Name)
                    : Text.Of("No materials"), Stand.Problem);
            case LineState.NoWorker: return (Text.Of("No suitable worker"), Stand.Problem);
            default: return Working(machine);
        }
    }

    /// <summary>
    /// How a machine that makes one thing stands, in words.
    /// </summary>
    static (string Text, Stand Stand) StateOf(MachineSnapshot machine, OrderView? order, WorkersView? view) =>
        order is { Paused: true } ? (Text.Of("Paused"), Stand.Idle)
            : order is { Held: true } held ? (held.Mode == MakeMode.Stock ? Text.Of("Enough in stock") : Text.Of("Done"), Stand.Idle)
            : machine.Inputs.FirstOrDefault(i => view?.Keeps(machine.Site, i.Item) == true).Name is { } kept ? (Text.Of("Stockpiled: {1}", kept), Stand.Problem)
            : Working(machine);

    static (string Text, Stand Stand) Working(MachineSnapshot machine) => machine.Status switch
    {
        1 => (Text.Of("Output full"), Stand.Problem),
        // The game leaves a machine its last status when the worker goes.
        _ when machine.Operators == 0 && !machine.IsAutomatic => (Text.Of("No worker"), Stand.Waiting),
        2 => (Text.Of("Working"), Stand.Working),
        _ => (Text.Of("Not working"), Stand.Waiting),
    };

    #endregion

    #region Recipes

    /// <summary>
    /// The orders of the recipe list, the first the one it opens with.
    /// </summary>
    enum RecipeSort
    {
        Pieces,
        Name,
        Materials,
        Time,
        Game,
    }

    RecipeSort _recipeSort;
    bool _onlyMakeable;

    /// <summary>
    /// The recipes listed, by key, and what they were listed for: the list keeps still under the pointer while the stock changes.
    /// </summary>
    string[] _listed = [];
    (string Site, string Search, RecipeSort Sort, bool Only, int Count) _listedFor;

    void DrawRecipes(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        float filters = 27f * s;
        var well = Searched(canvas, Text.Of("Add a recipe"), RecipeSearchId, RecipeScrollId, ref _recipeSearch, r, s, filters);
        DrawRecipeFilters(canvas, new(r.X, well.Y - filters, r.Width, 23f * s), s);

        var view = player.Session.CurrentSnapshot.Extra<WorkersView>();
        var rows = Listed(canvas, machine, options, view, well);
        bool full = machine.Craft!.Queue.Count >= ProductionSystem.MaxCraftQueue;
        if (rows.Count == 0)
            canvas.DrawCenteredText(options.Count == 0 ? Text.Of("No recipes researched")
                : _onlyMakeable && _recipeSearch.Trim().Length == 0 ? Text.Of("No materials for any recipe") : Text.Of("No matches"),
                well, 12f * s, canvas.Tokens.GreyedBright);

        KitParts.DrawList(canvas, RecipeScrollId, well, rows.Count, 28f * s, 4f * s, s, (i, row) => DrawRecipe(canvas, player, machine, rows[i], view, full, row, s));
    }

    /// <summary>
    /// Draws whether only recipes with materials are listed, and the order of the list.
    /// </summary>
    void DrawRecipeFilters(KitCanvas canvas, UiRect r, float s)
    {
        float width = MathF.Min(230f * s, (r.Width - 4f * s) / 2);
        canvas.Dropdown(KitMotion.Id(Scope + 21), new(r.X, r.Y, width, r.Height), [Text.Of("All recipes"), Text.Of("Only with materials")], _onlyMakeable ? 1 : 0,
            pick =>
            {
                _onlyMakeable = pick == 1;
                canvas.Input.SetScroll(RecipeScrollId, 0);
            });
        canvas.Dropdown(KitMotion.Id(Scope + 22), new(r.X + width + 4f * s, r.Y, width, r.Height),
            [Text.Of("Most pieces first"), Text.Of("Sort by name"), Text.Of("Least materials first"), Text.Of("Quickest first"), Text.Of("The game's order")],
            (int)_recipeSort, pick =>
            {
                _recipeSort = (RecipeSort)pick;
                canvas.Input.SetScroll(RecipeScrollId, 0);
            });
    }

    /// <summary>
    /// The recipes the search and the filter leave, in the order chosen. While the pointer is on the list only a change of the player's moves them.
    /// </summary>
    List<CraftOptionView> Listed(KitCanvas canvas, MachineSnapshot machine, IReadOnlyList<CraftOptionView> options, WorkersView? view, UiRect well)
    {
        var wanted = (machine.Site, _recipeSearch, _recipeSort, _onlyMakeable, options.Count);
        if (wanted != _listedFor || !canvas.Input.Hovers(well))
        {
            // One that takes no materials can always be made.
            var found = options.Where(o => OverviewCraftTab.Matches(o, _recipeSearch))
                .Select(o => (Option: o, Makes: !o.Unlocked ? 0 : view?.Makes(machine.Site, o) ?? int.MaxValue)).Where(o => !_onlyMakeable || o.Makes > 0);
            _listed = [.. (_recipeSort switch
            {
                RecipeSort.Pieces => found.OrderByDescending(o => o.Makes).ThenBy(o => o.Option.Name, StringComparer.CurrentCultureIgnoreCase),
                RecipeSort.Name => found.OrderBy(o => o.Option.Name, StringComparer.CurrentCultureIgnoreCase),
                RecipeSort.Materials => found.OrderBy(o => o.Option.Inputs.Sum(i => i.PerItem)),
                RecipeSort.Time => found.OrderBy(o => o.Option.Hours),
                _ => found,
            }).Select(o => o.Option.Key)];
            _listedFor = wanted;
        }

        var byKey = new Dictionary<string, CraftOptionView>();
        foreach (var option in options) byKey.TryAdd(option.Key, option);

        return [.. _listed.Where(byKey.ContainsKey).Select(k => byKey[k])];
    }

    /// <summary>
    /// Draws a recipe; one without materials for a piece is dark, with what it lacks in red. It can be added all the same.
    /// </summary>
    static void DrawRecipe(KitCanvas canvas, PlayerInterface player, MachineSnapshot machine, CraftOptionView option, WorkersView? view, bool full,
        UiRect row, float s)
    {
        string? why = !option.Unlocked ? Text.Of("Not researched") : full ? Text.Of("No room for more lines") : null;
        var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 14, option.Key), row, disabled: why is not null, tooltip: why);
        int? makes = view?.Makes(machine.Site, option);
        bool lacks = makes == 0;
        if (lacks) canvas.Renderer.Rect(face, UiTokens.Rgba(8, 7, 6, 0.55f), 2f * s);
        if (makes is not null)
            canvas.DrawRightText(lacks ? Text.Of("No materials") : Text.Of("Can make {1}", makes), new(face.X, face.Y, face.Width - 8f * s, face.Height), 11f * s,
                lacks ? canvas.Tokens.GreyedBright : canvas.Tokens.Good);

        float right = face.X + face.Width - 108f * s;
        for (int i = option.Inputs.Count - 1; i >= 0; i--)
        {
            var (name, each) = option.Inputs[i];
            bool missing = i < option.IngredientRecords.Count && view?.PiecesOf(machine.Site, option, i) < 1;
            string need = Text.Of("{1} {2}", MathF.Round(each, 1), name) + (i < option.Inputs.Count - 1 ? "," : "");
            canvas.DrawRightText(need, new(face.X, face.Y, right - face.X, face.Height), 11f * s, missing ? canvas.Tokens.BadBright : canvas.Tokens.GreyedBright);
            right -= canvas.Renderer.MeasureText(need, 11f * s) + 4f * s;
        }

        float x = face.X + 8f * s;
        x += DrawIcon(canvas, player, option.Product, option.Name, x, face.Y + 4f * s, s);
        if (lacks && x > face.X + 8f * s) canvas.Renderer.Rect(new(face.X + 8f * s, face.Y + 4f * s, 40f * s, 20f * s), UiTokens.Rgba(20, 16, 13, 0.55f), 0);
        KitParts.DrawText(canvas, option.Name, new(x, face.Y, right - 8f * s - x, face.Height), 0, 12f * s, lacks ? canvas.Tokens.GreyedBright : ink);
        if (clicked) player.Say(new QueueCraft(machine.Site, option.Key) { BillId = Guid.NewGuid(), Tick = player.Session.CommandTick });
    }

    #endregion

    #region Parts

    /// <summary>
    /// Draws a header, a search box and an empty well under them, <paramref name="below"/> left free between; answers the well.
    /// </summary>
    static UiRect Searched(KitCanvas canvas, string caption, ulong search, ulong scroll, ref string query, UiRect r, float s,
        float below = 0)
    {
        float head = 18f * s, box = 29f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, caption, new(r.X, r.Y, r.Width, head), s);
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, search, search ^ 1, new(r.X, r.Y + head + 5f * s, r.Width, box), query, Text.Of("Search"), s);
        if (typed != query) canvas.Input.SetScroll(scroll, 0);
        query = typed;

        float top = head + box + 11f * s + below;
        var well = new UiRect(r.X, r.Y + top, r.Width, MathF.Max(0, r.Height - top));
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);

        return well;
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

    #endregion
}
