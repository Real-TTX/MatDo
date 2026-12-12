using MatDo.Controls;
using MatDo.Data;
using MatDo.Localization;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Pages.Account;

/// <summary>The profile: name, language, time zone, the look, what the quick add may create. The theme button of the menu saves here too (handler Theme).
/// The account keeps the look; name, language, zone and the automatic projects and labels are MatDo's (its person, <see cref="MatDoDb"/>).</summary>
public sealed class IndexModel(AppDbContext db, MatDoDb data) : AppPageModel
{
    [BindProperty] public string DisplayName { get; set; } = string.Empty;

    [BindProperty] public string Language { get; set; } = string.Empty;

    [BindProperty] public string TimeZone { get; set; } = string.Empty;

    [BindProperty] public bool AutoCreateProjects { get; set; }

    [BindProperty] public bool AutoCreateLabels { get; set; }

    [BindProperty] public string Scheme { get; set; } = "standard";

    public string Email { get; private set; } = string.Empty;

    public List<Choice> Zones { get; } = Dates.ZoneIds.Select(z => new Choice(z, z.Replace('_', ' '))).ToList();

    public List<Choice> LanguageChoices { get; } = [new(string.Empty, Text.T("Common.Language.Auto")), .. Languages.Supported.Select(l => new Choice(l.Code, l.Name))];

    public List<Choice> Schemes { get; } =
    [
        new("standard", Text.T("Settings.Scheme.Standard")), new("paper", Text.T("Settings.Scheme.Paper")),
        new("contrast", Text.T("Settings.Scheme.Contrast")), new("oled", Text.T("Settings.Scheme.Oled")),
    ];

    public async Task OnGetAsync()
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == UserId);
        var person = await data.People.AsNoTracking().FirstAsync(p => p.Id == UserId);
        DisplayName = person.DisplayName;
        Language = person.Language;
        TimeZone = person.TimeZone;
        AutoCreateProjects = person.AutoCreateProjects;
        AutoCreateLabels = person.AutoCreateLabels;
        Scheme = user.Scheme;
        Email = user.Email;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await db.Users.FirstAsync(u => u.Id == UserId);
        var person = await data.People.FirstAsync(p => p.Id == UserId);
        Email = user.Email;
        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            ModelState.AddModelError(nameof(DisplayName), Text.T("Account.Name.Required"));
        }

        if (!Dates.IsZone(TimeZone))
        {
            ModelState.AddModelError(nameof(TimeZone), Text.T("Settings.TimeZone.Invalid"));
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        person.DisplayName = DisplayName.Trim().Length > 120 ? DisplayName.Trim()[..120] : DisplayName.Trim();
        person.Language = Languages.IsSupported(Language) ? Languages.Normalize(Language) : string.Empty;
        person.TimeZone = TimeZone;
        person.AutoCreateProjects = AutoCreateProjects;
        person.AutoCreateLabels = AutoCreateLabels;
        user.Scheme = Scheme is "paper" or "contrast" or "oled" ? Scheme : "standard";
        await data.SaveChangesAsync();
        await db.SaveChangesAsync();
        if (person.Language.Length > 0)
        {
            AccountLanguage.SetCookie(Response, person.Language, Request.IsHttps);
        }
        else
        {
            Response.Cookies.Delete(AccountLanguage.CookieName);
        }

        SessionService.Invalidate();

        // the message is written in the language just chosen
        Flash(person.Language.Length > 0 ? Languages.In(person.Language, () => Text.T("Common.Saved")) : Text.T("Common.Saved"));
        return LocalRedirect("/Account");
    }

    /// <summary>The theme button of the menu (system, light, dark), saved per person.</summary>
    public async Task<IActionResult> OnPostThemeAsync(string theme)
    {
        if (theme is "system" or "light" or "dark")
        {
            await db.Users.Where(u => u.Id == UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Theme, theme));
            SessionService.Invalidate();
        }

        return new NoContentResult();
    }
}
