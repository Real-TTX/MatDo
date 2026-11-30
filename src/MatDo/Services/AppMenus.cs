using System.Text.Json;
using System.Text.Json.Serialization;
using MatDo.Localization;

namespace MatDo.Services;

/// <summary>One menu of the menus a shell shows for the page (MatDesign docs/PLATFORM.md "The menus of the window in front").</summary>
public sealed record AppMenu(string Label, IReadOnlyList<AppMenuItem> Items);

/// <summary>
/// An entry: a link (<see cref="Href"/>, a path of MatDo), a command (<see cref="Command"/>: the element with that <c>data-app-command</c> is clicked), a submenu
/// (<see cref="Items"/>) or a line.
/// </summary>
public sealed record AppMenuItem(string? Label = null, string? Href = null, string? Command = null, bool Separator = false, IReadOnlyList<AppMenuItem>? Items = null)
{
    public static AppMenuItem Line { get; } = new(Separator: true);
}

/// <summary>
/// The menus of MatDo in a shell's bar (MatOS shows them in its status bar while MatDo's window is in front, like the menu bar of a Mac): MatDo (the settings, keywords,
/// hotkeys, administration), File (a new task in the quick add, a new project) and Go (the views, the favourites and projects, the teams). <c>_Layout</c> writes them
/// into <c>&lt;template data-app-menu&gt;</c>; matui.js gives them to the shell, and MatPlatform's <c>MatAppMenuTagHelper</c> names the shells
/// (<c>data-app-shell</c> from <c>MAT_FRAME_ANCESTORS</c>). The command <c>new-task</c> clicks the quick-add button of the top bar (<c>data-app-command</c>).
/// </summary>
public static class AppMenus
{
    /// <summary>The most projects Go lists (the shell's submenu holds 20; the rest stays in the menu of the page).</summary>
    public const int MaxProjects = 20;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public static IReadOnlyList<AppMenu> For(MenuModel menu, bool admin)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var app = new List<AppMenuItem>
        {
            new(Text.T("Settings.Title"), "/Account"),
            new(Text.T("Keywords.Title"), "/Account/Keywords"),
            new(Text.T("Hotkeys.Title"), "/Account/Hotkeys"),
        };
        if (admin)
        {
            app.Add(AppMenuItem.Line);
            app.Add(new AppMenuItem(Text.T("Admin.Title"), "/Admin/Users"));
        }

        var file = new List<AppMenuItem>
        {
            new(Text.T("QuickAdd.Add"), Command: "new-task"),
            new(Text.T("Projects.Create"), "/Projects/Edit"),
        };

        var go = new List<AppMenuItem>
        {
            new(Text.T("Project.Inbox"), "/Inbox"),
            new(Text.T("Today.Title"), "/Today"),
            new(Text.T("Upcoming.Title"), "/Upcoming"),
            new(Text.T("Filter.Title"), "/Tasks"),
            new(Text.T("Labels.Title"), "/Labels"),
            new(Text.T("Completed.Title"), "/Tasks/Completed"),
        };
        var projects = menu.Favorites.Concat(menu.Personal).Concat(menu.Teams.SelectMany(t => t.Projects))
            .Where(p => !p.IsInbox && !p.IsArchived).DistinctBy(p => p.Id).Take(MaxProjects)
            .Select(p => new AppMenuItem(p.Name, "/Projects/View?id=" + p.Id)).ToList();
        if (projects.Count > 0)
        {
            go.Add(AppMenuItem.Line);
            go.Add(new AppMenuItem(Text.T("AppMenu.Projects"), Items: projects));
        }

        go.Add(AppMenuItem.Line);
        go.Add(new AppMenuItem(Text.T("Teams.Title"), "/Teams"));

        return
        [
            new AppMenu(Ui.AppName, app),
            new AppMenu(Text.T("AppMenu.File"), file),
            new AppMenu(Text.T("AppMenu.Go"), go),
        ];
    }

    /// <summary>
    /// The JSON of the template: <c>{"menus": [...]}</c>. The default encoder writes <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> as <c><</c> and so on, so a name
    /// (of a project) can never close the template.
    /// </summary>
    public static string ToJson(IReadOnlyList<AppMenu> menus) => JsonSerializer.Serialize(new { menus }, Json);
}
