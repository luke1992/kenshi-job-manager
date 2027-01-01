using System.Numerics;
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
/// The work priorities in the Meitou interface, on the Production screen beside the machines: the faction's characters, squad by squad, by the
/// kinds of work, with each one's level at it. The Faithful interface has <see cref="PriorityWindow"/>.
/// </summary>
sealed class PriorityScreen
{
    /// <summary>
    /// Keeps the ids of this screen's widgets apart from the game's and the machines'.
    /// </summary>
    const uint Scope = 0x4A4D_1000u;

    static readonly ulong SearchId = KitMotion.Id(Scope + 1);
    static readonly ulong ScrollId = KitMotion.Id(Scope + 2);

    /// <summary>
    /// The width of the names, and the height of a row, at scale 1.
    /// </summary>
    const float NameWidth = 150f, RowHeight = 25f;

    /// <summary>
    /// How long a button waits for the click that confirms it, in seconds.
    /// </summary>
    const float SureTime = 4f;

    /// <summary>
    /// The buttons that ask for a second click.
    /// </summary>
    enum Sure
    {
        None,
        Clear,
        SetUp,
    }

    string _search = "";

    /// <summary>
    /// The kind whose limits are open.
    /// </summary>
    WorkKind? _kind;

    Sure _sure;
    float _sureLeft;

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
        if (_sure != Sure.None && (_sureLeft -= canvas.Motion.DeltaTime) <= 0) _sure = Sure.None;

        var snapshot = player.Session.CurrentSnapshot;
        var view = snapshot.Extra<WorkersView>();
        var all = snapshot.Characters.Where(c => c is { IsPlayer: true, Animal: false } && c.Faction == player.Viewer.Faction).ToArray();
        var here = all.Where(c => WorkersView.Shows(view, c.Id)).ToArray();

        float head = 29f * s, foot = 64f * s, gap = 8f * s;
        var well = new UiRect(r.X, r.Y + head + 5f * s, r.Width, MathF.Max(0, r.Height - head - 5f * s - foot - gap));
        DrawHead(canvas, new(r.X, r.Y, r.Width, head), KitParts.Inner(well, s), s);
        DrawCrew(canvas, player, here, view, well, s);
        DrawFoot(canvas, player, all, view, new(r.X, well.Y + well.Height + gap, r.Width, foot), s);
    }

    #region Table

    /// <summary>
    /// The place of a kind's column, the <paramref name="at"/>th, in a row.
    /// </summary>
    static UiRect Cell(UiRect row, int at, float s)
    {
        float width = (row.Width - NameWidth * s) / WorkKinds.Count;

        return new(row.X + NameWidth * s + at * width + 1.5f * s, row.Y, width - 3f * s, row.Height);
    }

    /// <summary>
    /// Draws the search box and the kinds of work over their columns, <paramref name="rows"/>; a click on one opens its limits.
    /// </summary>
    void DrawHead(KitCanvas canvas, UiRect r, UiRect rows, float s)
    {
        string typed = MeitouPanelHelpers.DrawSearchBox(canvas, SearchId, SearchId ^ 1, new(r.X, r.Y, rows.X - r.X + (NameWidth - 6f) * s, r.Height), _search,
            Text.Of("Search"), s);
        if (typed != _search) canvas.Input.SetScroll(ScrollId, 0);
        _search = typed;

        for (int i = 0; i < WorkKinds.Count; i++)
        {
            var kind = WorkKinds.Order[i];
            string name = PriorityWindow.Name(kind);
            var (clicked, _, _, face, ink) = canvas.ForgedButtonFrame(KitMotion.Id(Scope + 3, name), Cell(rows with { Y = r.Y, Height = r.Height }, i, s),
                selected: _kind == kind, tooltip: Text.Of("{1}: click to set its limits, for everyone", name));
            canvas.DrawCenteredText(canvas.Renderer.FitText(name, face.Width - 4f * s, 11f * s), face, 11f * s, ink);
            if (clicked) _kind = _kind == kind ? null : kind;
        }
    }

    void DrawCrew(KitCanvas canvas, PlayerInterface player, CharacterSnapshot[] all, WorkersView? view, UiRect well, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        var rows = new List<(string Squad, CharacterSnapshot? Who)>();
        foreach (var (squad, members) in PriorityWindow.BySquad(player.Session.CurrentSnapshot, all))
        {
            var found = members.Where(m => m.Name.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
            if (found.Length == 0) continue;

            rows.Add((Text.Of("{1} ({2})", squad, members.Length), null));
            rows.AddRange(found.Select(who => (squad, (CharacterSnapshot?)who)));
        }

        if (rows.Count == 0) canvas.DrawCenteredText(Text.Of("No matches"), well, 12f * s, canvas.Tokens.GreyedBright);
        var levels = LevelsByKind(view);
        KitParts.DrawList(canvas, ScrollId, well, rows.Count, RowHeight * s, 3f * s, s, (i, row) =>
        {
            if (rows[i].Who is { } who) DrawWho(canvas, player, who, view?.Of(who.Id)?.Priorities, levels, row, s);
            else
            {
                KitParts.DrawText(canvas, rows[i].Squad, row with { Width = row.Width - 300f * s }, 4f * s, 12f * s, canvas.Tokens.BrassLight);
                HomeChoice.DrawSquad(canvas, player, rows.Skip(i + 1).TakeWhile(r => r.Who is not null).Select(r => r.Who!.Id).ToArray(), view, row, s);
            }
        });
    }

    void DrawWho(KitCanvas canvas, PlayerInterface player, CharacterSnapshot who, IReadOnlyList<byte>? priorities,
        Dictionary<WorkKind, (int Stat, IReadOnlyDictionary<CharacterId, int> Levels)[]> levels, UiRect row, float s)
    {
        bool over = canvas.Input.Hovers(row);
        canvas.Renderer.Rect(row, over ? UiTokens.Rgba(58, 49, 40, 0.75f) : UiTokens.Rgba(38, 32, 26, 0.6f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
        KitParts.DrawText(canvas, who.Name, row with { Width = (NameWidth - 6f) * s }, 8f * s, 12f * s, over ? canvas.Tokens.PaperLight : canvas.Tokens.Main);

        for (int i = 0; i < WorkKinds.Count; i++)
        {
            var kind = WorkKinds.Order[i];
            int priority = priorities?[(int)kind] ?? 0;
            var box = Cell(row, i, s);
            var best = levels.GetValueOrDefault(kind)?.Select(l => (l.Stat, Level: l.Levels.GetValueOrDefault(who.Id))).MaxBy(l => l.Level);
            DrawCell(canvas, box with { Y = box.Y + 2f * s, Height = box.Height - 4f * s }, priority, best?.Level, s, out bool hovered);

            string skill = best is { } b ? Text.Of(" Best skill: {1} {2}.", EditorRaceStats.EditorStatName((StatsEnumerated)b.Stat), b.Level) : "";
            string now = priority == 0 ? Text.Of("never") : Text.Of("priority {1}", priority);
            var (_, _, clicked, _, right) = canvas.Input.Interact(KitMotion.Id(Scope + 4, $"{who.Id}:{(int)kind}"), box,
                hovered ? Text.Of("{1}, {2}: {3}.{4} Click or right click to change", who.Name, PriorityWindow.Name(kind), now, skill) : null);
            if (!clicked && !right) continue;

            _sure = Sure.None;
            int next = (priority + (clicked ? 1 : SetPriority.Last)) % (SetPriority.Last + 1);
            player.Say(new SetPriority(who.Id, kind, next) { Tick = player.Session.CommandTick });
        }
    }

    /// <summary>
    /// Draws a priority, the first the brightest, with the character's level at the work beside it.
    /// </summary>
    static void DrawCell(KitCanvas canvas, UiRect r, int priority, int? level, float s, out bool hovered)
    {
        hovered = canvas.Input.Hovers(r);
        var (fill, ink) = priority switch
        {
            1 => (UiTokens.Rgba(112, 128, 62, 0.85f), canvas.Tokens.SelectedInk),
            2 => (UiTokens.Rgba(122, 102, 58, 0.70f), canvas.Tokens.PaperLight),
            3 => (UiTokens.Rgba(92, 78, 58, 0.50f), canvas.Tokens.BrassLight),
            4 => (UiTokens.Rgba(66, 58, 48, 0.40f), canvas.Tokens.GreyedBright),
            _ => (UiTokens.Rgba(11, 9, 8, 0.55f), canvas.Tokens.GreyedBright with { W = 0.7f }),
        };
        canvas.Renderer.Rect(r, fill, 3f * s, hovered ? canvas.Tokens.PaperLight : canvas.Tokens.PlateRimSoft, 1f);

        bool wide = level is not null && r.Width >= 40f * s;
        canvas.DrawCenteredText(priority == 0 ? "-" : priority.ToString(), wide ? r with { Width = r.Width * 0.56f } : r, 13f * s, ink);
        if (wide) canvas.DrawRightText(MeitouPanelHelpers.Whole(level!.Value), r with { Width = r.Width - 5f * s }, 10f * s, ink with { W = ink.W * 0.7f });
    }

    /// <summary>
    /// The levels in the skills each kind of work uses: those of the machines the players have, or the one the work always takes.
    /// </summary>
    static Dictionary<WorkKind, (int Stat, IReadOnlyDictionary<CharacterId, int> Levels)[]> LevelsByKind(WorkersView? view)
    {
        if (view is null) return [];

        var kinds = view.Stations.Where(s => s.Stat > 0 && WorkKinds.IsTrade((StatsEnumerated)s.Stat)).Select(s => (s.Kind, s.Stat))
            .Concat(WorkKinds.OwnSkills.Select(own => (own.Kind, Stat: (int)own.Skill))).Distinct();

        return kinds.GroupBy(k => k.Kind).ToDictionary(g => g.Key, g => g.Where(k => view.LevelsIn(k.Stat) is not null)
            .Select(k => (k.Stat, view.LevelsIn(k.Stat)!)).ToArray()).Where(k => k.Value.Length > 0).ToDictionary();
    }

    #endregion

    #region Under the table

    void DrawFoot(KitCanvas canvas, PlayerInterface player, CharacterSnapshot[] all, WorkersView? view, UiRect r, float s)
    {
        float line = 26f * s, wide = 262f * s;
        DrawLimits(canvas, player, view, new(r.X, r.Y, r.Width - wide - 12f * s, r.Height), line, s);

        var listed = all.Where(c => c.Jobs.Count > 0).ToArray();
        var button = new UiRect(r.X + r.Width - wide, r.Y, wide, line);
        if (Confirmed(canvas, button, Sure.SetUp, Text.Of("Set up everyone by skill"), Text.Of("Sure? Replaces jobs and priorities of {1}", all.Length),
            all.Length == 0, Text.Of("Gives everyone the work they are best at, and empties their job lists")))
            player.Say(new SetUpAll { Tick = player.Session.CommandTick });

        if (Confirmed(canvas, button with { Y = r.Y + line + 6f * s }, Sure.Clear, Text.Of("Remove everyone's own jobs"),
            Text.Of("Sure? Removes {1} jobs of {2} characters", listed.Sum(c => c.Jobs.Count), listed.Length), listed.Length == 0,
            Text.Of("Empties the job lists, so that all work by priority")))
            foreach (var who in listed)
                for (int i = who.Jobs.Count - 1; i >= 0; i--) player.Say(new RemoveJob(who.Id, i) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws a button that takes a second click; true at that one.
    /// </summary>
    bool Confirmed(KitCanvas canvas, UiRect r, Sure which, string caption, string question, bool disabled, string tooltip)
    {
        bool asking = _sure == which;
        if (!canvas.ForgedButton(KitMotion.Id(Scope + 5, which.ToString()), r, asking ? question : caption, danger: asking, disabled: disabled, fontSize: 11.5f,
            uppercase: false, tooltip: tooltip)) return false;

        _sure = asking ? Sure.None : which;
        _sureLeft = SureTime;

        return asking;
    }

    /// <summary>
    /// Whether those of the faction who work by priority put away what they do not need: yes until the player turns it off.
    /// </summary>
    public static bool PutsAway(WorkersView? view, int faction) =>
        IsOn(view, faction, WorkKind.Hauling);

    /// <summary>
    /// Whether those of the faction who work by priority leave it for a bed when badly hurt: yes until the player turns it off.
    /// </summary>
    public static bool Rests(WorkersView? view, int faction) => IsOn(view, faction, WorkKind.Medic);

    /// <summary>
    /// Whether what goes with a kind of work is left on: its pause turns that off, not the work.
    /// </summary>
    static bool IsOn(WorkersView? view, int faction, WorkKind kind) =>
        view?.Kinds.FirstOrDefault(k => k.Faction == faction)?.Rules[(int)kind].Paused != true;

    /// <summary>
    /// Draws the box that lets those who work by priority put away what they do not need.
    /// </summary>
    static void DrawPutAway(KitCanvas canvas, PlayerInterface player, WorkersView? view, UiRect r, float s) =>
        DrawSwitch(canvas, player, r, s, 8, WorkKind.Hauling, PutsAway(view, player.Viewer.Faction), Text.Of("Put away what they do not need"),
            Text.Of("Gear and materials they carry and do not need go to a storage: before other work, and now and then. Food, water, medicine and what their loadout wants stay"));

    /// <summary>
    /// Draws the box that lets those who work by priority rest when badly hurt.
    /// </summary>
    static void DrawRest(KitCanvas canvas, PlayerInterface player, WorkersView? view, UiRect r, float s) =>
        DrawSwitch(canvas, player, r, s, 9, WorkKind.Medic, Rests(view, player.Viewer.Faction), Text.Of("Go to bed when badly hurt"),
            Text.Of("Bandaged and below half health in some part, they leave their work for a free bed until healed. Needs the game's Sleep when injured. Medic and rescue work, and enemies, come first"));

    /// <summary>
    /// Draws a box that turns what goes with a kind of work on or off.
    /// </summary>
    static void DrawSwitch(KitCanvas canvas, PlayerInterface player, UiRect r, float s, uint id, WorkKind kind, bool on, string caption, string tooltip)
    {
        var box = new UiRect(r.X, r.Y + 4f * s, 18f * s, 18f * s);
        if (canvas.TickBox(KitMotion.Id(Scope + id), box, on, tooltip))
            player.Say(new SetKind(kind, JobSetting.Paused, on ? 1 : 0) { Tick = player.Session.CommandTick });
        KitParts.DrawText(canvas, caption, new(r.X + 25f * s, r.Y, r.Width - 25f * s, r.Height), 0, 12f * s, canvas.Tokens.Main);
    }

    /// <summary>
    /// Draws the limits of the kind picked, which hold for the whole faction, or how to use the table.
    /// </summary>
    void DrawLimits(KitCanvas canvas, PlayerInterface player, WorkersView? view, UiRect r, float line, float s)
    {
        var first = r with { Height = line };
        var second = first with { Y = r.Y + line + 6f * s };
        if (_kind is not { } kind)
        {
            KitParts.DrawText(canvas, Text.Of("With no jobs of their own to do, they work by priority: 1 first, 4 last, - never."), first, 0, 12f * s, canvas.Tokens.Main);
            KitParts.DrawText(canvas, Text.Of("The small number is their level. Click a kind of work to set its limits."), second, 0, 12f * s, canvas.Tokens.GreyedBright);
            DrawRest(canvas, player, view, first with { X = r.X + r.Width - 300f * s, Width = 300f * s }, s);
            DrawPutAway(canvas, player, view, second with { X = r.X + r.Width - 300f * s, Width = 300f * s }, s);
            return;
        }

        var (goods, target) = WorkKinds.LimitsOf(kind);
        KitParts.DrawText(canvas, target ? Text.Of("{1}, for everyone:", PriorityWindow.Name(kind)) : Text.Of("{1}: nothing to set", PriorityWindow.Name(kind)), first, 0,
            13f * s, canvas.Tokens.BrassLight);
        var rule = view?.Kinds.FirstOrDefault(k => k.Faction == player.Viewer.Faction)?.Rules[(int)kind] ?? default;
        rule = LootRange.Shown(kind, rule);
        bool loot = kind == WorkKind.Loot;

        void Set(JobSetting setting, int by) =>
            player.Say(new SetKind(kind, setting, WindowFill.Stepped(rule, setting, by)) { Tick = player.Session.CommandTick });

        float x = second.X;
        if (target)
        {
            int by = canvas.StepperPill(KitMotion.Id(Scope + 6), new(x, second.Y, 210f * s, line),
                rule.Reach == 0 ? Text.Of("Any distance") : Text.Of("Up to {1} m away", WindowFill.Metres(rule.Reach)), rule.Reach > 0, true,
                loot ? Text.Of("How far from your nearest storage the animals may lie. Shift: 100 m at a time") : Text.Of("Farthest from the worker. Shift: 100 m at a time"), false);
            if (by != 0) Set(JobSetting.Reach, by * (canvas.Input.ShiftHeld ? 100 : 10));
            x += 222f * s;
        }

        if (!goods) return;

        var box = new UiRect(x, second.Y + 4f * s, 18f * s, 18f * s);
        if (canvas.TickBox(KitMotion.Id(Scope + 7), box, rule.WhileRoom, Text.Of("Stop when no storage has room for what is made"))) Set(JobSetting.WhileRoom, 1);
        KitParts.DrawText(canvas, Text.Of("Only while storage has room"), new(x + 25f * s, second.Y, r.X + r.Width - x - 25f * s, line), 0, 12f * s, canvas.Tokens.Main);
    }

    #endregion
}
