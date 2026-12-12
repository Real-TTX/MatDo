using MatCloud.Modules;
using MatDo.Data;
using MatDo.Services.Import;

namespace MatDo.CloudModule;

/// <summary>
/// The addresses of the old <c>/Do</c> lead to MatDo's pages (MatDesign docs/PRODUCT-MODULES.md section 1, "Paths"): an old id (a key of the general sync) is
/// looked up in MatDo's old keys of the account (<see cref="ListImportService.NewIdAsync"/>); an unknown one, or one after 90 days, leads to the list instead.
/// <c>/Do/Inbox</c>, <c>/Do/Upcoming</c>, <c>/Do/Labels</c> and <c>/Do/Projects</c> are MatDo's own addresses already.
/// </summary>
public static class DoRedirects
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var old = routes.MapGroup(DoModule.HomePath).RequireAuthorization().ExcludeFromDescription();
        old.MapGet(string.Empty, (LinkGenerator links, HttpContext http) => To(links, http, "/Today"));
        old.MapGet("/Search", (string? q, LinkGenerator links, HttpContext http) => To(links, http, "/Tasks/Index", new { q }));
        // "page" is the route value of Razor Pages itself: the pager's query is written by hand
        old.MapGet("/Completed", (int? page, LinkGenerator links, HttpContext http)
            => Results.Redirect(links.GetPathByPage(http, "/Tasks/Completed") + (page is > 1 ? "?page=" + page.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty)));
        old.MapGet("/Add", (LinkGenerator links, HttpContext http) => To(links, http, "/Today", new { qa = "qa-today" }, "qa-today"));
        old.MapGet("/Act", (LinkGenerator links, HttpContext http) => To(links, http, "/Today"));
        old.MapGet("/Task", (string? id, HttpContext http) => ByIdAsync(http, LegacyKind.Task, id, "/Tasks/Edit", "/Today"));
        old.MapGet("/Label", (string? id, HttpContext http) => ByIdAsync(http, LegacyKind.Label, id, "/Labels/View", "/Labels/Index"));
        old.MapGet("/LabelEdit", (string? id, HttpContext http) => ByIdAsync(http, LegacyKind.Label, id, "/Labels/Edit", "/Labels/Edit"));
        old.MapGet("/Project", (string? id, string? cal, string? date, string? day, HttpContext http)
            => ByIdAsync(http, LegacyKind.Project, id, "/Projects/View", "/Projects/Index", new { cal, date, day }));
        old.MapGet("/ProjectEdit", (string? id, HttpContext http) => ByIdAsync(http, LegacyKind.Project, id, "/Projects/Edit", "/Projects/Edit"));
    }

    private static IResult To(LinkGenerator links, HttpContext http, string page, object? values = null, string? fragment = null)
        => Results.Redirect((links.GetPathByPage(http, page, values: values) ?? "/") + (fragment is null ? string.Empty : "#" + fragment));

    private static async Task<IResult> ByIdAsync(HttpContext http, LegacyKind kind, string? id, string page, string fallback, object? more = null)
    {
        var services = http.RequestServices;
        var links = services.GetRequiredService<LinkGenerator>();
        var actor = services.GetRequiredService<ICloudAccounts>().Current;
        long? found = actor is null || string.IsNullOrEmpty(id) ? null
            : await services.GetRequiredService<ListImportService>().NewIdAsync(actor.UserId, kind, id, http.RequestAborted);
        if (found is not { } newId)
        {
            return To(links, http, fallback);
        }

        var values = new RouteValueDictionary { ["id"] = newId };
        foreach (var (key, value) in new RouteValueDictionary(more))
        {
            values[key] = value;
        }

        return Results.Redirect(links.GetPathByPage(http, page, values: values) ?? "/");
    }
}
