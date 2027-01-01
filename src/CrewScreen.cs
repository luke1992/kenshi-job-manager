using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Everyone at a glance in the Meitou interface, on the Production screen beside the machines and the priorities: what each character does now, what
/// comes next, and why the idle ones have nothing to do.
/// </summary>
sealed class CrewScreen
{
    /// <summary>
    /// Keeps the ids of this screen's widgets apart from the game's and the other pages'.
    /// </summary>
    const uint Scope = 0x4A4D_2000u;

    static readonly ulong SearchId = KitMotion.Id(Scope + 1);
    static readonly ulong ScrollId = KitMotion.Id(Scope + 2);
    static readonly ulong DetailScrollId = KitMotion.Id(Scope + 3);

    /// <summary>
    /// The width of the names and of the state, and the height of a row, at scale 1.
    /// </summary>
    const float NameWidth = 150f, StandWidth = 74f, RowHeight = 27f;

    /// <summary>
    /// How a character stands.
    /// </summary>
    enum Stand
    {
        Idle,
        Working,
        Resting,
        Unable,
        Stuck,
    }

    /// <summary>
    /// Work that waits, and why it does not start; null when nothing is known to keep it.
    /// </summary>
    readonly record struct Waiting(string Name, string? Why, bool ByPriority);

    /// <summary>
    /// A character with what its row says.
    /// </summary>
    sealed record Line(CharacterSnapshot Who, Stand Stand, string Now, List<Waiting> Next, string? Idle);

    string _search = "";

    /// <summary>
    /// What the list is narrowed to; null for everyone.
    /// </summary>
    Stand? _stand;

    CharacterId _chosen = CharacterId.None;

    /// <summary>
    /// Stops typing in the search box.
    /// </summary>
    public static void Leave(KitCanvas canvas)
    {
        if (canvas.Input.EditingId == SearchId) canvas.Input.CancelEdit();
    }

    /// <summary>
    /// Draws the screen.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var view = snapshot.Extra<WorkersView>();
        var all = snapshot.Characters.Where(c => c is { IsPlayer: true, Animal: false } && c.Faction == player.Viewer.Faction && WorkersView.Shows(view, c.Id)).ToArray();
        var lines = all.ToDictionary(c => c.Id, c => LineOf(snapshot, c));

        float head = 26f * s, gap = 8f * s, side = MathF.Round(r.Width * 0.29f);
        var left = new UiRect(r.X, r.Y, r.Width - side - gap, r.Height);
        DrawHead(canvas, lines.Values, left with { Height = head }, s);
        DrawColumns(canvas, KitParts.Inner(left with { Y = left.Y + head }, s) with { Height = 20f * s }, s);
        float top = head + 24f * s;
        DrawCrew(canvas, player, all, lines, left with { Y = left.Y + top, Height = MathF.Max(0, left.Height - top) }, s);
        DrawDetail(canvas, player, lines.GetValueOrDefault(_chosen), new(left.X + left.Width + gap, r.Y, side, r.Height), s);
    }

    #region What everyone is on

    static Line LineOf(WorldSnapshot snapshot, CharacterSnapshot who)
    {
        var member = snapshot.Extra<CrewView>()?.Of(who.Id);
        var (stand, now) = StandOf(snapshot, who, member);
        var next = NextOf(snapshot, who, member, stand == Stand.Idle);
        if (member is { Stuck: not StuckOn.None and var on }) return new(who, Stand.Stuck, now, next, WhyStuck(on, now, next) + (on == StuckOn.Far ? HomeIn(snapshot, who) : ""));

        return new(who, stand, now, next, stand == Stand.Idle ? WhyIdle(who, member, next) : null);
    }

    /// <summary>
    /// The base one that is too far away belongs to, in words; empty while there is but one.
    /// </summary>
    static string HomeIn(WorldSnapshot snapshot, CharacterSnapshot who) =>
        snapshot.Extra<ColonyWindow.BasesView>() is { } bases && bases.For(who.Faction).Take(2).Count() > 1
            && snapshot.Extra<WorkersView>()?.Of(who.Id)?.Home is { Length: > 0 } home && bases.Find(who.Faction, home) is { } at ? Text.Of(", its base is {1}", at.Name) : "";

    /// <summary>
    /// Says what a stuck character is stuck on.
    /// </summary>
    static string WhyStuck(StuckOn on, string now, List<Waiting> next) => on switch
    {
        StuckOn.Way => Text.Of("Does not get on: {1}", now),
        StuckOn.Start => next.Find(w => w.Why is null) is { Name: not null } ready ? Text.Of("Does not start {1}", ready.Name) : Text.Of("Does not start its work"),
        _ => Text.Of("Stands idle too far from its work"),
    };

    /// <summary>
    /// The warnings of the crew: who is stuck.
    /// </summary>
    public static IEnumerable<(string Key, string Text)> Warnings(PlayerInterface player)
    {
        var snapshot = player.Session.CurrentSnapshot;
        foreach (var member in snapshot.Extra<CrewView>()?.Members ?? [])
            if (member.Stuck != StuckOn.None && snapshot.Characters.FirstOrDefault(c => c.Id == member.Character) is { } who && who.Faction == player.Viewer.Faction)
                yield return ($"stuck/{member.Character}", Text.Of("{1} is stuck. {2}", who.Name, LineOf(snapshot, who).Idle));
    }

    static (Stand Stand, string Now) StandOf(WorldSnapshot snapshot, CharacterSnapshot who, CrewMember? member)
    {
        if (who.Body is { Dead: true }) return (Stand.Unable, Text.Of("Dead"));
        if (who.Body is { Unconscious: true, PlayingDead: false }) return (Stand.Unable, Text.Of("Unconscious"));
        if (!who.CarriedBy.IsNone) return (Stand.Unable, Text.Of("Being carried"));
        if (who.Imprisoned) return (Stand.Unable, Text.Of("Locked up"));
        if (who.InCombat) return (Stand.Working, Text.Of("Fighting"));
        if (who.InBed || who.Task is CharacterTask.Sleep or CharacterTask.Rest) return (Stand.Resting, Text.Of("Resting"));

        string task = TaskOf(who);
        if (member?.Running is { } job) return (Stand.Working, JobNames.Of(snapshot, job));
        if (who.Task is CharacterTask.Idle or CharacterTask.Wander) return (Stand.Idle, Text.Of("Idle"));

        return (Stand.Working, member is { Ordered: true } ? Text.Of("{1} (your order)", task) : task);
    }

    /// <summary>
    /// What the game writes as the character's goal.
    /// </summary>
    static string TaskOf(CharacterSnapshot who) => who.Activity is { } activity ? Loc.Tr(activity) : HudPanels.TaskText(who.Task);

    /// <summary>
    /// The work after what the character does now: its own jobs, then its work by priority.
    /// </summary>
    static List<Waiting> NextOf(WorldSnapshot snapshot, CharacterSnapshot who, CrewMember? member, bool idle)
    {
        var next = new List<Waiting>();
        bool off = (who.Orders & CharacterOrders.Jobs) == 0;
        var set = snapshot.Extra<WorkersView>()?.Of(who.Id);

        // The game goes down the list to the first job that can run: those before it could not, those after it were not asked.
        int running = member is { Running: { } on, ByPriority: false } ? who.Jobs.ToList().FindIndex(j => JobRef.Of(j) == on) : -1;
        int asked = running >= 0 ? running : idle || member is { ByPriority: true } ? who.Jobs.Count : 0;
        for (int i = 0; i < who.Jobs.Count; i++)
        {
            if (i == running) continue;

            var job = JobRef.Of(who.Jobs[i]);
            var block = set?.Jobs.FirstOrDefault(j => j.Job == job).Block ?? JobBlock.None;
            string? why = off ? Text.Of("jobs are switched off") : block != JobBlock.None ? WhyOf(block)
                : i < who.JobsStuck.Count && who.JobsStuck[i].Shown ? who.JobsStuck[i].Text.TrimEnd('.')
                : i < asked ? Text.Of("nothing to do now") : null;
            next.Add(new(JobNames.Of(snapshot, job), why, false));
        }

        foreach (var work in member?.Work ?? [])
        {
            bool doing = member is { ByPriority: true, Running: { } now } && work.State == WorkState.Ready && work.Site == now.Site && (now.Site.Length > 0 || IsKind(work.Kind, now));
            if (doing) continue;

            string name = PriorityWindow.Name(work.Kind);
            if (work.State is WorkState.Ready or WorkState.Stuck && JobNames.SiteOf(snapshot, work.Site) is { } site) name += ": " + site;
            next.Add(new(name, off ? Text.Of("jobs are switched off") : WhyOf(work), true));
        }

        return next;
    }

    static bool IsKind(WorkKind kind, JobRef job) => WorkKinds.Untargeted(kind).Contains(job.Type);

    static string WhyOf(JobBlock block) => block switch
    {
        JobBlock.Paused => Text.Of("paused"),
        JobBlock.Enough => Text.Of("enough in stock"),
        JobBlock.NoRoom => Text.Of("no room in storage"),
        _ => Text.Of("too far away"),
    };

    static string? WhyOf(WorkView work) => work.State switch
    {
        WorkState.Ready => null,
        WorkState.NoStation => Text.Of("no building for it"),
        WorkState.Limits => Text.Of("shut out by the skill or worker limits"),
        WorkState.Staffed => Text.Of("all places are taken"),
        WorkState.Trained => Text.Of("no more to learn there"),
        WorkState.Held => Text.Of("paused, enough is made, or its materials are stockpiled"),
        WorkState.TooFar => Text.Of("too far away"),
        WorkState.NoRoom => Text.Of("no room in storage"),
        WorkState.Stuck => work.Stuck.Text.TrimEnd('.'),
        _ => Text.Of("nothing to do now"),
    };

    /// <summary>
    /// Why an idle character does nothing: the first cause there is something to do about.
    /// </summary>
    static string WhyIdle(CharacterSnapshot who, CrewMember? member, List<Waiting> next)
    {
        if (member is null) return Text.Of("Not known yet");
        if ((who.Orders & CharacterOrders.Jobs) == 0) return Text.Of("Jobs are switched off");
        if (next.Count == 0) return Text.Of("No jobs and no priorities");
        if (next.Find(w => w.Why is null) is { Name: not null } ready) return Text.Of("About to start {1}", ready.Name);

        string nothing = Text.Of("nothing to do now");
        var telling = next.Where(w => w.Why != nothing).ToArray();
        if (telling.Length == 0) return Text.Of("Nothing to do in its work now");

        string first = Text.Of("{1}: {2}", telling[0].Name, telling[0].Why);

        return telling.Length == 1 ? first : Text.Of("{1} (and {2} more)", first, telling.Length - 1);
    }

    #endregion

    #region List

    void DrawHead(KitCanvas canvas, IEnumerable<Line> lines, UiRect r, float s)
    {
        float search = 190f * s, gap = 6f * s;
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, SearchId, SearchId ^ 1, r with { Width = search }, _search, Text.Of("Search"), s);
        if (typed != _search) canvas.Input.SetScroll(ScrollId, 0);
        _search = typed;

        var counts = lines.CountBy(l => l.Stand).ToDictionary();
        Stand?[] filters = [null, Stand.Stuck, Stand.Idle, Stand.Working, Stand.Resting, Stand.Unable];
        float width = (r.Width - search - gap * filters.Length) / filters.Length;
        for (int i = 0; i < filters.Length; i++)
        {
            var filter = filters[i];
            int count = filter is { } one ? counts.GetValueOrDefault(one) : counts.Values.Sum();
            var box = new UiRect(r.X + search + gap + i * (width + gap), r.Y, width, r.Height);
            if (!canvas.ForgedButton(KitMotion.Id(Scope + 4, i), box, Text.Of("{1} ({2})", filter is { } of ? NameOf(of) : Text.Of("All"), count), selected: _stand == filter,
                fontSize: 11.5f, uppercase: false)) continue;

            _stand = filter;
            canvas.Input.SetScroll(ScrollId, 0);
        }
    }

    static string NameOf(Stand stand) => stand switch
    {
        Stand.Idle => Text.Of("Idle"),
        Stand.Working => Text.Of("Working"),
        Stand.Resting => Text.Of("Resting"),
        Stand.Stuck => Text.Of("Stuck"),
        _ => Text.Of("Unable"),
    };

    /// <summary>
    /// The places of a row's name, state, task and what comes next.
    /// </summary>
    static (UiRect Name, UiRect Stand, UiRect Now, UiRect Next) Cells(UiRect row, float s)
    {
        float name = NameWidth * s, stand = StandWidth * s, rest = row.Width - name - stand, now = MathF.Round(rest * 0.45f);

        return (row with { Width = name - 6f * s }, new(row.X + name, row.Y, stand - 8f * s, row.Height), new(row.X + name + stand, row.Y, now - 8f * s, row.Height),
            new(row.X + name + stand + now, row.Y, rest - now - 6f * s, row.Height));
    }

    static void DrawColumns(KitCanvas canvas, UiRect r, float s)
    {
        var cells = Cells(r, s);
        KitParts.DrawText(canvas, Text.Of("Now"), cells.Now, 0, 11f * s, canvas.Tokens.GreyedBright);
        KitParts.DrawText(canvas, Text.Of("Next"), cells.Next, 0, 11f * s, canvas.Tokens.GreyedBright);
    }

    void DrawCrew(KitCanvas canvas, PlayerInterface player, CharacterSnapshot[] all, Dictionary<CharacterId, Line> lines, UiRect well, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        var rows = new List<(string Squad, Line? Line)>();
        foreach (var (squad, members) in PriorityWindow.BySquad(player.Session.CurrentSnapshot, all))
        {
            var found = members.Select(m => lines[m.Id]).Where(Matches).ToArray();
            if (found.Length == 0) continue;

            int idle = members.Count(m => lines[m.Id].Stand == Stand.Idle);
            rows.Add((idle > 0 ? Text.Of("{1} ({2}), {3} idle", squad, members.Length, idle) : Text.Of("{1} ({2})", squad, members.Length), null));
            rows.AddRange(found.Select(line => (squad, (Line?)line)));
        }

        if (rows.Count == 0) canvas.DrawCenteredText(_stand is Stand.Idle or Stand.Stuck && _search.Length == 0 ? _stand == Stand.Idle ? Text.Of("Nobody is idle") : Text.Of("Nobody is stuck") : Text.Of("No matches"), well, 12f * s,
            canvas.Tokens.GreyedBright);
        KitParts.DrawList(canvas, ScrollId, well, rows.Count, RowHeight * s, 3f * s, s, (i, row) =>
        {
            if (rows[i].Line is { } line) DrawWho(canvas, line, row, s);
            else KitParts.DrawText(canvas, rows[i].Squad, row, 4f * s, 12f * s, canvas.Tokens.BrassLight);
        });
    }

    bool Matches(Line line) =>
        (_stand is not { } stand || line.Stand == stand)
        && (line.Who.Name.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase) || line.Now.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase));

    void DrawWho(KitCanvas canvas, Line line, UiRect row, float s)
    {
        bool idle = line.Stand == Stand.Idle, chosen = line.Who.Id == _chosen;
        var (_, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(Scope + 5, line.Who.Id.ToString()), row, null);
        if (clicked) _chosen = line.Who.Id;

        bool over = canvas.Input.Hovers(row);
        var fill = chosen ? UiTokens.Rgba(92, 86, 78, 0.75f)
            : line.Stand == Stand.Stuck ? UiTokens.Rgba(104, 36, 26, over ? 0.7f : 0.5f)
            : idle ? UiTokens.Rgba(104, 66, 28, over ? 0.7f : 0.5f)
            : over ? UiTokens.Rgba(58, 49, 40, 0.75f) : UiTokens.Rgba(38, 32, 26, 0.6f);
        canvas.Renderer.Rect(row, fill, 3f * s, chosen ? canvas.Tokens.PaperLight : canvas.Tokens.PlateRimSoft, 1f);

        var cells = Cells(row, s);
        var ink = over || chosen ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        KitParts.DrawText(canvas, line.Who.Name, cells.Name, 8f * s, 12f * s, ink);
        DrawStand(canvas, line.Stand, cells.Stand with { Y = row.Y + 5f * s, Height = row.Height - 10f * s }, s);

        if (line.Idle is { } why)
        {
            KitParts.DrawText(canvas, why, cells.Now with { Width = cells.Next.X + cells.Next.Width - cells.Now.X }, 0, 12f * s, canvas.Tokens.PaperLight);
            return;
        }

        KitParts.DrawText(canvas, line.Now, cells.Now, 0, 12f * s, ink);
        if (line.Stand != Stand.Working) return;

        var next = line.Next.Find(w => w.Why is null);
        KitParts.DrawText(canvas, next.Name ?? (line.Next.Count == 0 ? "-" : Text.Of("Nothing ready")), cells.Next, 0, 12f * s,
            next.Name is null ? canvas.Tokens.GreyedBright with { W = 0.7f } : canvas.Tokens.GreyedBright);
    }

    static void DrawStand(KitCanvas canvas, Stand stand, UiRect r, float s)
    {
        var fill = stand switch
        {
            Stand.Idle => UiTokens.Rgba(176, 112, 36, 0.95f),
            Stand.Working => UiTokens.Rgba(84, 98, 48, 0.8f),
            Stand.Resting => UiTokens.Rgba(66, 80, 98, 0.8f),
            Stand.Stuck => UiTokens.Rgba(168, 44, 28, 0.95f),
            _ => UiTokens.Rgba(136, 48, 34, 0.85f),
        };
        canvas.Renderer.Rect(r, fill, 3f * s);
        canvas.DrawCenteredText(NameOf(stand), r, 10.5f * s, canvas.Tokens.PaperLight);
    }

    #endregion

    #region The one chosen

    void DrawDetail(KitCanvas canvas, PlayerInterface player, Line? line, UiRect r, float s)
    {
        if (line is null)
        {
            MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);
            canvas.DrawCenteredText(Text.Of("Pick a character to see all its work"), r, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        bool stuck = line.Stand == Stand.Stuck;
        float text = 22f * s, button = 66f * s, buttons = stuck ? button * 2 + 6f * s : button;
        KitParts.DrawText(canvas, line.Who.Name, new(r.X, r.Y, r.Width - buttons - 8f * s, 26f * s), 2f * s, 15f * s, canvas.Tokens.PaperLight);
        if (canvas.ForgedButton(KitMotion.Id(Scope + 6), new(r.X + r.Width - button, r.Y, button, 26f * s), Text.Of("Show"), fontSize: 11.5f, uppercase: false,
            tooltip: Text.Of("Selects the character and moves the camera to it"))) player.FocusMember(line.Who.Id, false);
        if (stuck && canvas.ForgedButton(KitMotion.Id(Scope + 7), new(r.X + r.Width - buttons, r.Y, button, 26f * s), Text.Of("Free"), selected: true, fontSize: 11.5f, uppercase: false,
            tooltip: Text.Of("Ends what it is on, your orders too, and lets it choose anew. One caught on something takes a step back")))
            player.Say(new Free(line.Who.Id) { Tick = player.Session.CommandTick });

        float y = r.Y + 32f * s;
        KitParts.DrawText(canvas, line.Now, new(r.X, y, r.Width, text), 2f * s, 12.5f * s, canvas.Tokens.Main);
        y += text;
        foreach (string part in canvas.Renderer.WrapText(line.Idle ?? Text.Of("Doing: {1}", TaskOf(line.Who)), r.Width - 4f * s, 11.5f * s))
        {
            KitParts.DrawText(canvas, part, new(r.X, y, r.Width, 18f * s), 2f * s, 11.5f * s, line.Idle is null ? canvas.Tokens.GreyedBright : canvas.Tokens.BrassLight);
            y += 18f * s;
        }

        if (HomeChoice.DrawOne(canvas, player, line.Who.Id, new(r.X, y + 3f * s, r.Width, 24f * s), s)) y += 30f * s;
        y += 6f * s;
        var well = r with { Y = y, Height = MathF.Max(0, r.Y + r.Height - y) };
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        if (line.Next.Count == 0) canvas.DrawCenteredText(Text.Of("No other work"), well, 12f * s, canvas.Tokens.GreyedBright);
        KitParts.DrawList(canvas, DetailScrollId, well, line.Next.Count, 40f * s, 3f * s, s, (i, row) => DrawWaiting(canvas, i, line.Next[i], row, s));
    }

    static void DrawWaiting(KitCanvas canvas, int index, Waiting waiting, UiRect row, float s)
    {
        canvas.Renderer.Rect(row, UiTokens.Rgba(38, 32, 26, 0.6f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
        var top = row with { Y = row.Y + 2f * s, Height = 19f * s };
        KitParts.DrawText(canvas, Text.Of("{1}. {2}", index + 1, waiting.Name), top, 8f * s, 12f * s, waiting.Why is null ? canvas.Tokens.PaperLight : canvas.Tokens.Main);

        string source = waiting.ByPriority ? Text.Of("by priority") : Text.Of("own job");
        KitParts.DrawText(canvas, Text.Of("{1}, {2}", source, waiting.Why ?? Text.Of("ready")), top with { Y = top.Y + 17f * s }, 8f * s, 11f * s, canvas.Tokens.GreyedBright);
    }

    #endregion
}
