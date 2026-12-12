using System.Globalization;
using System.Text.Json;
using MatDo.Localization;
using MatDo.Services;
using MatDo.Services.Apps;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;

namespace MatDo.Api;

/// <summary>
/// The API for apps, <c>/api/apps/v1</c> (docs/APP-API.md; ThixDo's docs/MATDO-API.md): ThixDo on a computer or a phone opens MatDo as a list. The device signs in
/// in the browser (<c>device/start</c>, <c>device/poll</c>, the page <c>/Account/Apps/Link</c>); every other call carries its bearer token (<c>mdo_…</c>,
/// <see cref="AppTokenHandler"/>) and runs as its person – the cookie of the browser is never accepted here. The bodies are ThixDo's format (camelCase, ids as
/// strings). Errors are JSON <c>{ "error", "message", "field"? }</c> in the person's language: 401 for a token that does not work (any more), 404 for what the person
/// may not see (never 403 for that), 422 with the field for a value that does not fit, 409 for the inbox, 429 for too many calls.
/// The endpoints only read the request and call the services (<see cref="AppDeviceService"/>, <see cref="AppSyncService"/>, <see cref="AppEditService"/>).
/// </summary>
public static class AppsApi
{
    public const string Prefix = "/api/apps/v1";

    /// <summary>The rate limit of the sign-in (start and poll): per address.</summary>
    public const string SignInPolicy = "appsignin";

    /// <summary>The rate limit of the other calls: per token.</summary>
    public const string CallPolicy = "apps";

    /// <summary>camelCase, every property written (also null): the records are ThixDo's format.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const int MaxBody = 1024 * 1024;

    public static void MapAppsApi(this WebApplication app)
    {
        var api = app.MapGroup(Prefix).DisableAntiforgery().AddEndpointFilter(PlainAsync);

        // ---- the sign-in of a device (no token yet) ------------------------------------------------------------------------------------------
        api.MapPost("device/start", async (HttpContext http, AppDeviceService devices, InstanceService instance) =>
        {
            if (await BodyAsync(http) is not { } body)
            {
                return BadBody();
            }

            var url = (await instance.SettingsAsync()).PublicUrl ?? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
            return Results.Json(await devices.StartAsync(Text(body, "client"), Text(body, "deviceName"), url, http.RequestAborted), Json);
        }).AllowAnonymous().RequireRateLimiting(SignInPolicy);

        api.MapPost("device/poll", async (HttpContext http, AppDeviceService devices) =>
        {
            if (await BodyAsync(http) is not { } body)
            {
                return BadBody();
            }

            var poll = await devices.PollAsync(Text(body, "deviceCode"), http.RequestAborted);
            return poll.State switch
            {
                DevicePollState.Pending => Error(StatusCodes.Status428PreconditionRequired, "authorization_pending", L("Api.Apps.Pending")),
                DevicePollState.Token => Results.Json(new { token = poll.Token, accountName = poll.AccountName }, Json),
                DevicePollState.Denied => Error(StatusCodes.Status400BadRequest, "access_denied", L("Api.Apps.Denied")),
                _ => Error(StatusCodes.Status400BadRequest, "expired_token", L("Api.Apps.Expired")),
            };
        }).AllowAnonymous().RequireRateLimiting(SignInPolicy);

        // ---- everything else with a token -----------------------------------------------------------------------------------------------
        var policy = new AuthorizationPolicyBuilder(AppTokenHandler.SchemeName).RequireAuthenticatedUser().Build();
        var my = api.MapGroup(string.Empty).RequireAuthorization(policy).RequireRateLimiting(CallPolicy).AddEndpointFilter(LanguageAsync);

        my.MapGet("me", async (CurrentUser me, AppSyncService sync, CancellationToken ct) => Results.Json(await sync.MeAsync(me.RequiredId, ct), Json));

        my.MapGet("changes", async (string? since, CurrentUser me, AppSyncService sync, CancellationToken ct)
            => Results.Json(await sync.ChangesAsync(me.RequiredId, since, ct), Json));

        my.MapGet("tasks/completed", async (string? before, int? limit, CurrentUser me, AppSyncService sync, CancellationToken ct) =>
        {
            DateTime? until = null;
            if (!string.IsNullOrEmpty(before))
            {
                if (!DateTimeOffset.TryParse(before, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment))
                {
                    return Fail(ApiFailure.Invalid("before", L("Api.Apps.Invalid", "before")));
                }

                until = moment.UtcDateTime;
            }

            return Results.Json(await sync.CompletedAsync(me.RequiredId, until, limit ?? 100, ct), Json);
        });

        // ---- projects and sections ------------------------------------------------------------------------------------------------------
        my.MapPost("projects", (HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await ProjectAsync(await edit.CreateProjectAsync(me.RequiredId, body), me, sync)));
        my.MapPatch("projects/{id}", (string id, HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await ProjectAsync(await edit.PatchProjectAsync(me.RequiredId, n, body), me, sync)));
        my.MapDelete("projects/{id}", async (string id, CurrentUser me, AppEditService edit)
            => ApiId.TryParse(id, out var n) ? Done(await edit.DeleteProjectAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));
        my.MapGet("projects/{id}/members", async (string id, CurrentUser me, AppSyncService sync, CancellationToken ct)
            => ApiId.TryParse(id, out var n) && await sync.MembersAsync(me.RequiredId, n, ct) is { } members ? Results.Json(members, Json) : Fail(ApiFailure.NotFound()));
        my.MapPost("projects/{id}/sections", (string id, HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await ProjectAsync(await edit.AddSectionAsync(me.RequiredId, n, body), me, sync)));
        my.MapPatch("sections/{id}", (string id, HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await ProjectAsync(await edit.PatchSectionAsync(me.RequiredId, n, body), me, sync)));
        my.MapDelete("sections/{id}", async (string id, CurrentUser me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) ? await ProjectAsync(await edit.DeleteSectionAsync(me.RequiredId, n), me, sync) : Fail(ApiFailure.NotFound()));

        // ---- teams (the pages /Teams, /Teams/Members, /Teams/Putzplan) ------------------------------------------------------------------------
        my.MapGet("teams", async (CurrentUser me, AppTeamService teams) => Results.Json(await teams.ListAsync(me.RequiredId), Json));
        my.MapPost("teams", (HttpContext http, CurrentUser me, AppTeamService teams)
            => WithBodyAsync(http, async body => await TeamAsync(await teams.CreateAsync(me.RequiredId, body), me, teams)));
        my.MapPatch("teams/{id}", (string id, HttpContext http, CurrentUser me, AppTeamService teams)
            => WithIdAsync(id, http, async (n, body) => await TeamAsync(await teams.PatchAsync(me.RequiredId, n, body), me, teams)));
        my.MapDelete("teams/{id}", async (string id, CurrentUser me, AppTeamService teams)
            => ApiId.TryParse(id, out var n) ? Done(await teams.DeleteAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));
        my.MapGet("teams/{id}/members", async (string id, CurrentUser me, AppTeamService teams)
            => ApiId.TryParse(id, out var n) && await teams.MembersAsync(me.RequiredId, n) is { } members ? Results.Json(members, Json) : Fail(ApiFailure.NotFound()));
        my.MapPost("teams/{id}/members", (string id, HttpContext http, CurrentUser me, AppTeamService teams)
            => WithIdAsync(id, http, async (n, body) => await MembersAsync(await teams.AddMemberAsync(me.RequiredId, n, body), n, me, teams, StatusCodes.Status201Created)));
        my.MapPatch("teams/{id}/members/{memberId}", (string id, string memberId, HttpContext http, CurrentUser me, AppTeamService teams)
            => ApiId.TryParse(memberId, out var m)
                ? WithIdAsync(id, http, async (n, body) => await MembersAsync(await teams.SetRoleAsync(me.RequiredId, n, m, body), n, me, teams))
                : Task.FromResult(Fail(ApiFailure.NotFound())));
        my.MapDelete("teams/{id}/members/{memberId}", async (string id, string memberId, CurrentUser me, AppTeamService teams)
            => ApiId.TryParse(id, out var n) && ApiId.TryParse(memberId, out var m) ? Done(await teams.RemoveMemberAsync(me.RequiredId, n, m)) : Fail(ApiFailure.NotFound()));
        my.MapGet("teams/{id}/plan", async (string id, string? from, CurrentUser me, AppTeamService teams) =>
        {
            DateOnly? week = null;
            if (!string.IsNullOrEmpty(from))
            {
                if (Dates.ParseIso(from) is not { } day)
                {
                    return Fail(ApiFailure.Invalid("from", L("Api.Apps.Invalid", "from")));
                }

                week = day;
            }

            return ApiId.TryParse(id, out var n) && await teams.PlanAsync(me.RequiredId, n, week, me.Today) is { } plan ? Results.Json(plan, Json) : Fail(ApiFailure.NotFound());
        });

        // ---- labels ---------------------------------------------------------------------------------------------------------------------
        my.MapPost("labels", (HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await LabelAsync(await edit.CreateLabelAsync(me.RequiredId, body), me, sync)));
        my.MapPatch("labels/{id}", (string id, HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await LabelAsync(await edit.PatchLabelAsync(me.RequiredId, n, body), me, sync)));
        my.MapDelete("labels/{id}", async (string id, CurrentUser me, AppEditService edit)
            => ApiId.TryParse(id, out var n) ? Done(await edit.DeleteLabelAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));

        // ---- tasks ----------------------------------------------------------------------------------------------------------------------
        my.MapPost("tasks", (HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await TaskAsync(await edit.CreateTaskAsync(me.RequiredId, body, await SourceAsync(http)), me, sync)));
        my.MapPost("tasks/quick", (HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await TaskAsync(await edit.QuickAsync(me.RequiredId, body, await SourceAsync(http)), me, sync)));
        my.MapPost("tasks/reorder", (HttpContext http, CurrentUser me, AppEditService edit)
            => WithBodyAsync(http, async body => Done(await edit.ReorderAsync(me.RequiredId, body))));
        my.MapPatch("tasks/{id}", (string id, HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await TaskAsync(await edit.PatchTaskAsync(me.RequiredId, n, body), me, sync)));
        my.MapPost("tasks/{id}/complete", async (string id, CurrentUser me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) ? await AfterAsync(await edit.CompleteAsync(me.RequiredId, n, me.Today), n, me, sync) : Fail(ApiFailure.NotFound()));
        my.MapPost("tasks/{id}/reopen", async (string id, CurrentUser me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) ? await AfterAsync(await edit.ReopenAsync(me.RequiredId, n), n, me, sync) : Fail(ApiFailure.NotFound()));
        my.MapDelete("tasks/{id}", async (string id, CurrentUser me, AppEditService edit)
            => ApiId.TryParse(id, out var n) ? Done(await edit.DeleteTaskAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));
        my.MapPost("tasks/{id}/comments", (string id, HttpContext http, CurrentUser me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await AfterAsync(await edit.AddCommentAsync(me.RequiredId, n, body), n, me, sync)));
        my.MapDelete("tasks/{id}/comments/{commentId}", async (string id, string commentId, CurrentUser me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) && ApiId.TryParse(commentId, out var c)
                ? await AfterAsync(await edit.DeleteCommentAsync(me.RequiredId, n, c), n, me, sync)
                : Fail(ApiFailure.NotFound()));

        my.MapPost("parse", (HttpContext http, CurrentUser me, AppEditService edit) => WithBodyAsync(http, async body =>
        {
            try
            {
                return Results.Json(await edit.ParseAsync(me.RequiredId, body.Text("text") ?? string.Empty), Json);
            }
            catch (ApiBodyException ex)
            {
                return Fail(ApiFailure.Invalid(ex.Field, L("Api.Apps.Invalid", ex.Field)));
            }
        }));

        // ---- the live stream: "changed" whenever something the person sees changed elsewhere, a ping every 25 s ---------------------------
        my.MapGet("events", async (HttpContext http, CurrentUser me, LiveService live) =>
        {
            var ct = http.RequestAborted;
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache, no-transform";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
            var (stream, reader) = live.Open(me.RequiredId, me.AppDeviceTab!);
            try
            {
                await http.Response.WriteAsync("retry: 5000\n: open\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
                while (!ct.IsCancellationRequested)
                {
                    var wait = reader.WaitToReadAsync(ct).AsTask();
                    if (await Task.WhenAny(wait, Task.Delay(TimeSpan.FromSeconds(25), ct)) == wait)
                    {
                        if (!await wait)
                        {
                            break;
                        }

                        while (reader.TryRead(out var message))
                        {
                            await http.Response.WriteAsync(message, ct);
                        }
                    }
                    else
                    {
                        await http.Response.WriteAsync(": ping\n\n", ct);
                    }

                    await http.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                // the app went away
            }
            finally
            {
                live.Close(me.RequiredId, stream);
            }
        });
    }

    /// <summary>The rate limits: the sign-in per address (30 a minute: start and a poll every 3 s), the calls per token (600 a minute).</summary>
    public static void AddAppsRateLimits(Microsoft.AspNetCore.RateLimiting.RateLimiterOptions o)
    {
        o.AddPolicy(SignInPolicy, http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        o.AddPolicy(CallPolicy, http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            http.Request.Headers.Authorization.ToString() is { Length: > 0 } token ? AppDeviceService.Hash(token) : http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    }

    /// <summary>A refused call of the API for apps answers JSON like every other error.</summary>
    public static async ValueTask RejectedAsync(Microsoft.AspNetCore.RateLimiting.OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        if (http.Request.Path.StartsWithSegments(Prefix))
        {
            if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            http.Response.ContentType = "application/json; charset=utf-8";
            await http.Response.WriteAsync(JsonSerializer.Serialize(new { error = "rate_limited", message = L("Api.Apps.TooMany") }, Json), ct);
        }
    }

    private static async Task<IResult> AfterAsync(ApiFailure? failure, long taskId, CurrentUser me, AppSyncService sync)
        => failure is not null ? Fail(failure)
            : await sync.TaskAsync(me.RequiredId, taskId) is { } task ? Results.Json(task, Json) : Fail(ApiFailure.NotFound());

    private static async Task<IResult> TaskAsync(ApiOutcome outcome, CurrentUser me, AppSyncService sync)
        => outcome.Failure is { } failure ? Fail(failure)
            : await sync.TaskAsync(me.RequiredId, outcome.Id) is { } task ? Results.Json(task, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> ProjectAsync(ApiOutcome outcome, CurrentUser me, AppSyncService sync)
        => outcome.Failure is { } failure ? Fail(failure)
            : await sync.ProjectAsync(me.RequiredId, outcome.Id) is { } project ? Results.Json(project, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> TeamAsync(ApiOutcome outcome, CurrentUser me, AppTeamService teams)
        => outcome.Failure is { } failure ? Fail(failure)
            : await teams.FindAsync(me.RequiredId, outcome.Id) is { } team ? Results.Json(team, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> MembersAsync(ApiFailure? failure, long teamId, CurrentUser me, AppTeamService teams, int status = StatusCodes.Status200OK)
        => failure is not null ? Fail(failure)
            : await teams.MembersAsync(me.RequiredId, teamId) is { } members ? Results.Json(members, Json, statusCode: status)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> LabelAsync(ApiOutcome outcome, CurrentUser me, AppSyncService sync)
        => outcome.Failure is { } failure ? Fail(failure)
            : await sync.LabelAsync(me.RequiredId, outcome.Id) is { } label ? Results.Json(label, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    /// <summary>The source of a task made by this device: <c>Mobile</c> for MatDo for iPhone, <c>App</c> otherwise.</summary>
    private static async Task<Data.TaskSource> SourceAsync(HttpContext http)
    {
        var devices = http.RequestServices.GetRequiredService<AppDeviceService>();
        var me = http.RequestServices.GetRequiredService<CurrentUser>();
        return AppEditService.SourceOf(me.AppDeviceId is { } id ? await devices.ClientAsync(id) : null);
    }

    private static IResult Done(ApiFailure? failure) => failure is null ? Results.NoContent() : Fail(failure);

    public static IResult Fail(ApiFailure failure)
        => Results.Json(failure.Field is null ? new { error = failure.Error, message = failure.Message } : (object)new { error = failure.Error, message = failure.Message, field = failure.Field },
            Json, statusCode: failure.Status);

    private static IResult Error(int status, string error, string message) => Fail(new ApiFailure(status, error, message));

    private static IResult BadBody() => Error(StatusCodes.Status400BadRequest, "invalid_body", L("Api.Apps.Body"));

    private static async Task<IResult> WithBodyAsync(HttpContext http, Func<ApiBody, Task<IResult>> work)
        => await BodyAsync(http) is { } body ? await work(body) : BadBody();

    private static async Task<IResult> WithIdAsync(string id, HttpContext http, Func<long, ApiBody, Task<IResult>> work)
    {
        if (!ApiId.TryParse(id, out var n))
        {
            return Fail(ApiFailure.NotFound());
        }

        return await BodyAsync(http) is { } body ? await work(n, body) : BadBody();
    }

    /// <summary>The JSON object of the request (an empty body is an empty object); null when it is not one or too big.</summary>
    private static async Task<ApiBody?> BodyAsync(HttpContext http)
    {
        if (http.Request.ContentLength is > MaxBody)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBody)
            {
                return null;
            }
        }

        if (buffer.Length == 0 || buffer.ToArray().All(b => b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t'))
        {
            return ApiBody.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(buffer.ToArray());
            return ApiBody.From(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(ApiBody body, string name)
    {
        try
        {
            return body.Text(name);
        }
        catch (ApiBodyException)
        {
            return null;
        }
    }

    private static string L(string key, params object[] args) => Localization.Text.T(key, args);

    /// <summary>The API answers with its own JSON: the status pages of the browser stay out of it, and nothing is kept by a cache.</summary>
    private static ValueTask<object?> PlainAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }

        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(context);
    }

    /// <summary>Answers in the language of the person (their account; without one the device's Accept-Language).</summary>
    private static ValueTask<object?> LanguageAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var language = http.RequestServices.GetRequiredService<CurrentUser>().Snapshot?.Language;
        CultureInfo.CurrentUICulture = Languages.UiCulture(Languages.IsSupported(language) ? language! : http.Request.Headers.AcceptLanguage.ToString());
        return next(context);
    }
}
