using MatDo.Controls;
using MatDo.Localization;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc;

namespace MatDo.Pages.Admin;

/// <summary>
/// The settings of the installation (registration, public address, the look of MatUi) and what is in it; the same values as the platform API (<see cref="InstanceService"/>).
/// An address that <c>MAT_PUBLIC_URL</c> sets is shown read-only.
/// </summary>
public sealed class SystemModel(InstanceService instance) : AppPageModel
{
    [BindProperty] public bool RegistrationOpen { get; set; }

    [BindProperty] public string PublicUrl { get; set; } = string.Empty;

    /// <summary>The look of MatUi for everybody (COLOR-12): standard, depth or airy.</summary>
    [BindProperty] public string Look { get; set; } = AppLook.Default;

    public List<Choice> Looks { get; } = AppLook.All.Select(l => new Choice(l, Text.T("System.Look." + char.ToUpperInvariant(l[0]) + l[1..]))).ToList();

    /// <summary><c>MAT_PUBLIC_URL</c> sets the public address.</summary>
    public bool PublicUrlFixed => instance.PublicUrlFixed;

    public InstanceSnapshot Counts { get; private set; } = null!;

    public string Database { get; private set; } = string.Empty;

    public async Task OnGetAsync()
    {
        var (open, url) = await instance.SettingsAsync();
        RegistrationOpen = open;
        PublicUrl = url ?? string.Empty;
        Look = await instance.LookAsync();
        await LoadAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        // a fixed address is not posted (the field is read-only) and stays as it is
        if (await instance.SaveSettingsAsync(RegistrationOpen, PublicUrl) is { } problem)
        {
            ModelState.AddModelError(nameof(PublicUrl), problem);
            await LoadAsync();
            return Page();
        }

        await instance.SaveLookAsync(Look);
        Flash(Text.T("Common.Saved"));
        return LocalRedirect("/Admin/System");
    }

    private async Task LoadAsync()
    {
        if (PublicUrlFixed)
        {
            PublicUrl = (await instance.SettingsAsync()).PublicUrl ?? string.Empty;
        }

        Counts = await instance.SnapshotAsync();
        Database = instance.DatabaseName();
    }
}
