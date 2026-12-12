using MatDo.Services;

namespace MatDo.Tests;

/// <summary>
/// The colour of a phone's status bar written by the server (<see cref="AppLook.ThemeColorMetas"/>): under a look the colour of the page, so the bar does not
/// flash in the accent until matui.js has corrected it; the flat look keeps the accent.
/// </summary>
public sealed class AppLookTests
{
    [Fact]
    public void The_flat_look_keeps_the_accent()
    {
        Assert.Null(AppLook.BarColours("standard", "standard"));
        Assert.Equal($"<meta name=\"theme-color\" content=\"{Ui.Accent}\" />", AppLook.ThemeColorMetas("standard", "paper", "dark"));
    }

    [Theory]
    [InlineData("airy", "standard", "light", "#eee6e7")]
    [InlineData("airy", "standard", "dark", "#1a1315")]
    [InlineData("airy", "oled", "dark", "#000000")]
    [InlineData("depth", "standard", "dark", "#0c0c0e")]
    [InlineData("depth", "paper", "light", "#f3eee3")]
    [InlineData("airy", "contrast", "light", "#ffffff")]
    public void A_person_who_chose_light_or_dark_gets_one_colour(string look, string scheme, string theme, string colour)
        => Assert.Equal($"<meta name=\"theme-color\" content=\"{colour}\" />", AppLook.ThemeColorMetas(look, scheme, theme));

    [Fact]
    public void The_system_choice_and_the_pages_without_a_person_get_both_by_media()
    {
        var metas = AppLook.ThemeColorMetas("airy", null, null);
        Assert.Contains("media=\"(prefers-color-scheme: light)\" content=\"#eee6e7\"", metas);
        Assert.Contains("media=\"(prefers-color-scheme: dark)\" content=\"#1a1315\"", metas);
        Assert.Equal(metas, AppLook.ThemeColorMetas("airy", "standard", "system"));
    }

    [Fact]
    public void An_unknown_look_is_the_default_one()
        => Assert.Equal(AppLook.BarColours(AppLook.Default, null), AppLook.BarColours("glitter", null));

    /// <summary>The colour of a project is right in the first frame only when app.css has its rule (the toolkit sets it later): a new colour of the palette needs one.</summary>
    [Fact]
    public void Every_colour_of_the_palette_has_its_rule_for_the_first_frame()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatDo.slnx")))
        {
            dir = dir.Parent;
        }

        var css = File.ReadAllText(Path.Combine(dir!.FullName, "src", "MatDo.Web", "wwwroot", "css", "app.css"));
        Assert.All(ProjectService.Colors, c => Assert.Contains($".mat-icon[data-colour=\"{c.Value}\" i] {{ --mat-swatch: {c.Value}; }}", css));
    }
}
