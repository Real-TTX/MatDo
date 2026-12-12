using System.Net;
using MatDo.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// A request that names no handler of a page (a POST without <c>?handler=</c>, a handler the page does not have) is not found – Razor Pages would draw the
/// page without loading what it shows (it was a 500 on <c>/Teams/Members</c>); the handlers of the page still work.
/// </summary>
public sealed class PageHandlerTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    [DbFact]
    public async Task A_post_without_a_handler_of_the_page_is_not_found_instead_of_a_500()
    {
        var (anna, browser) = await kit.PersonAsync("ph-anna1@example.com", "Anna");
        await kit.PersonAsync("ph-ben1@example.com", "Ben");
        var team = await kit.WithAsync(s => s.GetRequiredService<TeamService>().CreateAsync(anna, "WG", null, "#299438"));

        var page = await browser.GetAsync($"/Teams/Members?id={team.Id}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        var token = Browser.Antiforgery(html);

        var bare = await browser.PostAsync($"/Teams/Members?id={team.Id}", new() { ["__RequestVerificationToken"] = token, ["Email"] = "ph-ben1@example.com" });
        Assert.Equal(HttpStatusCode.NotFound, bare.StatusCode);
        var unknown = await browser.PostAsync($"/Teams/Members?id={team.Id}&handler=Nothing", new() { ["__RequestVerificationToken"] = token });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var noId = await browser.PostAsync("/Teams/Members", new() { ["__RequestVerificationToken"] = token });
        Assert.Equal(HttpStatusCode.NotFound, noId.StatusCode);

        // the page's own handler still adds the member
        var added = await browser.PostAsync($"/Teams/Members?id={team.Id}&handler=Add", new() { ["__RequestVerificationToken"] = token, ["Email"] = "ph-ben1@example.com" });
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(2, (await kit.WithAsync(s => s.GetRequiredService<TeamService>().MembersAsync(team.Id))).Count);

        // a page with only a GET handler (Upcoming): no 500 either
        var upcoming = await browser.PostAsync("/Upcoming", new() { ["__RequestVerificationToken"] = token });
        Assert.Equal(HttpStatusCode.NotFound, upcoming.StatusCode);
    }
}
