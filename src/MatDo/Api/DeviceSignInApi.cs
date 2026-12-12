using System.Threading.RateLimiting;
using MatDo.Services;
using MatDo.Services.Apps;
using Microsoft.AspNetCore.RateLimiting;

namespace MatDo.Api;

/// <summary>
/// The sign-in of a device to the API for apps of the standalone MatDo (no token yet): <c>device/start</c> and <c>device/poll</c> (RFC 8628 in short); the person
/// allows the code on <c>/Account/Apps/Link</c>. How a device signs in is the host's, not MatDo.Web's (MatDesign docs/PRODUCT-MODULES.md section 3).
/// </summary>
public static class DeviceSignInApi
{
    /// <summary>The rate limit of the sign-in (start and poll): per address.</summary>
    public const string SignInPolicy = "appsignin";

    /// <summary>The sign-in per address: 30 a minute (start and a poll every 3 s).</summary>
    public static void AddRateLimit(RateLimiterOptions o)
        => o.AddPolicy(SignInPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public static void MapDeviceSignIn(this RouteGroupBuilder api)
    {
        api.MapPost("device/start", async (HttpContext http, AppDeviceService devices, InstanceService instance) =>
        {
            if (await AppsApi.BodyAsync(http) is not { } body)
            {
                return AppsApi.BadBody();
            }

            var url = (await instance.SettingsAsync()).PublicUrl ?? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
            return Results.Json(await devices.StartAsync(AppsApi.Text(body, "client"), AppsApi.Text(body, "deviceName"), url, http.RequestAborted), AppsApi.Json);
        }).AllowAnonymous().RequireRateLimiting(SignInPolicy);

        api.MapPost("device/poll", async (HttpContext http, AppDeviceService devices) =>
        {
            if (await AppsApi.BodyAsync(http) is not { } body)
            {
                return AppsApi.BadBody();
            }

            var poll = await devices.PollAsync(AppsApi.Text(body, "deviceCode"), http.RequestAborted);
            return poll.State switch
            {
                DevicePollState.Pending => AppsApi.Error(StatusCodes.Status428PreconditionRequired, "authorization_pending", L("Api.Apps.Pending")),
                DevicePollState.Token => Results.Json(new { token = poll.Token, accountName = poll.AccountName }, AppsApi.Json),
                DevicePollState.Denied => AppsApi.Error(StatusCodes.Status400BadRequest, "access_denied", L("Api.Apps.Denied")),
                _ => AppsApi.Error(StatusCodes.Status400BadRequest, "expired_token", L("Api.Apps.Expired")),
            };
        }).AllowAnonymous().RequireRateLimiting(SignInPolicy);
    }

    private static string L(string key, params object[] args) => Localization.Text.T(key, args);
}
