using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The API for apps from the side of an app (ThixDo): the device sign-in as a device and a person in the browser do it, and a client with the bearer token.
/// Every client comes from an address of its own (<c>X-Forwarded-For</c>), so the rate limits count it alone.
/// </summary>
public sealed class AppKit(MatDoFactory site)
{
    private static int _next;

    public const string Prefix = "/api/apps/v1/";

    public MatDoFactory Site => site;

    /// <summary>A person with an account and a browser signed in (the administrator of the factory, or a new person).</summary>
    public async Task<(long Id, Browser Browser)> PersonAsync(string? email = null, string name = "Anna", string password = "Correct-Horse-43")
    {
        if (email is null)
        {
            email = MatDoFactory.AdminEmail;
            password = MatDoFactory.AdminPassword;
        }
        else
        {
            await WithAsync(async s =>
            {
                var (user, error) = await s.GetRequiredService<Services.AccountService>().RegisterAsync(email, name, password);
                Assert.True(user is not null, error?.Message);
            });
        }

        var browser = new Browser(site);
        var signedIn = await browser.SignInAsync("/Account/Login", email, password);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        var id = await WithAsync(s => Task.FromResult(s.GetRequiredService<AppDbContext>().Users.Single(u => u.Email == email).Id));
        return (id, browser);
    }

    public HttpClient Client(string? token = null)
    {
        var client = site.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var n = Interlocked.Increment(ref _next);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.77.{n / 250 % 250}.{n % 250 + 1}");
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    public static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    public static async Task<JsonNode> ReadAsync(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    public async Task<(JsonNode Start, HttpClient Device)> StartAsync(string client = "thixdo", string device = "ANNA-PC")
    {
        var http = Client();
        var response = await http.PostAsync(Prefix + "device/start", Json(new { client, deviceName = device }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ReadAsync(response), http);
    }

    public static Task<HttpResponseMessage> PollAsync(HttpClient device, JsonNode start)
        => device.PostAsync(Prefix + "device/poll", Json(new { deviceCode = (string)start["deviceCode"]! }));

    /// <summary>The person decides on the page of the link (the form with its anti-forgery token).</summary>
    public static async Task<HttpResponseMessage> DecideAsync(Browser browser, string userCode, bool allow)
    {
        var page = await browser.GetAsync("/Account/Apps/Link?code=" + Uri.EscapeDataString(userCode));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        return await browser.PostAsync("/Account/Apps/Link?handler=" + (allow ? "Allow" : "Deny"), new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Browser.Antiforgery(html),
            ["Code"] = userCode,
        });
    }

    /// <summary>The whole sign-in: start, allow in the browser, poll → the token.</summary>
    public async Task<string> TokenAsync(Browser browser, string client = "thixdo", string device = "ANNA-PC")
    {
        var (start, http) = await StartAsync(client, device);
        var decided = await DecideAsync(browser, (string)start["userCode"]!, allow: true);
        Assert.Equal(HttpStatusCode.Redirect, decided.StatusCode);
        var poll = await PollAsync(http, start);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        return (string)(await ReadAsync(poll))["token"]!;
    }

    public async Task<T> WithAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = site.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    public async Task WithAsync(Func<IServiceProvider, Task> work)
    {
        using var scope = site.Services.CreateScope();
        await work(scope.ServiceProvider);
    }
}

public static class HttpExtensions
{
    public static Task<HttpResponseMessage> PatchJsonAsync(this HttpClient http, string path, object body)
        => http.SendAsync(new HttpRequestMessage(HttpMethod.Patch, path) { Content = AppKit.Json(body) });

    public static Task<HttpResponseMessage> PostJsonAsync(this HttpClient http, string path, object body) => http.PostAsync(path, AppKit.Json(body));
}
