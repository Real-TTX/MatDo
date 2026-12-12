using MatCloud.Modules;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MatDo.CloudModule;

/// <summary>
/// The edge of MatDo in MatCloud, before every page and every call of the app API: only while the app <c>do</c> is on (else 404), the pages only for the
/// browser of the account (a device: 404), the account becomes its person of MatDo at its first visit and its name follows MatCloud's at every visit
/// (<see cref="PeopleService.EnsureAsync"/>), and its old items move in once (<see cref="DoImport"/>).
/// </summary>
public sealed class DoPersonFilter(ICloudAccounts accounts, ICloudAppSwitch apps, PeopleService people, DoImport import) : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var ct = context.HttpContext.RequestAborted;
        if (!await apps.IsEnabledAsync(DoModule.Id, ct) || accounts.Current is { DeviceId: not null })
        {
            context.Result = new Microsoft.AspNetCore.Mvc.NotFoundResult();
            return;
        }

        if (accounts.Current is { } actor)
        {
            await ArriveAsync(actor, ct);
        }

        await next();
    }

    /// <summary>The same for a call of the app API (the device's account; the guard of MatCloud's device routes checked the app already).</summary>
    public static async ValueTask<object?> EndpointAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var filter = http.RequestServices.GetRequiredService<DoPersonFilter>();
        if (http.RequestServices.GetRequiredService<IDeviceRoutes>().ActorOf(http) is { } actor)
        {
            await filter.ArriveAsync(actor, http.RequestAborted);
        }

        return await next(context);
    }

    private async Task ArriveAsync(Actor actor, CancellationToken ct)
    {
        if (await accounts.FindAsync(actor.UserId, ct) is not { } account)
        {
            return;
        }

        var person = CloudDoHost.Person(account);
        await people.EnsureAsync(person, ct: ct);
        await import.RunAsync(actor, person, ct);
    }
}
