using System.Globalization;
using System.Text.Json;
using MatDo.Localization;
using MatDo.Services;
using MatDo.Services.Apps;
using Microsoft.AspNetCore.Diagnostics;

namespace MatDo.Api;

/// <summary>
/// The API for apps, <c>/api/apps/v1</c> (docs/APP-API.md; ThixDo's docs/MATDO-API.md; MatCloud: <c>/api/v1/do</c>, <see cref="Hosting.DoAddresses.AppApi"/>): ThixDo on
/// a computer or a phone opens MatDo as a list. How a device signs in is the host's (the standalone MatDo: <c>device/start</c>, <c>device/poll</c> and its <c>mdo_…</c>
/// tokens; MatCloud: its device token of the app <c>do</c>): the host guards the group, every call runs as the person of the device's <see cref="Hosting.DoActor"/> –
/// the cookie of the browser is never accepted here. The bodies are ThixDo's format (camelCase, ids as
/// strings). Errors are JSON <c>{ "error", "message", "field"? }</c> in the person's language: 401 for a token that does not work (any more), 404 for what the person
/// may not see (never 403 for that), 422 with the field for a value that does not fit, 409 for the inbox, 429 for too many calls.
/// The endpoints only read the request and call the services (<see cref="AppSyncService"/>, <see cref="AppEditService"/>, <see cref="AppTeamService"/>).
/// </summary>
public static class AppsApi
{
    /// <summary>The rate limit of the other calls: per token.</summary>
    public const string CallPolicy = "apps";

    /// <summary>camelCase, every property written (also null): the records are ThixDo's format.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const int MaxBody = 1024 * 1024;

    /// <summary>The group of the API for apps (<see cref="Hosting.DoAddresses.AppApi"/>): JSON of its own, no anti-forgery, nothing cached. A host maps the sign-in of its devices into it.</summary>
    public static RouteGroupBuilder AppsGroup(this IEndpointRouteBuilder routes)
        => routes.MapGroup(routes.ServiceProvider.GetRequiredService<Hosting.DoAddresses>().AppApi).DisableAntiforgery().AddEndpointFilter(PlainAsync);

    /// <summary>
    /// Maps the calls of the API for apps into <paramref name="api"/> (<see cref="AppsGroup"/>); <paramref name="guard"/> is the host's: it lets only a signed-in device
    /// through (the standalone MatDo: its bearer scheme; MatCloud: <c>DeviceEndpoints.ForApp</c>).
    /// </summary>
    public static void MapAppsApi(this RouteGroupBuilder api, Func<RouteGroupBuilder, RouteGroupBuilder> guard)
    {

        // ---- everything else with a token -----------------------------------------------------------------------------------------------
        var my = guard(api.MapGroup(string.Empty)).RequireRateLimiting(CallPolicy).AddEndpointFilter(LanguageAsync);

        my.MapGet("me", async (CurrentPerson me, AppSyncService sync, CancellationToken ct) => Results.Json(await sync.MeAsync(me.RequiredId, ct), Json));

        // the keys the person's records had in the store their list was moved from (MatDesign docs/PRODUCT-MODULES.md section 5): a device renames its local
        // copy once and replays what it had not sent yet; ids as strings, as everywhere in this API; empty when nothing was moved or after 90 days
        my.MapGet("legacy-ids", async (CurrentPerson me, Services.Import.ListImportService imports, CancellationToken ct) =>
            Results.Json((await imports.LegacyIdsAsync(me.RequiredId, ct)).Select(l => new
            {
                kind = l.Kind.ToString().ToLowerInvariant(),
                old = l.OldKey,
                id = l.NewId.ToString(CultureInfo.InvariantCulture),
            }), Json));

        my.MapGet("changes", async (string? since, CurrentPerson me, AppSyncService sync, CancellationToken ct)
            => Results.Json(await sync.ChangesAsync(me.RequiredId, since, ct), Json));

        my.MapGet("tasks/completed", async (string? before, int? limit, CurrentPerson me, AppSyncService sync, CancellationToken ct) =>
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
        my.MapPost("projects", (HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await ProjectAsync(await edit.CreateProjectAsync(me.RequiredId, body), me, sync)));
        my.MapPatch("projects/{id}", (string id, HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await ProjectAsync(await edit.PatchProjectAsync(me.RequiredId, n, body), me, sync)));
        my.MapDelete("projects/{id}", async (string id, CurrentPerson me, AppEditService edit)
            => ApiId.TryParse(id, out var n) ? Done(await edit.DeleteProjectAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));
        my.MapGet("projects/{id}/members", async (string id, CurrentPerson me, AppSyncService sync, CancellationToken ct)
            => ApiId.TryParse(id, out var n) && await sync.MembersAsync(me.RequiredId, n, ct) is { } members ? Results.Json(members, Json) : Fail(ApiFailure.NotFound()));
        my.MapPost("projects/{id}/sections", (string id, HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await ProjectAsync(await edit.AddSectionAsync(me.RequiredId, n, body), me, sync)));
        my.MapPatch("sections/{id}", (string id, HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await ProjectAsync(await edit.PatchSectionAsync(me.RequiredId, n, body), me, sync)));
        my.MapDelete("sections/{id}", async (string id, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) ? await ProjectAsync(await edit.DeleteSectionAsync(me.RequiredId, n), me, sync) : Fail(ApiFailure.NotFound()));

        // ---- teams (the pages /Teams, /Teams/Members, /Teams/Putzplan) ------------------------------------------------------------------------
        my.MapGet("teams", async (CurrentPerson me, AppTeamService teams) => Results.Json(await teams.ListAsync(me.RequiredId), Json));
        my.MapPost("teams", (HttpContext http, CurrentPerson me, AppTeamService teams)
            => WithBodyAsync(http, async body => await TeamAsync(await teams.CreateAsync(me.RequiredId, body), me, teams)));
        my.MapPatch("teams/{id}", (string id, HttpContext http, CurrentPerson me, AppTeamService teams)
            => WithIdAsync(id, http, async (n, body) => await TeamAsync(await teams.PatchAsync(me.RequiredId, n, body), me, teams)));
        my.MapDelete("teams/{id}", async (string id, CurrentPerson me, AppTeamService teams)
            => ApiId.TryParse(id, out var n) ? Done(await teams.DeleteAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));
        my.MapGet("teams/{id}/members", async (string id, CurrentPerson me, AppTeamService teams)
            => ApiId.TryParse(id, out var n) && await teams.MembersAsync(me.RequiredId, n) is { } members ? Results.Json(members, Json) : Fail(ApiFailure.NotFound()));
        my.MapPost("teams/{id}/members", (string id, HttpContext http, CurrentPerson me, AppTeamService teams)
            => WithIdAsync(id, http, async (n, body) => await MembersAsync(await teams.AddMemberAsync(me.RequiredId, n, body), n, me, teams, StatusCodes.Status201Created)));
        my.MapPatch("teams/{id}/members/{memberId}", (string id, string memberId, HttpContext http, CurrentPerson me, AppTeamService teams)
            => ApiId.TryParse(memberId, out var m)
                ? WithIdAsync(id, http, async (n, body) => await MembersAsync(await teams.SetRoleAsync(me.RequiredId, n, m, body), n, me, teams))
                : Task.FromResult(Fail(ApiFailure.NotFound())));
        my.MapDelete("teams/{id}/members/{memberId}", async (string id, string memberId, CurrentPerson me, AppTeamService teams)
            => ApiId.TryParse(id, out var n) && ApiId.TryParse(memberId, out var m) ? Done(await teams.RemoveMemberAsync(me.RequiredId, n, m)) : Fail(ApiFailure.NotFound()));
        my.MapGet("teams/{id}/plan", async (string id, string? from, CurrentPerson me, AppTeamService teams) =>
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
        my.MapPost("labels", (HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await LabelAsync(await edit.CreateLabelAsync(me.RequiredId, body), me, sync)));
        my.MapPatch("labels/{id}", (string id, HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await LabelAsync(await edit.PatchLabelAsync(me.RequiredId, n, body), me, sync)));
        my.MapDelete("labels/{id}", async (string id, CurrentPerson me, AppEditService edit)
            => ApiId.TryParse(id, out var n) ? Done(await edit.DeleteLabelAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));

        // ---- tasks ----------------------------------------------------------------------------------------------------------------------
        my.MapPost("tasks", (HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await TaskAsync(await edit.CreateTaskAsync(me.RequiredId, body, await SourceAsync(http)), me, sync)));
        my.MapPost("tasks/quick", (HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithBodyAsync(http, async body => await TaskAsync(await edit.QuickAsync(me.RequiredId, body, await SourceAsync(http)), me, sync)));
        my.MapPost("tasks/reorder", (HttpContext http, CurrentPerson me, AppEditService edit)
            => WithBodyAsync(http, async body => Done(await edit.ReorderAsync(me.RequiredId, body))));
        my.MapPatch("tasks/{id}", (string id, HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await TaskAsync(await edit.PatchTaskAsync(me.RequiredId, n, body), me, sync)));
        my.MapPost("tasks/{id}/complete", async (string id, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) ? await AfterAsync(await edit.CompleteAsync(me.RequiredId, n, me.Today), n, me, sync) : Fail(ApiFailure.NotFound()));
        my.MapPost("tasks/{id}/reopen", async (string id, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) ? await AfterAsync(await edit.ReopenAsync(me.RequiredId, n), n, me, sync) : Fail(ApiFailure.NotFound()));
        my.MapDelete("tasks/{id}", async (string id, CurrentPerson me, AppEditService edit)
            => ApiId.TryParse(id, out var n) ? Done(await edit.DeleteTaskAsync(me.RequiredId, n)) : Fail(ApiFailure.NotFound()));
        my.MapPost("tasks/{id}/comments", (string id, HttpContext http, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => WithIdAsync(id, http, async (n, body) => await AfterAsync(await edit.AddCommentAsync(me.RequiredId, n, body), n, me, sync)));
        my.MapDelete("tasks/{id}/comments/{commentId}", async (string id, string commentId, CurrentPerson me, AppEditService edit, AppSyncService sync)
            => ApiId.TryParse(id, out var n) && ApiId.TryParse(commentId, out var c)
                ? await AfterAsync(await edit.DeleteCommentAsync(me.RequiredId, n, c), n, me, sync)
                : Fail(ApiFailure.NotFound()));

        // attachments (ThixDo docs/ATTACHMENTS.md): the bytes as the body, the name in the query – as MatCloud's Drive takes a file
        my.MapPost("tasks/{id}/attachments", async (string id, string? name, HttpContext http, CurrentPerson me, AppEditService edit, AttachmentService files, AppSyncService sync) =>
        {
            if (!ApiId.TryParse(id, out var n))
            {
                return Fail(ApiFailure.NotFound());
            }

            if (http.Request.ContentLength > Domain.Records.AttachmentRules.MaxBytes)
            {
                return Fail(await AppEditService.FailureOfAsync(files, me.RequiredId, Domain.Records.AttachmentProblem.TooLarge));
            }

            AllowBody(http, Domain.Records.AttachmentRules.MaxBytes);
            var failure = await edit.AddAttachmentAsync(files, me.RequiredId, n, name, http.Request.Body, http.RequestAborted);
            return failure is not null ? Fail(failure)
                : await sync.TaskAsync(me.RequiredId, n) is { } task ? Results.Json(task, Json, statusCode: StatusCodes.Status201Created) : Fail(ApiFailure.NotFound());
        });
        my.MapGet("attachments/{id}", async (string id, HttpContext http, CurrentPerson me, AttachmentService files) =>
            ApiId.TryParse(id, out var n) && await files.OpenAsync(me.RequiredId, n, http.RequestAborted) is { Content: { } content } attachment
                ? FileOf(http, attachment, content.Bytes)
                : Fail(ApiFailure.NotFound()));
        my.MapDelete("attachments/{id}", async (string id, CurrentPerson me, AppEditService edit, AttachmentService files, AppSyncService sync) =>
        {
            if (!ApiId.TryParse(id, out var n))
            {
                return Fail(ApiFailure.NotFound());
            }

            var (failure, taskId) = await edit.RemoveAttachmentAsync(files, me.RequiredId, n);
            return await AfterAsync(failure, taskId, me, sync);
        });

        my.MapPost("parse", (HttpContext http, CurrentPerson me, AppEditService edit) => WithBodyAsync(http, async body =>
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
        my.MapGet("events", async (HttpContext http, CurrentPerson me, LiveService live) =>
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

    /// <summary>The rate limit of the calls: per token (600 a minute).</summary>
    public static void AddAppsRateLimits(Microsoft.AspNetCore.RateLimiting.RateLimiterOptions o)
    {
        o.AddPolicy(CallPolicy, http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            http.Request.Headers.Authorization.ToString() is { Length: > 0 } token ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))) : http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    }

    /// <summary>A refused call of the API for apps answers JSON like every other error.</summary>
    public static async ValueTask RejectedAsync(Microsoft.AspNetCore.RateLimiting.OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        if (http.Request.Path.StartsWithSegments(http.RequestServices.GetRequiredService<Hosting.DoAddresses>().AppApi))
        {
            if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            http.Response.ContentType = "application/json; charset=utf-8";
            await http.Response.WriteAsync(JsonSerializer.Serialize(new { error = "rate_limited", message = L("Api.Apps.TooMany") }, Json), ct);
        }
    }

    private static async Task<IResult> AfterAsync(ApiFailure? failure, long taskId, CurrentPerson me, AppSyncService sync)
        => failure is not null ? Fail(failure)
            : await sync.TaskAsync(me.RequiredId, taskId) is { } task ? Results.Json(task, Json) : Fail(ApiFailure.NotFound());

    private static async Task<IResult> TaskAsync(ApiOutcome outcome, CurrentPerson me, AppSyncService sync)
        => outcome.Failure is { } failure ? Fail(failure)
            : await sync.TaskAsync(me.RequiredId, outcome.Id) is { } task ? Results.Json(task, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> ProjectAsync(ApiOutcome outcome, CurrentPerson me, AppSyncService sync)
        => outcome.Failure is { } failure ? Fail(failure)
            : await sync.ProjectAsync(me.RequiredId, outcome.Id) is { } project ? Results.Json(project, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> TeamAsync(ApiOutcome outcome, CurrentPerson me, AppTeamService teams)
        => outcome.Failure is { } failure ? Fail(failure)
            : await teams.FindAsync(me.RequiredId, outcome.Id) is { } team ? Results.Json(team, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> MembersAsync(ApiFailure? failure, long teamId, CurrentPerson me, AppTeamService teams, int status = StatusCodes.Status200OK)
        => failure is not null ? Fail(failure)
            : await teams.MembersAsync(me.RequiredId, teamId) is { } members ? Results.Json(members, Json, statusCode: status)
            : Fail(ApiFailure.NotFound());

    private static async Task<IResult> LabelAsync(ApiOutcome outcome, CurrentPerson me, AppSyncService sync)
        => outcome.Failure is { } failure ? Fail(failure)
            : await sync.LabelAsync(me.RequiredId, outcome.Id) is { } label ? Results.Json(label, Json, statusCode: outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK)
            : Fail(ApiFailure.NotFound());

    /// <summary>The source of a task made by this device: <c>Mobile</c> for MatDo for iPhone, <c>App</c> otherwise.</summary>
    private static Task<Data.TaskSource> SourceAsync(HttpContext http)
        => Task.FromResult(AppEditService.SourceOf(http.RequestServices.GetRequiredService<CurrentPerson>().AppDeviceClient));

    private static IResult Done(ApiFailure? failure) => failure is null ? Results.NoContent() : Fail(failure);

    /// <summary>
    /// The bytes of an attachment as a download (also for the pages: <c>/api/app/attachments/{id}</c>): always <c>attachment</c> with its name, never sniffed, a page,
    /// SVG or script as plain bytes – nothing of it runs as a page of MatDo.
    /// </summary>
    public static IResult FileOf(HttpContext http, Data.TaskAttachment attachment, byte[] bytes)
    {
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return Results.File(bytes, AttachmentService.ServedType(attachment), attachment.Name, lastModified: new DateTimeOffset(DateTime.SpecifyKind(attachment.CreateDate, DateTimeKind.Utc)));
    }

    /// <summary>Lets a request carry a body up to <paramref name="bytes"/> (an attachment): a host's smaller limit would cut it.</summary>
    public static void AllowBody(HttpContext http, long bytes)
    {
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit && limit.MaxRequestBodySize < bytes + 65536)
        {
            limit.MaxRequestBodySize = bytes + 65536;
        }
    }

    public static IResult Fail(ApiFailure failure)
        => Results.Json(failure.Field is null ? new { error = failure.Error, message = failure.Message } : (object)new { error = failure.Error, message = failure.Message, field = failure.Field },
            Json, statusCode: failure.Status);

    public static IResult Error(int status, string error, string message) => Fail(new ApiFailure(status, error, message));

    public static IResult BadBody() => Error(StatusCodes.Status400BadRequest, "invalid_body", L("Api.Apps.Body"));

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
    public static async Task<ApiBody?> BodyAsync(HttpContext http)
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

    public static string? Text(ApiBody body, string name)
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
        var language = http.RequestServices.GetRequiredService<CurrentPerson>().Language;
        CultureInfo.CurrentUICulture = Languages.UiCulture(Languages.IsSupported(language) ? language! : http.Request.Headers.AcceptLanguage.ToString());
        return next(context);
    }
}
