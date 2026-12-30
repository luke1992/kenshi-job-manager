using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// The jobs window: the shown character's jobs in list order, with pause, order and, for the one picked, its group and conditions. It is one of
/// the game's own MyGUI windows, so it works in both interface modes.
/// </summary>
sealed class JobWindow(ModContext context, PriorityWindow priorities)
{
    /// <summary>
    /// The window's id.
    /// </summary>
    public const string WindowId = "jobs";

    /// <summary>
    /// Lines on a page; a longer list has more pages.
    /// </summary>
    const int Rows = 12;

    /// <summary>
    /// A line of the list: a job, or a folded group's <paramref name="Group"/> standing for its jobs.
    /// </summary>
    readonly record struct Line(int Index, int Group);

    /// <summary>
    /// The snapshot on screen and the character the interface shows, taken each frame.
    /// </summary>
    WorldSnapshot? _snapshot;
    CharacterId? _shown;

    /// <summary>
    /// What the last drawing showed, which a click then acts on.
    /// </summary>
    CharacterId _character = CharacterId.None;
    IReadOnlyList<PermaJob> _list = [];
    JobRef[] _jobs = [];
    JobView[] _views = [];
    List<Line> _lines = [];
    JobRef? _doing;
    int _page;

    /// <summary>
    /// The job picked for its settings, and the removal that waits for a second click: "group", "all" or none.
    /// </summary>
    JobRef? _picked;
    string? _sure;

    /// <summary>
    /// The groups folded into one line, by character. For this session only.
    /// </summary>
    readonly HashSet<(CharacterId, int)> _folded = [];

    /// <summary>
    /// Registers the window and what opens it: Ctrl+J and a button beside the game's jobs list.
    /// </summary>
    public void Register()
    {
        context.AddFrame(frame =>
        {
            _snapshot = frame.Snapshot;
            _shown = frame.Shown;
        });
        context.AddWindow(WindowId, MyGuiReader.ParseLayout(Layout()), Bind, e => Act(e.Action));
        context.AddKeyAction("toggle", "Job Manager", _ => context.Toggle(WindowId), Binding.Of(Key.J).With(KeyModifiers.Ctrl));
        context.AddUi(new PanelButton(() => context.Toggle(WindowId)));
    }

    #region Drawing

    /// <summary>
    /// The window's layout: a fixed pool of lines and one panel of settings, which <see cref="Bind"/> fills or hides.
    /// </summary>
    static string Layout()
    {
        const float height = 0.042f, step = 0.047f, top = 0.055f, panel = 0.64f;
        var layout = new WindowLayout(0.42f, 0.66f);
        layout.Label("Who", 0.02f, 0.005f, 0.32f, height);
        layout.Label("Doing", 0.35f, 0.005f, 0.4f, height);
        layout.Button("Priorities", 0.76f, 0.005f, 0.22f, height);
        for (int i = 0; i < Rows; i++)
        {
            float y = top + i * step;
            layout.Label("Job" + i, 0.02f, y, 0.58f, height);
            layout.Button("Up" + i, 0.61f, y, 0.05f, height);
            layout.Button("Down" + i, 0.665f, y, 0.05f, height);
            layout.Button("Toggle" + i, 0.72f, y, 0.13f, height);
            layout.Button("Edit" + i, 0.855f, y, 0.125f, height);
        }

        layout.Label("Picked", 0.02f, panel, 0.96f, height);
        layout.Setting("Group", panel + step, height);
        layout.Setting("Stop", panel + 2 * step, height);
        layout.Setting("Room", panel + 3 * step, height);
        layout.Setting("Reach", panel + 4 * step, height);
        string[] group = ["GroupPause", "GroupResume", "GroupUp", "GroupDown", "GroupFold", "GroupCopy", "GroupRemove"];
        for (int i = 0; i < group.Length; i++) layout.Button(group[i], 0.02f + i * 0.138f, panel + 5 * step, 0.132f, height);

        const float footer = panel + 6.3f * step;
        layout.Button("PauseAll", 0.02f, footer, 0.2f, height);
        layout.Button("ResumeAll", 0.23f, footer, 0.2f, height);
        layout.Button("ClearAll", 0.44f, footer, 0.25f, height);
        layout.Button("Previous", 0.72f, footer, 0.07f, height);
        layout.Label("Page", 0.8f, footer, 0.1f, height, "Center");
        layout.Button("Next", 0.91f, footer, 0.07f, height);

        return layout.Finish();
    }

    /// <summary>
    /// Fills the window for the character shown now.
    /// </summary>
    void Bind(UiWindowBind bind)
    {
        var character = _snapshot is { } snapshot && _shown is { } id ? snapshot.Characters.FirstOrDefault(c => c.Id == id) : null;
        if (character is null || character.Id != _character)
        {
            _page = 0;
            _picked = null;
            _sure = null;
        }

        Take(character);
        int pages = Math.Max(1, (_lines.Count + Rows - 1) / Rows);
        _page = Math.Clamp(_page, 0, pages - 1);
        int paused = _views.Count(v => v.Rule.Paused);

        bind.Label("Root", Text.Of("JOB MANAGER"));
        bind.Label("Who", character is null ? Text.Of("Select a character")
            : _jobs.Length == 0 ? Text.Of("{1}: no jobs of its own", character.Name)
            : Text.Of("{1}: {2} jobs, {3} paused", character.Name, _jobs.Length, paused));
        bind.Label("Doing", _doing is { } doing
            ? Text.Of("Now by priority: {1}", JobNames.Of(_snapshot!, new PermaJob(doing.Type, doing.Site, Meitou.Data.Save.Hand.Null)))
            : null);
        bind.Button("Priorities", "priorities", Text.Of("Priorities"));
        for (int row = 0; row < Rows; row++) BindLine(bind, row, _page * Rows + row);
        BindPicked(bind);

        bind.Button("PauseAll", "all:1", paused < _jobs.Length ? Text.Of("Pause all") : null);
        bind.Button("ResumeAll", "all:0", paused > 0 ? Text.Of("Resume all") : null);
        bind.Button("ClearAll", "clear", _jobs.Length == 0 ? null : _sure == "all" ? Text.Of("Sure? Removes {1}", _jobs.Length) : Text.Of("Remove all"));
        bind.Button("Previous", "page:-1", pages > 1 ? "<" : null);
        bind.Button("Next", "page:1", pages > 1 ? ">" : null);
        bind.Label("Page", pages > 1 ? $"{_page + 1} / {pages}" : null);
    }

    /// <summary>
    /// Takes the character's jobs, what is set on them and the lines they make: a folded group is one line, at its first job.
    /// </summary>
    void Take(CharacterSnapshot? character)
    {
        _character = character?.Id ?? CharacterId.None;
        _list = character?.Jobs ?? [];
        _jobs = [.. _list.Select(JobRef.Of)];
        var worker = _snapshot?.Extra<WorkersView>()?.Of(_character);
        _doing = worker?.Doing;
        var set = worker?.Jobs.ToDictionary(v => v.Job) ?? [];
        _views = [.. _jobs.Select(j => set.TryGetValue(j, out var view) ? view : new(j, default, JobBlock.None, -1))];
        if (_picked is { } picked && !_jobs.Contains(picked)) _picked = null;

        _lines = [];
        var drawn = new HashSet<int>();
        for (int i = 0; i < _views.Length; i++)
        {
            int group = _views[i].Rule.Group;
            bool folded = group > 0 && _folded.Contains((_character, group));
            if (!folded) _lines.Add(new(i, 0));
            else if (drawn.Add(group)) _lines.Add(new(i, group));
        }
    }

    void BindLine(UiWindowBind bind, int row, int at)
    {
        if (at >= _lines.Count)
        {
            foreach (string name in (string[])["Job", "Up", "Down", "Toggle", "Edit"]) bind.Hide(name + row);
            return;
        }

        var line = _lines[at];
        var view = _views[line.Index];
        bool paused = line.Group > 0 ? _views.Where(v => v.Rule.Group == line.Group).All(v => v.Rule.Paused) : view.Rule.Paused;
        bind.Label("Job" + row, line.Group > 0 ? FoldedText(line.Group) : JobText(line.Index));
        bind.Button("Up" + row, $"line:up:{at}", at > 0 ? "^" : null);
        bind.Button("Down" + row, $"line:down:{at}", at < _lines.Count - 1 ? "v" : null);
        bind.Button("Toggle" + row, $"line:{(paused ? "resume" : "pause")}:{at}", paused ? Text.Of("Resume") : Text.Of("Pause"));
        bind.Button("Edit" + row, $"line:{(line.Group > 0 ? "unfold" : "pick")}:{at}",
            line.Group > 0 ? Text.Of("Show") : view.Job == _picked ? Text.Of("Close") : Text.Of("Edit"));
    }

    string JobText(int index)
    {
        var view = _views[index];
        string name = JobNames.Of(_snapshot!, _list[index]);
        if (view.Rule.Group > 0) name = $"[{Letter(view.Rule.Group)}] {name}";

        return view.Block switch
        {
            JobBlock.Paused => Text.Of("{1}. {2} (paused)", index + 1, name),
            JobBlock.Enough => Text.Of("{1}. {2} (enough: {3}/{4})", index + 1, name, view.Stock, view.Rule.StopAt),
            JobBlock.NoRoom => Text.Of("{1}. {2} (no room)", index + 1, name),
            JobBlock.TooFar => Text.Of("{1}. {2} (too far)", index + 1, name),
            _ when HeldAt(_list[index]) is { Paused: true } => Text.Of("{1}. {2} (machine paused)", index + 1, name),
            _ when HeldAt(_list[index]) is { } held => Text.Of("{1}. {2} (enough: {3}/{4})", index + 1, name, held.Have, held.Amount),
            _ => $"{index + 1}. {name}",
        };
    }

    string FoldedText(int group)
    {
        var members = _views.Where(v => v.Rule.Group == group).ToArray();

        return Text.Of("Group {1}: {2} jobs, {3} paused", Letter(group), members.Length, members.Count(v => v.Rule.Paused));
    }

    static string Letter(int group) => ((char)('A' + group - 1)).ToString();

    /// <summary>
    /// Fills the settings of the picked job, or hides them. Stock settings show only on a job with goods, distance only on one with a target.
    /// </summary>
    void BindPicked(UiWindowBind bind)
    {
        int index = _picked is { } picked ? Array.IndexOf(_jobs, picked) : -1;
        var rule = index >= 0 ? _views[index].Rule : default;
        var job = index >= 0 ? _list[index] : null;
        bool goods = job is not null && PermaJobs.HasHaulReach(job.Type);
        bool target = job is not null && (job.Site is not null || !job.Character.IsNone);
        int stock = index >= 0 ? _views[index].Stock : -1;

        bind.Label("Picked", job is null ? _jobs.Length > 0 ? Text.Of("Edit a job to set its group and conditions") : null
            : Text.Of("Settings of {1}. {2}", index + 1, JobNames.Of(_snapshot!, job)));
        bind.Setting("Group", job is null ? null : rule.Group > 0 ? Text.Of("Group: {1}", Letter(rule.Group)) : Text.Of("Group: none"),
            ("set:Group:-1", "<"), ("set:Group:1", ">"));
        if (job is not null && goods && !JobRule.HasStock(job.Type)) bind.Setting("Stop", Text.Of("How many to make: set on the machine"));
        else BindStop(bind, goods ? rule.StopAt : null, stock);
        bind.Limits(rule, goods, target);

        bool grouped = rule.Group > 0;
        bind.Button("GroupPause", "group:pause", grouped ? Text.Of("Pause") : null);
        bind.Button("GroupResume", "group:resume", grouped ? Text.Of("Resume") : null);
        bind.Button("GroupUp", "group:up", grouped ? Text.Of("Up") : null);
        bind.Button("GroupDown", "group:down", grouped ? Text.Of("Down") : null);
        bind.Button("GroupFold", "group:fold", grouped ? Text.Of("Fold") : null);
        bind.Button("GroupCopy", "group:copy", grouped ? Text.Of("Copy to all") : null);
        bind.Button("GroupRemove", "group:remove", grouped ? _sure == "group" ? Text.Of("Sure?") : Text.Of("Remove") : null);
    }

    /// <summary>
    /// Shows a hauling job's stock setting, or hides it when null; a stock of -1 is not known.
    /// </summary>
    void BindStop(UiWindowBind bind, int? stopAt, int stock) =>
        bind.Setting("Stop", stopAt is not { } limit ? null
            : limit == 0 ? Text.Of("Stop at a stock of: no limit")
            : stock >= 0 ? Text.Of("Stop at a stock of: {1} (now {2})", limit, stock)
            : Text.Of("Stop at a stock of: {1}", limit),
            ("set:StopAt:-100", "-100"), ("set:StopAt:-5", "-5"), ("set:StopAt:5", "+5"), ("set:StopAt:100", "+100"));

    /// <summary>
    /// The order that keeps the machine of <paramref name="job"/> from making more now; null for none.
    /// </summary>
    OrderView? HeldAt(PermaJob job)
    {
        if (job.Site is not { } site || !PermaJobs.HasHaulReach(job.Type) || JobRule.HasStock(job.Type)) return null;

        foreach (var order in _snapshot?.Extra<WorkersView>()?.Orders ?? [])
            if (order.Held && order.Site == site) return order;

        return null;
    }

    #endregion

    #region Clicks

    /// <summary>
    /// Does what a button's action names.
    /// </summary>
    void Act(string action)
    {
        string? sure = _sure;
        _sure = null;
        switch (action.Split(':'))
        {
            case ["priorities"]:
                priorities.Open();
                break;
            case ["all", var paused]:
                Send(_jobs, JobSetting.Paused, WindowFill.Number(paused));
                break;
            case ["page", var step]:
                _page += WindowFill.Number(step);
                break;
            case ["line", var what, var row] when WindowFill.Number(row) is var at && at < _lines.Count:
                ActOnLine(what, at);
                break;
            case ["set", var setting, var by] when _picked is { } picked:
                var changed = Enum.Parse<JobSetting>(setting);
                Send([picked], changed, WindowFill.Stepped(PickedRule(), changed, WindowFill.Number(by)));
                break;
            case ["clear"] when sure != "all":
                _sure = "all";
                break;
            case ["clear"]:
                context.RemoveJobs(_character, _jobs.Length);
                break;
            case ["group", "remove"] when sure != "group":
                _sure = "group";
                break;
            case ["group", var what] when PickedRule() is { Group: > 0 } rule:
                ActOnGroup(what, rule);
                break;
        }
    }

    void ActOnLine(string what, int at)
    {
        var line = _lines[at];
        var jobs = Members(line);
        switch (what)
        {
            case "pause" or "resume":
                Send(jobs, JobSetting.Paused, what == "pause" ? 1 : 0);
                break;
            case "up" or "down":
                Move(line, _lines[at + (what == "up" ? -1 : 1)], before: what == "up");
                break;
            case "unfold":
                _folded.Remove((_character, line.Group));
                break;
            case "pick":
                _picked = _jobs[line.Index] == _picked ? null : _jobs[line.Index];
                break;
        }
    }

    void ActOnGroup(string what, JobRule rule)
    {
        var line = new Line(Array.FindIndex(_views, v => v.Rule.Group == rule.Group), rule.Group);
        var jobs = Members(line);
        switch (what)
        {
            case "pause" or "resume":
                Send(jobs, JobSetting.Paused, what == "pause" ? 1 : 0);
                break;
            case "up" or "down":
                MoveGroup(rule.Group, up: what == "up");
                break;
            case "fold":
                _folded.Add((_character, rule.Group));
                _picked = null;
                break;
            case "copy":
                Send(jobs, JobSetting.StopAt, rule.StopAt);
                Send(jobs, JobSetting.WhileRoom, rule.WhileRoom ? 1 : 0);
                Send(jobs, JobSetting.Reach, rule.Reach);
                break;
            case "remove":
                // From the last, so the rows still to go keep their places.
                for (int i = _jobs.Length - 1; i >= 0; i--)
                    if (_views[i].Rule.Group == rule.Group) context.Enqueue(new RemoveJob(_character, i) { Tick = context.Tick });
                break;
        }
    }

    JobRule PickedRule() => _picked is { } picked && Array.IndexOf(_jobs, picked) is >= 0 and var index ? _views[index].Rule : default;

    /// <summary>
    /// The jobs a line stands for.
    /// </summary>
    IReadOnlyList<JobRef> Members(Line line) =>
        line.Group > 0 ? [.. _views.Where(v => v.Rule.Group == line.Group).Select(v => v.Job)] : [_jobs[line.Index]];

    void Send(IReadOnlyList<JobRef> jobs, JobSetting setting, int value)
    {
        if (!_character.IsNone && jobs.Count > 0) context.Enqueue(new SetJobs(_character, jobs, setting, value) { Tick = context.Tick });
    }

    /// <summary>
    /// Moves a group's jobs together past the job next to them.
    /// </summary>
    void MoveGroup(int group, bool up)
    {
        int at = up ? Array.FindIndex(_views, v => v.Rule.Group == group) - 1 : Array.FindLastIndex(_views, v => v.Rule.Group == group) + 1;

        // At the list's end the jobs still gather there.
        at = Math.Clamp(at, 0, _views.Length - 1);
        Order(new Line(0, group), v => v.Job == _jobs[at], before: up);
    }

    /// <summary>
    /// Moves a line's jobs together before or after another line's.
    /// </summary>
    void Move(Line line, Line other, bool before)
    {
        var past = Members(other).ToHashSet();
        Order(line, v => past.Contains(v.Job), before);
    }

    /// <summary>
    /// Puts a line's jobs together before the first, or after the last, of the others <paramref name="past"/> names, with the game's own moves.
    /// </summary>
    void Order(Line line, Func<JobView, bool> past, bool before)
    {
        var moved = Members(line);
        var rest = _views.Where(v => !moved.Contains(v.Job)).ToArray();
        int found = before ? Array.FindIndex(rest, v => past(v)) : Array.FindLastIndex(rest, v => past(v)) + 1;
        if (found < 0 || !before && found == 0) found = before ? 0 : rest.Length;
        JobRef[] wanted = [.. rest.Take(found).Select(v => v.Job), .. moved, .. rest.Skip(found).Select(v => v.Job)];

        var now = _jobs.ToList();
        for (int to = 0; to < wanted.Length; to++)
        {
            int from = now.IndexOf(wanted[to]);
            if (from == to) continue;

            now.RemoveAt(from);
            now.Insert(to, wanted[to]);
            context.Enqueue(new MoveJob(_character, from, to) { Tick = context.Tick });
        }
    }

    #endregion

    /// <summary>
    /// The button beside the game's jobs list.
    /// </summary>
    sealed class PanelButton(Action open) : IUiExtension
    {
        /// <inheritdoc/>
        public string Id => "job.manager.panel";

        /// <inheritdoc/>
        public void Register(UiRegistration registration) => registration.AddJobPanelButtons(_ =>
            [new UiJobButton("Job manager", Text.Of("Pause, group and limit jobs, set priorities"), open)]);
    }
}
