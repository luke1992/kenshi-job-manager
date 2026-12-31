using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace JobManager;

/// <summary>
/// The priorities window: the faction's characters, squad by squad, by the kinds of work, a click on a cell goes from none to 1 and on to 4;
/// a kind's name opens its settings, which hold for the whole faction. The Meitou interface has <see cref="PriorityScreen"/> in its place.
/// </summary>
sealed class PriorityWindow(ModContext context, ProductionTab production)
{
    /// <summary>
    /// The window's id.
    /// </summary>
    const string WindowId = "priorities";

    /// <summary>
    /// Lines on a page: characters and the names of their squads.
    /// </summary>
    const int Rows = 10;

    WorldSnapshot? _snapshot;
    CharacterId? _shown;

    /// <summary>
    /// The character on each line, none at a squad's name, and the page the last drawing showed.
    /// </summary>
    CharacterId?[] _characters = [];
    int _page;

    /// <summary>
    /// Every character with jobs of its own, with how many, and the button that waits for a second click: "clear", "setup" or none.
    /// </summary>
    (CharacterId Character, int Jobs)[] _listed = [];
    string? _sure;

    /// <summary>
    /// The kind whose settings are open, and those settings as last drawn.
    /// </summary>
    WorkKind? _kind;
    JobRule _rule;
    bool _putAway;

    /// <summary>
    /// Whether the badly hurt go to bed, as last shown.
    /// </summary>
    bool _rests;

    /// <summary>
    /// Registers the window.
    /// </summary>
    public void Register()
    {
        context.AddFrame(frame =>
        {
            _snapshot = frame.Snapshot;
            _shown = frame.Shown;
        });
        context.AddWindow(WindowId, MyGuiReader.ParseLayout(Layout()), Bind, e => Act(e.Action));
    }

    /// <summary>
    /// Opens the priorities in place of the jobs window: the game opens every window in the middle, so two would cover each other.
    /// </summary>
    public void Open()
    {
        if (context.MeitouUi.Active)
        {
            context.Interface.CloseWindow(JobWindow.WindowId);
            production.ChoosePriorities();
            context.Interface.OpenScreen(ModScreen.Overview, new(Tab: ProductionTab.Tab));
            return;
        }

        _sure = null;
        context.Swap(JobWindow.WindowId, WindowId);
    }

    static string Layout()
    {
        const float height = 0.047f, step = 0.053f, top = 0.14f, name = 0.115f, cell = 0.0605f;
        var layout = new WindowLayout(0.76f, 0.6f);
        layout.Label("Help", 0.02f, 0.01f, 0.82f, height);
        layout.Button("Jobs", 0.86f, 0.01f, 0.12f, height);
        for (int kind = 0; kind < WorkKinds.Count; kind++)
            layout.Button("Kind" + (int)WorkKinds.Order[kind], 0.02f + name + kind * cell, 0.075f, cell - 0.004f, height);
        for (int row = 0; row < Rows; row++)
        {
            layout.Label("Squad" + row, 0.02f, top + row * step, 0.96f, height);
            layout.Label("Who" + row, 0.02f, top + row * step, name, height);
            for (int kind = 0; kind < WorkKinds.Count; kind++)
                layout.Button($"Cell{row}_{(int)WorkKinds.Order[kind]}", 0.02f + name + kind * cell, top + row * step, cell - 0.004f, height);
        }

        const float panel = top + Rows * step + 0.01f;
        layout.Label("Picked", 0.02f, panel, 0.3f, height);
        layout.Button("Rests", 0.33f, panel, 0.26f, height);
        layout.Button("PutAway", 0.6f, panel, 0.38f, height);
        layout.Setting("Room", panel + step, height);
        layout.Setting("Reach", panel + 2 * step, height);

        const float footer = panel + 3.2f * step;
        layout.Button("ClearAll", 0.02f, footer, 0.32f, height);
        layout.Button("SetUp", 0.35f, footer, 0.35f, height);
        layout.Button("Previous", 0.72f, footer, 0.07f, height);
        layout.Label("Page", 0.8f, footer, 0.1f, height, "Center");
        layout.Button("Next", 0.91f, footer, 0.07f, height);

        return layout.Finish();
    }

    void Bind(UiWindowBind bind)
    {
        // The faction of the character shown; a character of another faction, or none shown, leaves all the players' own.
        var all = _snapshot?.Characters.Where(c => c is { IsPlayer: true, Animal: false }).ToArray() ?? [];
        if (all.FirstOrDefault(c => c.Id == _shown) is { } shown) all = [.. all.Where(c => c.Faction == shown.Faction)];

        var pages = Pages(BySquad(_snapshot, all));
        _page = Math.Clamp(_page, 0, pages.Count - 1);
        var page = pages[_page];
        _characters = [.. page.Select(line => line.Who?.Id)];
        _listed = [.. all.Where(c => c.Jobs.Count > 0).Select(c => (c.Id, c.Jobs.Count))];

        bind.Label("Root", Text.Of("WORK PRIORITIES"));
        bind.Label("Help", Text.Of("With no jobs of their own to do, they work by priority: 1 first, 4 last, - never."));
        bind.Button("Jobs", "jobs", Text.Of("Jobs"));
        for (int kind = 0; kind < WorkKinds.Count; kind++) bind.Button("Kind" + kind, "kind:" + kind, Name((WorkKind)kind));
        for (int row = 0; row < Rows; row++)
        {
            var who = row < page.Count ? page[row].Who : null;
            bind.Label("Squad" + row, row < page.Count && who is null ? page[row].Squad : null);
            bind.Label("Who" + row, who?.Name);
            for (int kind = 0; kind < WorkKinds.Count; kind++)
            {
                int priority = who is null ? 0 : PriorityOf(who.Id, kind);
                bind.Button($"Cell{row}_{kind}", $"cell:{row}:{kind}", who is null ? null : priority == 0 ? "-" : priority.ToString());
            }
        }

        BindKind(bind, all.FirstOrDefault()?.Faction ?? -1);
        bind.Button("ClearAll", "clear", _listed.Length == 0 ? null
            : _sure == "clear" ? Text.Of("Sure? Removes {1} jobs of {2} characters", _listed.Sum(l => l.Jobs), _listed.Length)
            : Text.Of("Remove everyone's own jobs"));
        bind.Button("SetUp", "setup", all.Length == 0 ? null
            : _sure == "setup" ? Text.Of("Sure? Replaces jobs and priorities of {1}", all.Length)
            : Text.Of("Set up everyone by skill"));
        bind.Button("Previous", "page:-1", pages.Count > 1 ? "<" : null);
        bind.Button("Next", "page:1", pages.Count > 1 ? ">" : null);
        bind.Label("Page", pages.Count > 1 ? $"{_page + 1} / {pages.Count}" : null);
    }

    /// <summary>
    /// The characters by squad: the squads in the game's order, each with its members in theirs, then those in no squad the game lists.
    /// </summary>
    public static List<(string Name, CharacterSnapshot[] Members)> BySquad(WorldSnapshot? snapshot, CharacterSnapshot[] all)
    {
        var left = all.ToDictionary(c => c.Id);
        var squads = new List<(string, CharacterSnapshot[])>();
        foreach (var squad in snapshot is { } now ? now.PlayerSquads.Concat(now.IndependentSquads) : [])
        {
            var members = new List<CharacterSnapshot>();
            foreach (var id in squad.Members)
                if (left.Remove(id, out var member)) members.Add(member);

            if (members.Count > 0) squads.Add((squad.Name, [.. members]));
        }

        if (left.Count > 0) squads.Add((Text.Of("Others"), [.. all.Where(c => left.ContainsKey(c.Id))]));

        return squads;
    }

    /// <summary>
    /// The lines of each page: a squad's name above its members, again where the squad goes on on the next page, never last on a page.
    /// </summary>
    static List<List<(string Squad, CharacterSnapshot? Who)>> Pages(List<(string Name, CharacterSnapshot[] Members)> squads)
    {
        var pages = new List<List<(string, CharacterSnapshot?)>> { new() };
        foreach (var (name, members) in squads)
            for (int i = 0; i < members.Length; i++)
            {
                if (pages[^1].Count + (i == 0 ? 2 : 1) > Rows) pages.Add([]);
                if (i == 0 || pages[^1].Count == 0) pages[^1].Add((name, null));
                pages[^1].Add((name, members[i]));
            }

        return pages;
    }

    /// <summary>
    /// Fills the settings of the kind picked, or says how to open them.
    /// </summary>
    void BindKind(UiWindowBind bind, int faction)
    {
        _rule = _kind is { } picked && _snapshot?.Extra<WorkersView>()?.Kinds.FirstOrDefault(k => k.Faction == faction) is { } kinds
            ? kinds.Rules[(int)picked]
            : default;
        if (_kind is { } shown) _rule = LootRange.Shown(shown, _rule);
        var (goods, target) = _kind is { } limited ? WorkKinds.LimitsOf(limited) : default;

        bind.Label("Picked", _kind is not { } kind ? Text.Of("Click a kind of work to set its limits")
            : target ? Text.Of("{1}, for everyone:", Name(kind))
            : Text.Of("{1}: nothing to set", Name(kind)));
        bind.Limits(_rule, goods, target, _kind == WorkKind.Loot);

        _putAway = PriorityScreen.PutsAway(_snapshot?.Extra<WorkersView>(), faction);
        bind.Button("PutAway", "putaway", _putAway ? Text.Of("Put away what they do not need: on") : Text.Of("Put away what they do not need: off"));
        _rests = PriorityScreen.Rests(_snapshot?.Extra<WorkersView>(), faction);
        bind.Button("Rests", "rests", _rests ? Text.Of("Go to bed when badly hurt: on") : Text.Of("Go to bed when badly hurt: off"));
    }

    int PriorityOf(CharacterId character, int kind) => _snapshot?.Extra<WorkersView>()?.Of(character)?.Priorities[kind] ?? 0;

    void Act(string action)
    {
        string? sure = _sure;
        _sure = null;
        switch (action.Split(':'))
        {
            case ["jobs"]:
                context.Swap(WindowId, JobWindow.WindowId);
                break;
            case ["setup"] when sure == "setup":
                context.Enqueue(new SetUpAll { Tick = context.Tick });
                break;
            case ["clear" or "setup"] when sure != action:
                _sure = action;
                break;
            case ["clear"]:
                foreach (var (listed, jobs) in _listed) context.RemoveJobs(listed, jobs);
                break;
            case ["kind", var picked]:
                var clicked = (WorkKind)WindowFill.Number(picked);
                _kind = _kind == clicked ? null : clicked;
                break;
            case ["set", var name, var by] when _kind is { } of:
                var setting = Enum.Parse<JobSetting>(name);
                context.Enqueue(new SetKind(of, setting, WindowFill.Stepped(_rule, setting, WindowFill.Number(by))) { Tick = context.Tick });
                break;
            case ["putaway"]:
                context.Enqueue(new SetKind(WorkKind.Hauling, JobSetting.Paused, _putAway ? 1 : 0) { Tick = context.Tick });
                break;
            case ["rests"]:
                context.Enqueue(new SetKind(WorkKind.Medic, JobSetting.Paused, _rests ? 1 : 0) { Tick = context.Tick });
                break;
            case ["page", var step]:
                _page += WindowFill.Number(step);
                break;
            case ["cell", var row, var column] when WindowFill.Number(row) is var at && at < _characters.Length
                && _characters[at] is { } character:
                int kind = WindowFill.Number(column);
                int next = (PriorityOf(character, kind) + 1) % (SetPriority.Last + 1);
                context.Enqueue(new SetPriority(character, (WorkKind)kind, next) { Tick = context.Tick });
                break;
        }
    }

    /// <summary>
    /// The kind of work in words.
    /// </summary>
    public static string Name(WorkKind kind) => kind switch
    {
        WorkKind.Medic => Text.Of("Medic"),
        WorkKind.Engineer => Text.Of("Engineer"),
        WorkKind.Turrets => Text.Of("Turrets"),
        WorkKind.Farming => Text.Of("Farming"),
        WorkKind.Mining => Text.Of("Mining"),
        WorkKind.Production => Text.Of("Production"),
        WorkKind.Crafting => Text.Of("Crafting"),
        WorkKind.Research => Text.Of("Research"),
        WorkKind.Rescue => Text.Of("Rescue"),
        WorkKind.Corpses => Text.Of("Corpses"),
        WorkKind.Loot => Text.Of("Loot"),
        WorkKind.Train => Text.Of("Train"),
        WorkKind.Guard => Text.Of("Guard"),
        _ => Text.Of("Hauling"),
    };
}
