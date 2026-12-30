using System.Threading.RateLimiting;
using MatDo.Api;
using MatDo.Data;
using MatDo.Localization;
using MatDo.Services;
using MatDo.Services.Apps;
using MatDo.Services.Notifications;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace MatDo.Hosting;

/// <summary>
/// What a host does to carry MatDo (MatDesign docs/PRODUCT-MODULES.md section 1): register its services next to its own <see cref="IDoHost"/>, add its rate limits,
/// run its migrations, map its endpoints. The pages come with the assembly (Razor class library); the host maps its Razor Pages and draws its layout with
/// the partials <c>_MatDoHead</c> and <c>_MatDoShell</c>.
/// </summary>
public static class MatDoWeb
{
    /// <summary>MatDo's services. The host registers its <see cref="IDoHost"/> (scoped) itself.</summary>
    public static IServiceCollection AddMatDoWeb(this IServiceCollection services, Action<DoAddresses>? addresses = null)
    {
        var where = new DoAddresses();
        addresses?.Invoke(where);
        services.AddSingleton(where);

        services.AddDbContext<MatDoDb>((sp, o) => MatDoDb.Use(o, sp.GetRequiredService<IDoHost>().ConnectionString));
        services.AddSingleton<IStringLocalizer<SharedResource>, CatalogLocalizer<SharedResource>>();
        services.AddScoped<CurrentPerson>();
        services.AddScoped<PeopleService>();
        services.AddScoped<PersonDataService>();
        services.AddScoped<ProjectService>();
        services.AddScoped<TaskService>();
        services.AddScoped<AttachmentService>();
        services.AddScoped<QuickAddService>();
        services.AddScoped<TeamService>();
        services.AddScoped<MenuService>();
        services.AddScoped<QuickAddEditor>();
        services.AddScoped<AppSyncService>();
        services.AddScoped<AppEditService>();
        services.AddScoped<AppTeamService>();
        services.AddScoped<DoHousekeeping>();
        services.AddScoped<Services.Import.ListImportService>();
        services.AddScoped<Services.Import.TodoistImportService>();
        services.AddSingleton<LiveService>();
        services.AddScoped<PushService>();
        services.AddHostedService<NotificationService>();
        services.AddHttpClient("push", c => c.Timeout = TimeSpan.FromSeconds(15));
        return services;
    }

    /// <summary>MatDo's rate limits: the webhook per token (60 a minute), the API for apps per token (600 a minute). A refused call of the API for apps answers JSON.</summary>
    public static void AddMatDoRateLimits(this RateLimiterOptions o)
    {
        AppsApi.AddAppsRateLimits(o);
        o.AddPolicy(WebhookApi.Policy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Request.RouteValues["token"]?.ToString() ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    }

    /// <summary>Runs MatDo's migrations (schema matdo, history matdo.__EFMigrationsHistory) on the host's database.</summary>
    public static async Task MigrateMatDoAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MatDoDb>().Database.MigrateAsync(ct);
    }

    /// <summary>The Razor Pages of MatDo.Web, as page names (<c>/Today</c>, <c>/Projects/View</c>): what a host serves of MatDo, and checks against its own pages.</summary>
    public static IReadOnlyList<string> PageNames { get; } = [.. new RazorCompiledItemLoader().LoadItems(typeof(MatDoWeb).Assembly)
        .Where(i => i.Kind == "mvc.1.0.razor-page" && i.Identifier.StartsWith("/Pages/", StringComparison.Ordinal))
        .Select(i => i.Identifier["/Pages".Length..^".cshtml".Length])
        .Order(StringComparer.Ordinal)];

    /// <summary>
    /// Serves MatDo's pages under a base path (<paramref name="prefix"/>, e.g. <c>Do</c>: <c>/Do/Today</c>) and leaves the host's own pages alone; links made with
    /// <c>asp-page</c>/<c>Url.Page</c> follow. A host at <c>/</c> (the standalone MatDo) adds none.
    /// </summary>
    public static void PrefixPages(this PageConventionCollection conventions, string prefix)
    {
        var mine = PageNames.ToHashSet(StringComparer.Ordinal);
        var trimmed = prefix.Trim('/');
        conventions.AddFolderRouteModelConvention("/", model =>
        {
            if (!mine.Contains(model.ViewEnginePath))
            {
                return;
            }

            foreach (var selector in model.Selectors)
            {
                // the pages name their routes from the root (@page "/Today"): the prefix goes in front of the path, not of an override
                if (selector.AttributeRouteModel is { } route)
                {
                    var path = (route.Template ?? string.Empty).TrimStart('~').TrimStart('/');
                    route.Template = path.Length == 0 ? trimmed : trimmed + "/" + path;
                }
            }
        });
    }

    /// <summary>The endpoints of MatDo's pages (the browser API with push, behind the host's sign-in) and the webhook (its token is the key).</summary>
    public static void MapMatDoWeb(this IEndpointRouteBuilder routes)
    {
        routes.MapAppApi();
        routes.MapPushApi();
        routes.MapWebhookApi();
    }
}
