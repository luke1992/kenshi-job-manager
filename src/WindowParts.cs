using System.Globalization;
using System.Text;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace JobManager;

/// <summary>
/// Builds the layout of one of the mod's windows. Places are fractions of the window, so it follows the interface's size.
/// </summary>
sealed class WindowLayout
{
    readonly StringBuilder _xml = new("<MyGUI type=\"Layout\" version=\"3.2.0\">");

    /// <summary>
    /// Starts a window of the given size, fractions of the screen; the game opens it in the middle.
    /// </summary>
    public WindowLayout(float width, float height) =>
        _xml.Append($"<Widget type=\"Window\" skin=\"Kenshi_WindowCX\" position_real=\"{Place(0, 0, width, height)}\" layer=\"Window\" name=\"Root\">");

    /// <summary>
    /// Adds a line of text.
    /// </summary>
    public void Label(string name, float x, float y, float width, float height, string align = "Left VCenter") =>
        _xml.Append($"<Widget type=\"TextBox\" skin=\"Kenshi_TextboxStandardText\" position_real=\"{Place(x, y, width, height)}\" name=\"{name}\">"
            + $"<Property key=\"TextAlign\" value=\"{align}\"/><Property key=\"TextColour\" value=\"{MyGuiColours.PanelInk}\"/></Widget>");

    /// <summary>
    /// Adds a button.
    /// </summary>
    public void Button(string name, float x, float y, float width, float height) =>
        _xml.Append($"<Widget type=\"Button\" skin=\"Kenshi_Button1\" position_real=\"{Place(x, y, width, height)}\" name=\"{name}\"/>");

    /// <summary>
    /// Adds a setting: its text and up to four buttons, filled by <see cref="WindowFill.Setting"/>.
    /// </summary>
    public void Setting(string name, float y, float height)
    {
        Label(name, 0.02f, y, 0.56f, height);
        for (int i = 0; i < 4; i++) Button(name + i, 0.59f + i * 0.0985f, y, 0.0935f, height);
    }

    /// <summary>
    /// The finished layout.
    /// </summary>
    public string Finish() => _xml.Append("</Widget></MyGUI>").ToString();

    static string Place(float x, float y, float width, float height) =>
        string.Create(CultureInfo.InvariantCulture, $"{x:0.####} {y:0.####} {width:0.####} {height:0.####}");
}

/// <summary>
/// Fills the widgets of a window.
/// </summary>
static class WindowFill
{
    /// <summary>
    /// Shows a line of text, or hides it when null.
    /// </summary>
    public static void Label(this UiWindowBind bind, string name, string? text)
    {
        if (text is null) bind.Hide(name);
        // The space keeps the game from finding the text in its own catalog: it would translate some of the mod's English texts and not others.
        else bind.Bindings.Text[name] = text + " ";
    }

    /// <summary>
    /// Shows a button that gives <paramref name="action"/>, or hides it when <paramref name="caption"/> is null.
    /// </summary>
    public static void Button(this UiWindowBind bind, string name, string action, string? caption)
    {
        bind.Label(name, caption);
        if (caption is null) return;

        bind.Bindings.Actions[name] = action;
        bind.Bindings.Disabled.Remove(name);   // the game disables every button of a screen it does not handle itself
    }

    /// <summary>
    /// Shows a setting's text and buttons, or hides them all when <paramref name="text"/> is null.
    /// </summary>
    public static void Setting(this UiWindowBind bind, string name, string? text, params ReadOnlySpan<(string Action, string Caption)> buttons)
    {
        bind.Label(name, text);
        for (int i = 0; i < 4; i++)
        {
            bool shown = text is not null && i < buttons.Length;
            bind.Button(name + i, shown ? buttons[i].Action : "", shown ? buttons[i].Caption : null);
        }
    }

    /// <summary>
    /// Shows the room and distance settings of <paramref name="rule"/>.
    /// </summary>
    public static void Limits(this UiWindowBind bind, JobRule rule, bool goods, bool target, bool loot = false)
    {
        bind.Setting("Room", !goods ? null : rule.WhileRoom ? Text.Of("Only while storage has room: yes") : Text.Of("Only while storage has room: no"),
            ("set:WhileRoom:1", Text.Of("Change")));
        bind.Setting("Reach", !target ? null
            : loot ? Text.Of("Farthest from your storages: {1} m", rule.Reach / Metre)
            : rule.Reach == 0 ? Text.Of("Farthest from the worker: no limit") : Text.Of("Farthest from the worker: {1} m", rule.Reach / Metre),
            ("set:Reach:-100", "-100"), ("set:Reach:-10", "-10"), ("set:Reach:10", "+10"), ("set:Reach:100", "+100"));
    }

    /// <summary>
    /// The value of a setting after a button's step; the distance steps are in metres.
    /// </summary>
    public static int Stepped(JobRule rule, JobSetting setting, int by) => setting switch
    {
        JobSetting.Group => (rule.Group + by + JobRule.MaxGroup + 1) % (JobRule.MaxGroup + 1),
        JobSetting.StopAt => Math.Max(0, rule.StopAt + by),
        JobSetting.WhileRoom => rule.WhileRoom ? 0 : 1,
        JobSetting.Reach => Math.Max(0, rule.Reach + by * Metre),
        _ => 0,
    };

    /// <summary>
    /// A setting's distance in metres.
    /// </summary>
    public static int Metres(int reach) => reach / Metre;

    /// <summary>
    /// World units in a metre.
    /// </summary>
    const int Metre = 10;

    /// <summary>
    /// Opens a window, or closes it when open.
    /// </summary>
    public static void Toggle(this ModContext context, string window)
    {
        if (context.Interface.IsWindowOpen(window)) context.Interface.CloseWindow(window);
        else context.Interface.OpenWindow(window);
    }

    /// <summary>
    /// Closes one window and opens another.
    /// </summary>
    public static void Swap(this ModContext context, string from, string to)
    {
        context.Interface.CloseWindow(from);
        context.Interface.OpenWindow(to);
    }

    /// <summary>
    /// Takes a character's first <paramref name="count"/> jobs off its list, from the last, so the rows still to go keep their places. The place the
    /// priorities fill comes after them and stays.
    /// </summary>
    public static void RemoveJobs(this ModContext context, CharacterId character, int count)
    {
        for (int i = count - 1; i >= 0; i--) context.Enqueue(new RemoveJob(character, i) { Tick = context.Tick });
    }

    /// <summary>
    /// The number after an action's colon.
    /// </summary>
    public static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);
}
