using System.Globalization;
using MatCloud.Modules;
using MatDo.Localization;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MatDo.CloudModule;

/// <summary>
/// MatDo speaks the language of its host: MatCloud sets no request culture of its own (its texts are German), so MatDo's pages and endpoints take
/// <see cref="IModuleShell.Language"/> as the UI culture of the request – around the whole page with its rendering (a resource filter) and around every
/// call of MatDo's endpoints.
/// </summary>
public sealed class DoCulture(IModuleShell shell) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        CultureInfo.CurrentUICulture = Languages.UiCulture(shell.Language);
        await next();
    }

    public static ValueTask<object?> EndpointAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        CultureInfo.CurrentUICulture = Languages.UiCulture(context.HttpContext.RequestServices.GetRequiredService<IModuleShell>().Language);
        return next(context);
    }
}
