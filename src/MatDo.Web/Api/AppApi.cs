using MatDo.Data;
using MatDo.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MatDo.Api;

/// <summary>
/// What the scripts of the pages ask for (signed in, the cookie of the session): the live parse of the editor, creating a task, checking off and reopening, a new date, a
/// priority, delete, and the order after drag and drop. Every page also works without them (forms).
/// <para>
/// A change needs either the anti-forgery token of the page or the header <c>X-MatDo-Request: 1</c>. A page of another site cannot send such a header (it would need CORS,
/// which this app never allows), so the header protects as well as the token does – and the notes made without a network (offline.js, <c>POST /api/app/capture</c>) can be
/// sent later from another page. A request may name the account it was made in (<c>X-MatDo-User</c>; another one signed in by now answers 409) and carry an id
/// (<c>X-MatDo-Request-Id</c>): sending it twice does it once. <c>X-MatDo-Tab</c> names the window, which is not told about its own change (LiveService).
/// </para>
/// </summary>
public static class AppApi
{
    public sealed record ReorderBody(long[] Ids);

    public sealed record DueBody(string? Date);

    /// <summary>A task put into the timeline of a day: the day and the time (null: out of the timeline).</summary>
    public sealed record PlanBody(string? Date, string? Time);

    /// <summary>How long a task takes, in minutes (null: not said).</summary>
    public sealed record DurationBody(int? Minutes);

    /// <summary>A card moved on the board: its section (null: none) and the order of that column after the drop (ids, top to bottom).</summary>
    public sealed record MoveBody(long? SectionId, long[]? Ids);

    public sealed record PriorityBody(int Priority);

    /// <summary>A task dragged onto a project of the menu (or its inbox).</summary>
    public sealed record ProjectBody(long ProjectId);

    public sealed record CaptureBody(string? Text);

    /// <summary>The quick add as JSON: the fields of its form (Pages/Shared/_QuickAdd.cshtml).</summary>
    public sealed record CreateBody(
        string? Text,
        string? Description,
        long? DefaultProjectId,
        long? DefaultSectionId,
        string? DefaultDueDate,
        long? ParentId,
        string? Off,
        string? DueDate,
        string? DueTime,
        string? Duration,
        string? Recurrence,
        bool NoDate,
        string? Priority,
        string? Labels,
        bool ProjectTouched);

    public const string RequestHeader = "X-MatDo-Request";

    public const string UserHeader = "X-MatDo-User";

    /// <summary>The id a device gave a change: a change with an id that was seen is not done again, its first answer comes back (also to a request that arrives while the first one runs).</summary>
    public const string RequestIdHeader = "X-MatDo-Request-Id";

    private static readonly object Gate = new();

    public static void MapAppApi(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(routes.ServiceProvider.GetRequiredService<Hosting.DoAddresses>().BrowserApi).RequireAuthorization();

        group.MapGet("/parse", async (string? text, string? off, CurrentPerson me, MatDoDb db, QuickAddService quick) =>
        {
            var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == me.RequiredId);
            var preview = await quick.PreviewAsync(user, text ?? string.Empty, Off(off));
            var p = preview.Parse;
            var today = Dates.Today(user.TimeZone);
            return Results.Json(new
            {
                title = p.Title,
                tokens = p.Tokens.Select(t => new { kind = t.Kind.ToString().ToLowerInvariant(), start = t.Start, length = t.Length }),
                due = p.DueDate is { } d ? Dates.Iso(d) : null,
                time = p.DueTime is { } t ? Dates.Time(t) : null,
                dueText = p.DueDate is { } dd ? Dates.Relative(dd, p.DueTime, p.DurationMinutes, today) : p.DueTime is { } tt ? Dates.Span(tt, p.DurationMinutes) : null,
                dueClass = p.DueDate is { } dc ? Ui.Due(dc, p.DueTime, today).Class : null,
                duration = p.DurationMinutes,
                durationText = p.DurationMinutes is { } minutes ? Dates.Duration(minutes) : null,
                recurrence = p.Recurrence is null ? null : Recurrence.Describe(p.Recurrence),
                project = preview.ProjectName is null ? null : new { id = preview.ProjectId, name = preview.ProjectName, color = preview.ProjectColor, isNew = preview.ProjectIsNew },
                section = preview.SectionName,
                labels = p.Labels,
                priority = p.Priority,
                deadline = p.Deadline is { } dl ? Dates.Iso(dl) : null,
                deadlineText = p.Deadline is { } dlt ? Dates.Relative(dlt, today) : null,
                description = p.Description,
            });
        });

        // the repeat of the date panel (pick.js): the presets and the days of a month for a date, and a rule read back (its words and its first day on or after the date)
        group.MapGet("/repeat", async (string? due, string? rule, CurrentPerson me, MatDoDb db) =>
        {
            var zone = await db.People.Where(u => u.Id == me.RequiredId).Select(u => u.TimeZone).FirstAsync();
            var date = Dates.ParseIso(due) ?? Dates.Today(zone);
            var r = Recurrence.Parse(rule);
            var text = r?.ToString();
            return Results.Json(new
            {
                presets = Recurrence.Presets(date).Select(p => new { value = p.Value, label = p.Label }),
                month = Recurrence.MonthParts(date).Select(p => new { part = p.Part, label = p.Label }),
                rule = text,
                label = text is null ? null : Recurrence.Describe(text),
                first = text is null ? null : Dates.Iso(Recurrence.FirstOnOrAfter(text, date)),
            });
        });

        // the fingerprint of what the lists of the person show (live.js: a window back from the background reloads only when it changed)
        group.MapGet("/stamp", async (HttpContext http, CurrentPerson me, TaskService tasks) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { stamp = await tasks.StampAsync(me.RequiredId, me.Today) });
        });

        // the open windows of the person (live.js): a stream of Server-Sent Events, a comment every 25 s keeps proxies from closing it
        group.MapGet("/events", async (HttpContext http, CurrentPerson me, LiveService live, string? tab) =>
        {
            var ct = http.RequestAborted;
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache, no-transform";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
            var (id, reader) = live.Open(me.RequiredId, tab is { Length: <= 64 } ? tab : string.Empty);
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
                // the window went away
            }
            finally
            {
                live.Close(me.RequiredId, id);
            }
        });

        var changes = group.MapGroup(string.Empty).AddEndpointFilter(GuardAsync).AddEndpointFilter(LiveAsync);

        changes.MapPost("/tasks", async (CreateBody body, HttpContext http, CurrentPerson me, MatDoDb db, QuickAddService quick) =>
        {
            var user = await db.People.FirstAsync(u => u.Id == me.RequiredId);
            var (task, error) = await quick.CreateAsync(user, new QuickAddInput
            {
                Text = body.Text ?? string.Empty,
                Description = body.Description,
                ProjectId = body.ProjectTouched ? body.DefaultProjectId : null,
                DefaultProjectId = body.DefaultProjectId,
                DefaultSectionId = body.DefaultSectionId,
                DefaultDueDate = Dates.ParseIso(body.DefaultDueDate),
                ParentId = body.ParentId,
                DueDate = Dates.ParseIso(body.DueDate),
                DueTime = Dates.ParseTime(body.DueTime),
                DurationMinutes = int.TryParse(body.Duration, out var minutes) ? minutes : null,
                Recurrence = body.Recurrence,
                NoDate = body.NoDate,
                Priority = int.TryParse(body.Priority, out var p) ? p : null,
                Labels = (body.Labels ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                Disabled = Off(body.Off),
            });
            if (task is null)
            {
                return Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest);
            }

            http.Items[LiveTaskKey] = task.Id;
            var today = Dates.Today(user.TimeZone);
            var where = task.Project is { IsInbox: true } ? Localization.Text.T("Project.Inbox") : task.Project?.Name ?? string.Empty;
            var answer = new
            {
                id = task.Id,
                content = task.Content,
                message = task.DueDate is { } d
                    ? Localization.Text.T("Tasks.AddedDue", task.Content, where, Dates.Relative(d, task.DueTime, task.DurationMinutes, today))
                    : Localization.Text.T("Tasks.Added", task.Content, where),
            };
            return Results.Json(answer, statusCode: StatusCodes.Status201Created);
        });

        // a note made without a network (offline.js): read like the webhook (keywords, #project), into the inbox
        changes.MapPost("/capture", async (CaptureBody body, IServiceProvider services, CurrentPerson me, MatDoDb db) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text))
            {
                return Results.BadRequest();
            }

            var user = await db.People.FirstAsync(u => u.Id == me.RequiredId);
            var (task, error) = await WebhookApi.FromTextAsync(services, user, body.Text.Trim(), null, null, TaskSource.Offline);
            return task is null ? Results.Json(new { error }, statusCode: StatusCodes.Status400BadRequest) : Results.Json(new { id = task.Id, content = task.Content }, statusCode: StatusCodes.Status201Created);
        });

        changes.MapPost("/tasks/{id:long}/complete", async (long id, CurrentPerson me, TaskService tasks) =>
        {
            var (completed, next) = await tasks.CompleteAsync(me.RequiredId, id, me.Today);
            if (!completed && next is null)
            {
                return Results.NotFound();
            }

            return Results.Json(new { completed, nextDue = next is { } n ? Dates.Iso(n) : null, nextDueText = next is { } nt ? Dates.Relative(nt, me.Today) : null });
        });

        changes.MapPost("/tasks/{id:long}/reopen", async (long id, CurrentPerson me, TaskService tasks)
            => await tasks.ReopenAsync(me.RequiredId, id) ? Results.Json(new { reopened = true }) : Results.NotFound());

        // the actions of a row (swipe, long press, right click): a new date, a priority, delete
        changes.MapPost("/tasks/{id:long}/due", async (long id, DueBody body, CurrentPerson me, TaskService tasks) =>
        {
            DateOnly? due = string.IsNullOrEmpty(body.Date) ? null : Dates.ParseIso(body.Date);
            if (!string.IsNullOrEmpty(body.Date) && due is null)
            {
                return Results.BadRequest();
            }

            return await tasks.SetDueAsync(me.RequiredId, id, due)
                ? Results.Json(new { due = due is { } d ? Dates.Iso(d) : null, dueText = due is { } dt ? Dates.Relative(dt, me.Today) : null })
                : Results.NotFound();
        });

        // the timeline of a day (day.js): a task dragged to a time (a repeating one just this once) or out of it, and its length
        changes.MapPost("/tasks/{id:long}/plan", async (long id, PlanBody body, CurrentPerson me, TaskService tasks) =>
        {
            var time = Dates.ParseTime(body.Time);
            if (Dates.ParseIso(body.Date) is not { } date || (time is null && !string.IsNullOrEmpty(body.Time)))
            {
                return Results.BadRequest();
            }

            return await tasks.PlanAsync(me.RequiredId, id, date, time) is { } planned
                ? Results.Json(new
                {
                    due = Dates.Iso(planned.Date),
                    time = planned.Time is { } t ? Dates.Time(t) : null,
                    dueText = Dates.Relative(planned.Date, planned.Time, planned.Minutes, me.Today),
                    once = planned.Once,
                    taken = planned.Taken,
                })
                : Results.NotFound();
        });

        changes.MapPost("/tasks/{id:long}/duration", async (long id, DurationBody body, CurrentPerson me, TaskService tasks)
            => await tasks.SetDurationAsync(me.RequiredId, id, body.Minutes)
                ? Results.Json(new { minutes = body.Minutes, text = body.Minutes is { } m ? Dates.Duration(m) : null })
                : Results.NotFound());

        changes.MapPost("/tasks/{id:long}/priority", async (long id, PriorityBody body, CurrentPerson me, TaskService tasks)
            => await tasks.SetPriorityAsync(me.RequiredId, id, body.Priority) ? Results.Json(new { priority = body.Priority }) : Results.NotFound());

        changes.MapPost("/tasks/{id:long}/delete", async (long id, CurrentPerson me, TaskService tasks)
            => await tasks.DeleteAsync(me.RequiredId, id) ? Results.Json(new { deleted = true }) : Results.NotFound());

        // a card of the board dropped into a column (Projects/_Board, board.js): its section, then the order of that column
        changes.MapPost("/tasks/{id:long}/move", async (long id, MoveBody body, CurrentPerson me, TaskService tasks) =>
        {
            if (body.Ids is { Length: > 2000 })
            {
                return Results.BadRequest();
            }

            if (!await tasks.MoveToSectionAsync(me.RequiredId, id, body.SectionId))
            {
                return Results.NotFound();
            }

            if (body.Ids is { Length: > 0 } ids)
            {
                await tasks.ReorderAsync(me.RequiredId, ids);
            }

            return Results.Json(new { ok = true });
        });

        // a task dragged onto a project or the inbox of the menu (drag.js): into that project, its sub-tasks along
        changes.MapPost("/tasks/{id:long}/project", async (long id, ProjectBody body, CurrentPerson me, TaskService tasks, ProjectService projects) =>
        {
            var project = await projects.FindAsync(me.RequiredId, body.ProjectId);
            if (project is null || !await tasks.MoveToProjectAsync(me.RequiredId, id, project))
            {
                return Results.NotFound();
            }

            return Results.Json(new { projectId = project.Id, project = project.IsInbox ? MatDo.Localization.Text.T("Project.Inbox") : project.Name });
        });

        changes.MapPost("/tasks/reorder", async (ReorderBody body, HttpContext http, CurrentPerson me, TaskService tasks) =>
        {
            if (body.Ids is null || body.Ids.Length > 2000)
            {
                return Results.BadRequest();
            }

            if (body.Ids.Length > 0)
            {
                http.Items[LiveTaskKey] = body.Ids[0];
            }

            await tasks.ReorderAsync(me.RequiredId, body.Ids);
            return Results.Json(new { ok = true });
        });

        // attachments of the task page (attachments.js; ThixDo docs/ATTACHMENTS.md): the bytes as the body, the name in the query
        changes.MapPost("/tasks/{id:long}/attachments", async (long id, string? name, HttpContext http, CurrentPerson me, AttachmentService files) =>
        {
            if (http.Request.ContentLength > Domain.Records.AttachmentRules.MaxBytes)
            {
                return Results.Json(new { error = AttachmentService.Message(Domain.Records.AttachmentProblem.TooLarge) }, statusCode: StatusCodes.Status413RequestEntityTooLarge);
            }

            AppsApi.AllowBody(http, Domain.Records.AttachmentRules.MaxBytes);
            var added = await files.AddAsync(me.RequiredId, id, new AttachmentUpload(name ?? string.Empty, http.Request.Body), http.RequestAborted);
            if (added.NotFound)
            {
                return Results.NotFound();
            }

            if (added.Problem is { } problem)
            {
                var failure = await Services.Apps.AppEditService.FailureOfAsync(files, me.RequiredId, problem);
                return Results.Json(new { error = failure.Message }, statusCode: failure.Status);
            }

            return Results.Json(new { id = added.Attachment!.Id, name = added.Attachment.Name }, statusCode: StatusCodes.Status201Created);
        });
        changes.MapPost("/attachments/{id:long}/delete", async (long id, HttpContext http, CurrentPerson me, AttachmentService files) =>
        {
            if (await files.TaskOfAsync(me.RequiredId, id) is not { } taskId)
            {
                return Results.NotFound();
            }

            http.Items[LiveTaskKey] = taskId;
            return await files.RemoveAsync(me.RequiredId, id) switch
            {
                AttachmentRemoval.Removed => Results.Json(new { ok = true }),
                AttachmentRemoval.NotYours => Results.Json(new { error = Localization.Text.T("Attachments.NotYours") }, statusCode: StatusCodes.Status403Forbidden),
                _ => Results.NotFound(),
            };
        });
        group.MapGet("/attachments/{id:long}", async (long id, HttpContext http, CurrentPerson me, AttachmentService files) =>
            await files.OpenAsync(me.RequiredId, id, http.RequestAborted) is { Content: { } content } attachment
                ? AppsApi.FileOf(http, attachment, content.Bytes)
                : Results.NotFound());
    }

    private const string LiveTaskKey = "MatDo.LiveTask";

    /// <summary>After a change that went through, the other open windows of the people who see the project reload their lists (LiveService); the window that made it is not told.</summary>
    private static async ValueTask<object?> LiveAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: >= 300 })
        {
            return result;
        }

        var http = context.HttpContext;
        long? taskId = http.Items[LiveTaskKey] as long?
            ?? (http.Request.RouteValues.TryGetValue("id", out var v) && long.TryParse(v?.ToString(), out var n) ? n : null);
        if (taskId is { } id)
        {
            var db = http.RequestServices.GetRequiredService<MatDoDb>();
            var task = await db.Tasks.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == id).Select(t => new { t.ProjectId, t.Content }).FirstOrDefaultAsync();
            if (task is not null)
            {
                await http.RequestServices.GetRequiredService<LiveService>()
                    .TasksChangedAsync(task.ProjectId, new LiveEvent("tasks", Task: id, Title: task.Content), http.Request.Headers[LiveService.TabHeader].ToString());
            }
        }

        return result;
    }

    internal static IReadOnlySet<TokenKind> Off(string? off)
    {
        var set = new HashSet<TokenKind>();
        foreach (var part in (off ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<TokenKind>(part, ignoreCase: true, out var kind))
            {
                set.Add(kind);
                if (kind == TokenKind.Date)
                {
                    set.Add(TokenKind.Time);
                    set.Add(TokenKind.Recurrence);
                }
            }
        }

        return set;
    }

    /// <summary>A change needs the header of the scripts or the anti-forgery token; a change made in another account (the queue of the offline mode) answers 409.</summary>
    internal static async ValueTask<object?> GuardAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.Request.Headers[RequestHeader] != "1")
        {
            try
            {
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }
        }

        var user = http.Request.Headers[UserHeader].ToString();
        var me = http.RequestServices.GetRequiredService<CurrentPerson>();
        if (user.Length > 0 && user != me.RequiredId.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            return Results.Json(new { error = "other account" }, statusCode: StatusCodes.Status409Conflict);
        }

        var requestId = http.Request.Headers[RequestIdHeader].ToString();
        if (requestId.Length is 0 or > 64)
        {
            return await next(context);
        }

        // once per id: the first request runs, every other one (the page and the service worker sending the same queue) waits for its answer
        var cache = http.RequestServices.GetRequiredService<IMemoryCache>();
        var key = $"request:{me.RequiredId}:{requestId}";
        Lazy<Task<object?>> run;
        lock (Gate)
        {
            run = cache.GetOrCreate(key, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(2);
                return new Lazy<Task<object?>>(() => next(context).AsTask());
            })!;
        }

        return await run.Value;
    }
}
