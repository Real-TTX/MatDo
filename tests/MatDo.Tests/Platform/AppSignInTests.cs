using System.Net;
using System.Text;
using MatDo.Data;
using MatDo.Services.Apps;
using MatDo.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The device sign-in of the API for apps on a real database, as MatKit's <c>DeviceSignIn</c> speaks it: 428 while waiting, the token once (200), 400 with
/// <c>access_denied</c> or <c>expired_token</c>; the page of the link; replacing a device; "Trennen" and a switched-off person end the token (401).
/// </summary>
public sealed class AppSignInTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private readonly AppKit kit = new(site);

    [DbFact]
    public async Task A_device_waits_is_allowed_gets_its_token_once_and_the_token_works()
    {
        var (_, browser) = await kit.PersonAsync();
        var (start, device) = await kit.StartAsync("matdo-ios", "Annas iPhone");
        Assert.Matches("^[A-Z]{4}-[0-9]{4}$", (string)start["userCode"]!);
        Assert.Equal(3, (int)start["interval"]!);
        Assert.Equal(600, (int)start["expiresIn"]!);
        Assert.EndsWith("/Account/Apps/Link?code=" + (string)start["userCode"]!, (string)start["verificationUrl"]!);

        var waiting = await AppKit.PollAsync(device, start);
        Assert.Equal((HttpStatusCode)428, waiting.StatusCode);
        Assert.Equal("authorization_pending", (string)(await AppKit.ReadAsync(waiting))["error"]!);

        // the page shows the app, the device and the code
        var page = await (await browser.GetAsync("/Account/Apps/Link?code=" + ((string)start["userCode"]!).ToLowerInvariant().Replace("-", string.Empty))).Content.ReadAsStringAsync();
        Assert.Contains("Annas iPhone", page);
        Assert.Contains((string)start["userCode"]!, page);
        Assert.Matches("MatDo f.{1,8}r iPhone", page);

        var allowed = await AppKit.DecideAsync(browser, (string)start["userCode"]!, allow: true);
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
        Assert.Equal("/Account/Apps", Browser.PathOf(allowed.Headers.Location!));

        var poll = await AppKit.PollAsync(device, start);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        var answer = await AppKit.ReadAsync(poll);
        var token = (string)answer["token"]!;
        Assert.StartsWith("mdo_", token);
        Assert.Equal("Administrator", (string)answer["accountName"]!);

        // only once
        var again = await AppKit.PollAsync(device, start);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("expired_token", (string)(await AppKit.ReadAsync(again))["error"]!);

        var me = await kit.Client(token).GetAsync(AppKit.Prefix + "me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(MatDoFactory.AdminEmail, (string)(await AppKit.ReadAsync(me))["email"]!);

        // only the hash is kept, and the device shows on the page
        var stored = await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().AppDevices.AsNoTracking().SingleAsync(d => d.DeviceName == "Annas iPhone"));
        Assert.Equal(AppDeviceService.Hash(token), stored.TokenHash);
        Assert.DoesNotContain(token, stored.TokenHash);
        var list = await (await browser.GetAsync("/Account/Apps")).Content.ReadAsStringAsync();
        Assert.Contains("Annas iPhone", list);
        Assert.Matches("MatDo f.{1,8}r iPhone", list);
    }

    [DbFact]
    public async Task A_denied_device_gets_access_denied()
    {
        var (_, browser) = await kit.PersonAsync();
        var (start, device) = await kit.StartAsync();
        var denied = await AppKit.DecideAsync(browser, (string)start["userCode"]!, allow: false);
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);

        var poll = await AppKit.PollAsync(device, start);
        Assert.Equal(HttpStatusCode.BadRequest, poll.StatusCode);
        var body = await AppKit.ReadAsync(poll);
        Assert.Equal("access_denied", (string)body["error"]!);
        Assert.False(string.IsNullOrEmpty((string?)body["message"]));
    }

    [DbFact]
    public async Task An_expired_or_unknown_code_is_expired_and_the_page_asks_for_the_code()
    {
        var (_, browser) = await kit.PersonAsync();
        var (start, device) = await kit.StartAsync();
        var code = (string)start["userCode"]!;
        await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().AppDeviceCodes.Where(d => d.UserCode == code)
            .ExecuteUpdateAsync(x => x.SetProperty(d => d.ExpiresDate, DateTime.UtcNow.AddSeconds(-1))));

        var poll = await AppKit.PollAsync(device, start);
        Assert.Equal(HttpStatusCode.BadRequest, poll.StatusCode);
        Assert.Equal("expired_token", (string)(await AppKit.ReadAsync(poll))["error"]!);

        var page = await (await browser.GetAsync("/Account/Apps/Link?code=" + code)).Content.ReadAsStringAsync();
        Assert.Contains("name=\"Code\"", page);
        Assert.DoesNotContain("handler=Allow", page);

        var unknown = await device.PostAsync(AppKit.Prefix + "device/poll", AppKit.Json(new { deviceCode = "nothing" }));
        Assert.Equal("expired_token", (string)(await AppKit.ReadAsync(unknown))["error"]!);
    }

    [DbFact]
    public async Task The_same_device_signing_in_again_replaces_the_old_one_and_disconnecting_ends_it()
    {
        var (userId, browser) = await kit.PersonAsync();
        var first = await kit.TokenAsync(browser, "thixdo", "BUERO-PC");
        var second = await kit.TokenAsync(browser, "thixdo", "BUERO-PC");
        var other = await kit.TokenAsync(browser, "matdo-ios", "BUERO-PC");

        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client(first).GetAsync(AppKit.Prefix + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client(second).GetAsync(AppKit.Prefix + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client(other).GetAsync(AppKit.Prefix + "me")).StatusCode);
        Assert.Equal(2, await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().AppDevices.CountAsync(d => d.UserId == userId && d.DeviceName == "BUERO-PC")));

        // "Trennen" on the page
        var id = await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().AppDevices.Where(d => d.TokenHash == AppDeviceService.Hash(second)).Select(d => d.Id).SingleAsync());
        var html = await (await browser.GetAsync("/Account/Apps")).Content.ReadAsStringAsync();
        Assert.Contains("Disconnect", html);
        var gone = await browser.PostAsync($"/Account/Apps?handler=Disconnect&id={id}", new Dictionary<string, string> { ["__RequestVerificationToken"] = Browser.Antiforgery(html) });
        Assert.Equal(HttpStatusCode.Redirect, gone.StatusCode);

        var refused = await kit.Client(second).GetAsync(AppKit.Prefix + "me");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("unauthorized", (string)(await AppKit.ReadAsync(refused))["error"]!);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client(other).GetAsync(AppKit.Prefix + "me")).StatusCode);
    }

    [DbFact]
    public async Task No_token_a_wrong_token_a_cookie_or_a_switched_off_person_answer_401()
    {
        var (_, admin) = await kit.PersonAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client().GetAsync(AppKit.Prefix + "changes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client("mdo_nothing").GetAsync(AppKit.Prefix + "changes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync(AppKit.Prefix + "me")).StatusCode);

        var (userId, browser) = await kit.PersonAsync("kim@example.com", "Kim");
        var token = await kit.TokenAsync(browser, "thixdo", "KIM-PC");
        Assert.Equal(HttpStatusCode.OK, (await kit.Client(token).GetAsync(AppKit.Prefix + "me")).StatusCode);

        await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().Users.Where(u => u.Id == userId).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, false)));
        MatDo.Services.SessionService.Invalidate();
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client(token).GetAsync(AppKit.Prefix + "me")).StatusCode);
    }

    [DbFact]
    public async Task The_link_page_comes_back_after_the_sign_in()
    {
        var (start, _) = await kit.StartAsync("thixdo", "LAPTOP");
        var code = (string)start["userCode"]!;
        var browser = new Browser(site);
        var page = await browser.GetAsync("/Account/Apps/Link?code=" + code);
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        var login = Browser.PathOf(page.Headers.Location!);
        Assert.StartsWith("/Account/Login", login);
        Assert.Contains(Uri.EscapeDataString("/Account/Apps/Link?code=" + code), login);

        var signedIn = await browser.SignInAsync(login, MatDoFactory.AdminEmail, MatDoFactory.AdminPassword);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal("/Account/Apps/Link?code=" + code, Browser.PathOf(signedIn.Headers.Location!));
        Assert.Contains("LAPTOP", await (await browser.GetAsync("/Account/Apps/Link?code=" + code)).Content.ReadAsStringAsync());
    }

    [DbFact]
    public async Task A_new_person_who_never_was_here_can_allow_a_device_for_their_own_account()
    {
        var (_, browser) = await kit.PersonAsync("neu@example.com", "Neu");
        var token = await kit.TokenAsync(browser, "thixdo", "NEU-PC");
        var me = await AppKit.ReadAsync(await kit.Client(token).GetAsync(AppKit.Prefix + "me"));
        Assert.Equal("neu@example.com", (string)me["email"]!);
        Assert.Equal("Neu", (string)me["name"]!);
    }

    [DbFact]
    public async Task The_export_names_the_connected_apps_but_never_a_hash_and_the_erasure_takes_them()
    {
        var (userId, browser) = await kit.PersonAsync("lea@example.com", "Lea");
        var token = await kit.TokenAsync(browser, "matdo-ios", "Leas iPhone");
        var json = Encoding.UTF8.GetString(await kit.WithAsync(s => s.GetRequiredService<AccountDataService>().ExportAsync(userId)));
        Assert.Contains("Leas iPhone", json);
        Assert.Contains("connectedApps", json);
        Assert.Contains("appSignIns", json);
        Assert.DoesNotContain(AppDeviceService.Hash(token), json);
        Assert.DoesNotContain("tokenHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("deviceCodeHash", json, StringComparison.OrdinalIgnoreCase);

        await kit.WithAsync(s => s.GetRequiredService<AccountDataService>().EraseAsync(userId));
        Assert.False(await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().AppDevices.AnyAsync(d => d.UserId == userId)));
        Assert.False(await kit.WithAsync(s => s.GetRequiredService<AppDbContext>().AppDeviceCodes.AnyAsync(d => d.UserId == userId)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.Client(token).GetAsync(AppKit.Prefix + "me")).StatusCode);
    }
}

/// <summary>With MatIdentity: the page of the link sends to MatIdentity and, after its callback, comes back with the code.</summary>
public sealed class AppSignInIdentityTests(IdentityFactory site) : IClassFixture<IdentityFactory>
{
    [DbFact]
    public async Task The_link_page_works_after_a_sign_in_through_matidentity()
    {
        var kit = new AppKit(site);
        var (start, device) = await kit.StartAsync("matdo-ios", "Kims iPhone");
        var code = (string)start["userCode"]!;
        var link = "/Account/Apps/Link?code=" + code;

        var browser = new Browser(site);
        var first = await browser.GetAsync(link);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        var login = await browser.GetAsync(Browser.PathOf(first.Headers.Location!));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith(IdentityFactory.Authority + "/connect/authorize", login.Headers.Location!.OriginalString);

        // the callback of MatIdentity comes back to the page with the code
        var (target, http) = await MatIdentity.SignInAsync(site, new MatPlatform.MatIdentityPerson(
            "sub-kim", "kim@example.com", "Kim", "kim", null, "the-id-token", new System.Security.Claims.ClaimsPrincipal()) { SessionId = "sid-kim" }, link);
        Assert.Equal(link, target);
        var signedIn = new Browser(site);
        signedIn.Take(http.Response);
        var allowed = await AppKit.DecideAsync(signedIn, code, allow: true);
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);

        var poll = await AppKit.PollAsync(device, start);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Equal("Kim", (string)(await AppKit.ReadAsync(poll))["accountName"]!);
    }
}
