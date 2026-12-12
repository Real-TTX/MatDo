using MatCloud.Modules;
using MatDo.Api;
using MatDo.Data;
using MatDo.Hosting;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.EntityFrameworkCore;

namespace MatDo.CloudModule;

/// <summary>
/// MatDo in MatCloud (MatDesign docs/PRODUCT-MODULES.md): the module <c>do</c> is MatDo.Web, hosted a second time. This adapter only translates: MatCloud's
/// accounts become MatDo's people (<see cref="CloudDoHost"/>), MatDo.Web's pages live under <c>/Do</c>, its app API under <c>/api/v1/do</c> behind MatCloud's
/// device tokens of the app <c>do</c>, its browser API and live updates under <c>/live/do</c>, the webhook under <c>/api/v1/do/webhook</c>. Usage and erasure
/// are MatDo's. The items of the old <c>/Do</c> (the general sync of <c>do</c>) move into MatDo at the first visit of an account (<see cref="DoImport"/>);
/// only <c>libraries</c> stays there (<see cref="SyncCollections"/>).
/// </summary>
public sealed class DoModule : ICloudModule
{
    public const string Id = "do";

    public const string HomePath = "/Do";

    public string AppId => Id;

    public string Home => HomePath;

    public string Icon => "check-square";

    public string MenuTitle => "Aufgaben";

    public string MenuPartial => "_DoCloudMenu";

    public IReadOnlyList<string> SyncCollections => [DoImport.Libraries];

    /// <summary>MatDo's own stylesheet after MatCloud's MatUi (its scripts come with its pages' layout, _MatDoLayout).</summary>
    public IReadOnlyList<string> Stylesheets => ["/_content/MatDo.Web/css/app.css"];

    public IReadOnlyList<Type> DbContexts => [typeof(MatDoDb)];

    public void AddServices(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<IDoHost, CloudDoHost>();
        services.AddMatDoWeb(o =>
        {
            o.BrowserApi = "/live/do";
            o.AppApi = "/api/v1/do";
            o.Webhook = "/api/v1/do/webhook";
        });
        // MatDo's rate limits (the calls of a device per token, the webhook per token) join the host's
        services.Configure<Microsoft.AspNetCore.RateLimiting.RateLimiterOptions>(o => o.AddMatDoRateLimits());
        services.AddScoped<DoImport>();
        services.AddScoped<DoPersonFilter>();
        services.AddScoped<DoCulture>();
    }

    public void ConfigurePages(PageConventionCollection conventions)
    {
        conventions.PrefixPages(HomePath);
        conventions.AddFolderApplicationModelConvention("/", model =>
        {
            if (MatDoWeb.PageNames.Contains(model.ViewEnginePath))
            {
                model.Filters.Add(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(DoCulture)));
                model.Filters.Add(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(DoPersonFilter)));
            }
        });
    }

    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // MatDo's endpoints in the host's language (DoCulture); the app API answers in it too unless the person chose another
        var mine = routes.MapGroup(string.Empty).AddEndpointFilter(DoCulture.EndpointAsync);
        mine.MapMatDoWeb();
        var devices = routes.ServiceProvider.GetRequiredService<IDeviceRoutes>();
        mine.AppsGroup().MapAppsApi(group => devices.ForApp(group, Id).AddEndpointFilter(DoPersonFilter.EndpointAsync));
        DoRedirects.Map(routes);
    }

    public async Task<int> MaintainAsync(IServiceProvider services, CancellationToken ct)
    {
        var cleaned = await services.GetRequiredService<DoHousekeeping>().CleanUpAsync(DateTime.UtcNow, ct);
        return cleaned.Tasks + cleaned.Comments + cleaned.LegacyIds;
    }

    public async Task DeleteDataAsync(IServiceProvider services, long userId, CancellationToken ct)
    {
        await services.GetRequiredService<PersonDataService>().EraseAsync(userId, ct);
        await services.GetRequiredService<IGeneralSync>().DeleteAsync(userId, Id, ct);
    }

    public async Task<AppUsage> UsageAsync(IServiceProvider services, long userId, CancellationToken ct)
        => DoUsage.Add(await DoUsage.OfAsync(services.GetRequiredService<MatDoDb>(), userId, ct), await services.GetRequiredService<IGeneralSync>().UsageAsync(userId, Id, ct));

    public async Task<AppUsage> TotalUsageAsync(IServiceProvider services, CancellationToken ct)
        => DoUsage.Add(await DoUsage.OfAsync(services.GetRequiredService<MatDoDb>(), null, ct), await services.GetRequiredService<IGeneralSync>().TotalUsageAsync(Id, ct));
}

/// <summary>What an account keeps in MatDo: its rows (personal projects, sections, tasks, labels, comments, keywords) and their text, roughly in bytes; never what.</summary>
public static class DoUsage
{
    public static async Task<AppUsage> OfAsync(MatDoDb db, long? personId, CancellationToken ct)
    {
        var projects = db.Projects.IgnoreQueryFilters().Where(p => personId == null || (p.OwnerId == personId && p.TeamId == null));
        var tasks = db.Tasks.IgnoreQueryFilters().Where(t => projects.Any(p => p.Id == t.ProjectId));
        var items = await projects.LongCountAsync(ct)
                    + await tasks.LongCountAsync(ct)
                    + await db.Labels.IgnoreQueryFilters().LongCountAsync(l => personId == null || l.OwnerId == personId, ct)
                    + await db.Comments.IgnoreQueryFilters().LongCountAsync(c => personId == null || c.AuthorId == personId, ct)
                    + await db.Keywords.IgnoreQueryFilters().LongCountAsync(k => personId == null || k.UserId == personId, ct);
        var bytes = await tasks.SumAsync(t => (long)(t.Content.Length + (t.Description == null ? 0 : t.Description.Length)), ct) * 2;
        var last = await tasks.MaxAsync(t => (DateTime?)t.UpdateDate, ct);
        return new AppUsage(items, bytes, last);
    }

    public static AppUsage Add(AppUsage a, AppUsage b)
        => new(a.Items + b.Items, a.Bytes + b.Bytes, a.LastChange is null ? b.LastChange : b.LastChange is null ? a.LastChange : a.LastChange > b.LastChange ? a.LastChange : b.LastChange);
}
