using ColonyWindow;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;

namespace JobManager;

/// <summary>
/// Lets the player choose the base of a squad or of one character. Not drawn while there is but one.
/// </summary>
static class HomeChoice
{
    const uint Scope = 0x4A4D_4000u;

    static string About => Text.Of("They work by priority, haul and take their gear only there. They do not set out for a base that is far away by themselves.\n"
        + "Your own jobs and orders, defence, rescue and medicine go on anywhere");

    /// <summary>
    /// Draws the choice for a squad at the right end of its line.
    /// </summary>
    public static void DrawSquad(KitCanvas canvas, PlayerInterface player, CharacterId[] members, WorkersView? view, UiRect row, float s)
    {
        var bases = Colony.All(player);
        var known = members.Select(m => view?.Of(m)).OfType<WorkerView>().ToArray();
        if (bases.Count < 2 || known.Length == 0) return;

        string? home = known.Where(w => !w.OwnHome && w.Home is not null).GroupBy(w => w.Home).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        string[] names = [.. bases.Select(b => b.Name), Text.Of("Any base")];
        int at = home is null ? -1 : home.Length == 0 ? bases.Count : bases.ToList().FindIndex(b => b.Key == home);
        var box = new UiRect(row.X + row.Width - 200f * s, row.Y + 2f * s, 196f * s, row.Height - 4f * s);
        canvas.DrawRightText(Text.Of("Base"), row with { Width = row.Width - 208f * s }, 11.5f * s, canvas.Tokens.GreyedBright);
        canvas.Dropdown(KitMotion.Id(Scope + 1, members[0].ToString()), box, names, at, pick => Say(player, members[0], pick < bases.Count ? bases[pick].Key : "", true), tooltip: About);
    }

    /// <summary>
    /// Draws the choice for one character; false when there is none to make.
    /// </summary>
    public static bool DrawOne(KitCanvas canvas, PlayerInterface player, CharacterId who, UiRect row, float s)
    {
        var bases = Colony.All(player);
        if (bases.Count < 2 || player.Session.CurrentSnapshot.Extra<WorkersView>()?.Of(who) is not { } view) return false;

        string now = view.OwnHome || view.Home is null ? "" : view.Home.Length == 0 ? Text.Of(": any base") : bases.FirstOrDefault(b => b.Key == view.Home) is { } home ? Text.Of(": {1}", home.Name) : "";
        string[] names = [Text.Of("As the squad{1}", now), .. bases.Select(b => b.Name), Text.Of("Any base")];
        int at = !view.OwnHome ? 0 : view.Home is { Length: > 0 } key ? bases.ToList().FindIndex(b => b.Key == key) + 1 : bases.Count + 1;
        KitParts.DrawText(canvas, Text.Of("Base"), row, 2f * s, 12f * s, canvas.Tokens.GreyedBright);
        canvas.Dropdown(KitMotion.Id(Scope + 2, who.ToString()), row with { X = row.X + 46f * s, Width = row.Width - 46f * s }, names, at,
            pick => Say(player, who, pick == 0 ? null : pick <= bases.Count ? bases[pick - 1].Key : "", false), tooltip: About);

        return true;
    }

    static void Say(PlayerInterface player, CharacterId who, string? home, bool squad) => player.Say(new SetHome(who, home, squad) { Tick = player.Session.CommandTick });
}
