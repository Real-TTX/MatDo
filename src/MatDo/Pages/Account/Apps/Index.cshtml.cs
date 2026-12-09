using MatDo.Localization;
using MatDo.Services.Apps;
using Microsoft.AspNetCore.Mvc;

namespace MatDo.Pages.Account.Apps;

/// <summary>
/// "Verbundene Apps" (settings): the devices that signed in to the API for apps (ThixDo on a computer or a phone) with the app, the device, when it was connected and
/// last used; "Trennen" ends its token at once (the app answers 401 and signs the list out).
/// </summary>
public sealed class IndexModel(AppDeviceService devices) : AppPageModel
{
    public List<ConnectedApp> Devices { get; private set; } = [];

    public string Zone => Me.TimeZone;

    public async Task OnGetAsync() => Devices = await devices.ListAsync(UserId, HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostDisconnectAsync(long id)
    {
        if (await devices.RevokeAsync(UserId, id, HttpContext.RequestAborted) is { } name)
        {
            Flash(Text.T("Apps.Disconnected", name));
        }

        return LocalRedirect("/Account/Apps");
    }
}
