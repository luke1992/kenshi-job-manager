using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace JobManager;

/// <summary>
/// The priorities window: the faction's characters by the kinds of work, a click on a cell goes from none to 1 and on to 4;
/// a kind's name opens its settings, which hold for the whole faction.
/// </summary>
sealed class PriorityWindow(ModContext context)
{
    /// <summary>
    /// The window's id.
    /// </summary>
    const string WindowId = "priorities";

    /// <summary>
    /// Characters on a page.
    /// </summary>
    const int Rows = 10;

    WorldSnapshot? _snapshot;
    CharacterId? _shown;

    /// <summary>
    /// The characters and the page the last drawing showed.
    /// </summary>
    CharacterId[] _characters = [];
    int _page;

    /// <summary>
    /// Every character with jobs of its own, with how many, and whether taking them all off waits for a second click.
    /// </summary>
    (CharacterId Character, int Jobs)[] _listed = [];
    bool _sure;

    /// <summary>
    /// The kind whose settings are open, and those settings as last drawn.
    /// </summary>
    WorkKind? _kind;
    JobRule _rule;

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
    /// Opens this window in place of the jobs window: the game opens every window in the middle, so two would cover each other.
    /// </summary>
    public void Open()
    {
        _sure = false;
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
            layout.Label("Who" + row, 0.02f, top + row * step, name, height);
            for (int kind = 0; kind < WorkKinds.Count; kind++)
                layout.Button($"Cell{row}_{(int)WorkKinds.Order[kind]}", 0.02f + name + kind * cell, top + row * step, cell - 0.004f, height);
        }

        const float panel = top + Rows * step + 0.01f;
        layout.Label("Picked", 0.02f, panel, 0.96f, height);
        layout.Setting("Room", panel + step, height);
        layout.Setting("Reach", panel + 2 * step, height);

        const float footer = panel + 3.2f * step;
        layout.Button("ClearAll", 0.02f, footer, 0.4f, height);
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

        int pages = Math.Max(1, (all.Length + Rows - 1) / Rows);
        _page = Math.Clamp(_page, 0, pages - 1);
        var page = all.Skip(_page * Rows).Take(Rows).ToArray();
        _characters = [.. page.Select(c => c.Id)];
        _listed = [.. all.Where(c => c.Jobs.Count > 0).Select(c => (c.Id, c.Jobs.Count))];

        bind.Label("Root", Text.Of("WORK PRIORITIES"));
        bind.Label("Help", Text.Of("With no jobs of their own to do, they work by priority: 1 first, 4 last, - never."));
        bind.Button("Jobs", "jobs", Text.Of("Jobs"));
        for (int kind = 0; kind < WorkKinds.Count; kind++) bind.Button("Kind" + kind, "kind:" + kind, Name((WorkKind)kind));
        for (int row = 0; row < Rows; row++)
        {
            bind.Label("Who" + row, row < page.Length ? page[row].Name : null);
            for (int kind = 0; kind < WorkKinds.Count; kind++)
            {
                int priority = row < page.Length ? PriorityOf(page[row].Id, kind) : 0;
                bind.Button($"Cell{row}_{kind}", $"cell:{row}:{kind}", row >= page.Length ? null : priority == 0 ? "-" : priority.ToString());
            }
        }

        BindKind(bind, all.FirstOrDefault()?.Faction ?? -1);
        bind.Button("ClearAll", "clear", _listed.Length == 0 ? null
            : _sure ? Text.Of("Sure? Removes {1} jobs of {2} characters", _listed.Sum(l => l.Jobs), _listed.Length)
            : Text.Of("Remove everyone's own jobs"));
        bind.Button("Previous", "page:-1", pages > 1 ? "<" : null);
        bind.Button("Next", "page:1", pages > 1 ? ">" : null);
        bind.Label("Page", pages > 1 ? $"{_page + 1} / {pages}" : null);
    }

    /// <summary>
    /// Fills the settings of the kind picked, or says how to open them.
    /// </summary>
    void BindKind(UiWindowBind bind, int faction)
    {
        _rule = _kind is { } picked && _snapshot?.Extra<WorkersView>()?.Kinds.FirstOrDefault(k => k.Faction == faction) is { } kinds
            ? kinds.Rules[(int)picked]
            : default;
        bool goods = _kind is WorkKind.Farming or WorkKind.Mining or WorkKind.Production or WorkKind.Crafting or WorkKind.Hauling;
        bool target = _kind is not (null or WorkKind.Medic or WorkKind.Engineer or WorkKind.Rescue or WorkKind.Loot or WorkKind.Guard);

        bind.Label("Picked", _kind is not { } kind ? Text.Of("Click a kind of work to set its limits")
            : target ? Text.Of("{1}, for everyone:", Name(kind))
            : Text.Of("{1}: nothing to set", Name(kind)));
        bind.Limits(_rule, goods, target);
    }

    int PriorityOf(CharacterId character, int kind) => _snapshot?.Extra<WorkersView>()?.Of(character)?.Priorities[kind] ?? 0;

    void Act(string action)
    {
        bool sure = _sure;
        _sure = false;
        switch (action.Split(':'))
        {
            case ["jobs"]:
                context.Swap(WindowId, JobWindow.WindowId);
                break;
            case ["clear"] when !sure:
                _sure = true;
                break;
            case ["clear"]:
                foreach (var (character, jobs) in _listed) context.RemoveJobs(character, jobs);
                break;
            case ["kind", var picked]:
                var clicked = (WorkKind)WindowFill.Number(picked);
                _kind = _kind == clicked ? null : clicked;
                break;
            case ["set", var name, var by] when _kind is { } of:
                var setting = Enum.Parse<JobSetting>(name);
                context.Enqueue(new SetKind(of, setting, WindowFill.Stepped(_rule, setting, WindowFill.Number(by))) { Tick = context.Tick });
                break;
            case ["page", var step]:
                _page += WindowFill.Number(step);
                break;
            case ["cell", var row, var column] when WindowFill.Number(row) is var at && at < _characters.Length:
                int kind = WindowFill.Number(column);
                int next = (PriorityOf(_characters[at], kind) + 1) % (SetPriority.Last + 1);
                context.Enqueue(new SetPriority(_characters[at], (WorkKind)kind, next) { Tick = context.Tick });
                break;
        }
    }

    string Name(WorkKind kind) => kind switch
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
