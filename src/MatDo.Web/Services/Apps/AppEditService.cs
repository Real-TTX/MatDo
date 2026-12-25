using MatDo.Data;
using MatDo.Localization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MatDo.Services.Apps;

/// <summary>What a change of the API for apps gives: the id of the record, or why it failed; <see cref="Created"/> is false when an earlier call made it (clientId).</summary>
public sealed record ApiOutcome(long Id, ApiFailure? Failure = null, bool Created = true)
{
    public static ApiOutcome Fail(ApiFailure failure) => new(0, failure);
}

/// <summary>
/// The changes of the API for apps (ThixDo): tasks from fields and from a line of text (the quick add of the server), the partial change of a task, projects with
/// their sections, labels, comments. They go the way of MatDo's pages – the same services (<see cref="QuickAddService"/>, <see cref="TaskService"/>,
/// <see cref="ProjectService"/>), the soft delete, the audit columns, and the open windows are told (<see cref="LiveService.TasksChangedAsync"/>; the apps hear
/// it from <see cref="MatDoDb"/>). Whatever the person may not see is "not found"; a value that does not fit answers the field it is about.
/// </summary>
public sealed partial class AppEditService(MatDoDb db, ProjectService projects, TaskService tasks, QuickAddService quick, LiveService live)
{
    /// <summary>The source of a task made by a client: the phone app is <c>Mobile</c>, everything else <c>App</c>.</summary>
    public static TaskSource SourceOf(string? client) => IsIos(client) ? TaskSource.Mobile : TaskSource.App;

    /// <summary>The iPhone app: <c>matdo-ios</c> (<c>thixdo-ios</c> before it was named MatDo).</summary>
    public static bool IsIos(string? client) => client is "matdo-ios" or "thixdo-ios";

    // ---- tasks -------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A task from the fields of the format (<c>POST tasks</c>). The same <c>clientId</c> of the same person again answers the task made the first time.</summary>
    public async Task<ApiOutcome> CreateTaskAsync(long userId, ApiBody body, TaskSource source)
    {
        try
        {
            var clientId = body.Guid("clientId");
            if (await KnownAsync(userId, clientId) is { } known)
            {
                return known;
            }

            var content = body.Text("content")?.Trim() ?? string.Empty;
            if (content.Length == 0)
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("content", Text.T("Tasks.NameRequired")));
            }

            TaskItem? parent = null;
            Project? project;
            if (body.Id("parentId") is { } parentId)
            {
                parent = await tasks.Visible(userId).FirstOrDefaultAsync(t => t.Id == parentId);
                if (parent is null)
                {
                    return ApiOutcome.Fail(ApiFailure.Invalid("parentId", Text.T("Tasks.ParentMissing")));
                }

                project = await projects.FindAsync(userId, parent.ProjectId);
            }
            else if (body.Id("projectId") is { } projectId)
            {
                project = await projects.FindAsync(userId, projectId);
                if (project is null)
                {
                    return ApiOutcome.Fail(ApiFailure.Invalid("projectId", Text.T("Projects.NotFound")));
                }
            }
            else
            {
                project = await projects.InboxAsync(userId);
            }

            var task = new TaskItem
            {
                ProjectId = project!.Id,
                SectionId = parent?.SectionId,
                ParentId = parent?.Id,
                Content = Cut(content, 500),
                Source = source,
                ClientId = clientId,
                CreateUserId = userId,
                SortOrder = body.Int("sortOrder") ?? await tasks.NextSortOrderAsync(project.Id),
            };

            var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == userId);
            if (await ApplyAsync(user, task, project, body, isNew: true) is { } failure)
            {
                return ApiOutcome.Fail(failure);
            }

            db.Tasks.Add(task);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (clientId is not null && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // the same clientId arrived twice at the same moment: the other call made it
                db.ChangeTracker.Clear();
                if (await KnownAsync(userId, clientId) is { } made)
                {
                    return made;
                }

                throw;
            }

            if (await LabelsAsync(user, task.Id, body) is { } labelFailure)
            {
                return ApiOutcome.Fail(labelFailure);
            }

            await TellAsync(task.ProjectId, task.Id, task.Content);
            return new ApiOutcome(task.Id);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>
    /// A task from a line of text (<c>POST tasks/quick</c>): the quick add of the server with the person's keywords. The project, section, parent, date and time sent are
    /// defaults that lose against what the text says, as in MatDo's dialog.
    /// </summary>
    public async Task<ApiOutcome> QuickAsync(long userId, ApiBody body, TaskSource source)
    {
        try
        {
            var clientId = body.Guid("clientId");
            if (await KnownAsync(userId, clientId) is { } known)
            {
                return known;
            }

            var text = body.Text("text")?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("text", Text.T("Tasks.NameRequired")));
            }

            var projectId = body.Id("projectId");
            if (projectId is { } p && await projects.FindAsync(userId, p) is null)
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("projectId", Text.T("Projects.NotFound")));
            }

            var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == userId);
            var (task, error) = await quick.CreateAsync(user, new QuickAddInput
            {
                Text = text.Length > 2000 ? text[..2000] : text,
                DefaultProjectId = projectId,
                DefaultSectionId = body.Id("sectionId"),
                ParentId = body.Id("parentId"),
                DefaultDueDate = body.Date("dueDate"),
                DefaultDueTime = body.Time("dueTime"),
                Source = source,
                ClientId = clientId,
            });
            if (task is null)
            {
                return ApiOutcome.Fail(ApiFailure.Invalid(error == Text.T("Tasks.ParentMissing") ? "parentId" : "text", error ?? Text.T("Tasks.NameRequired")));
            }

            await TellAsync(task.ProjectId, task.Id, task.Content);
            return new ApiOutcome(task.Id);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            if (await KnownAsync(userId, body.Guid("clientId")) is { } made)
            {
                return made;
            }

            throw;
        }
    }

    /// <summary>
    /// Changes only the fields in the body (<c>PATCH tasks/{id}</c>); <c>null</c> clears. <c>labels</c> is the full list of the person's label ids, <c>labelNames</c>
    /// the names (new ones made when the person lets MatDo make labels); <c>projectId</c>, <c>sectionId</c> and <c>parentId</c> move it, the sub-tasks go along.
    /// </summary>
    public async Task<ApiOutcome> PatchTaskAsync(long userId, long id, ApiBody body)
    {
        try
        {
            var task = await tasks.Visible(userId).FirstOrDefaultAsync(t => t.Id == id);
            if (task is null)
            {
                return ApiOutcome.Fail(ApiFailure.NotFound());
            }

            var before = task.ProjectId;
            var project = (await projects.FindAsync(userId, task.ProjectId))!;

            // where it stands: a new parent brings its project and section; a new project drops the section (and a parent that is not in it)
            if (body.Has("parentId"))
            {
                if (body.Id("parentId") is { } parentId)
                {
                    var parent = await tasks.Visible(userId).FirstOrDefaultAsync(t => t.Id == parentId);
                    if (parent is null || parent.Id == task.Id || (await tasks.DescendantsAsync(task.Id)).Any(d => d.Id == parentId))
                    {
                        return ApiOutcome.Fail(ApiFailure.Invalid("parentId", Text.T("Tasks.ParentMissing")));
                    }

                    if (task.ParentId != parent.Id)
                    {
                        task.ParentId = parent.Id;
                        task.SectionId = parent.SectionId;
                        if (parent.ProjectId != task.ProjectId)
                        {
                            project = (await projects.FindAsync(userId, parent.ProjectId))!;
                            await tasks.MoveToProjectAsync(task, project, keepSection: true);
                        }
                    }
                }
                else
                {
                    task.ParentId = null;
                }
            }

            if (body.Has("projectId") && !(body.Has("parentId") && task.ParentId is not null))
            {
                var projectId = body.Id("projectId") ?? throw new ApiBodyException("projectId");
                if (projectId != task.ProjectId)
                {
                    var target = await projects.FindAsync(userId, projectId);
                    if (target is null)
                    {
                        return ApiOutcome.Fail(ApiFailure.Invalid("projectId", Text.T("Projects.NotFound")));
                    }

                    project = target;
                    await tasks.MoveToProjectAsync(task, project, keepSection: false);
                    task.ParentId = null;
                }
            }

            var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == userId);
            if (await ApplyAsync(user, task, project, body, isNew: false) is { } failure)
            {
                return ApiOutcome.Fail(failure);
            }

            if (await RotationAsync(task, project, body) is { } rotationFailure)
            {
                return ApiOutcome.Fail(rotationFailure);
            }

            await db.SaveChangesAsync();
            if (await LabelsAsync(user, task.Id, body) is { } labelFailure)
            {
                return ApiOutcome.Fail(labelFailure);
            }

            await TellAsync(task.ProjectId, task.Id, task.Content);
            if (before != task.ProjectId)
            {
                await TellAsync(before, task.Id, task.Content);
            }

            return new ApiOutcome(task.Id, Created: false);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Checks a task off through <see cref="TaskService.CompleteAsync"/> (history, repetition, rotation, sub-tasks).</summary>
    public async Task<ApiFailure?> CompleteAsync(long userId, long id, DateOnly today)
    {
        var task = await tasks.Visible(userId).AsNoTracking().Select(t => new { t.Id, t.ProjectId, t.Content }).FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
        {
            return ApiFailure.NotFound();
        }

        await tasks.CompleteAsync(userId, id, today);
        await TellAsync(task.ProjectId, task.Id, task.Content);
        return null;
    }

    /// <summary>Takes the newest check-off back through <see cref="TaskService.ReopenAsync"/>; 409 when it cannot be taken back (a repeating task moved since).</summary>
    public async Task<ApiFailure?> ReopenAsync(long userId, long id)
    {
        var task = await tasks.Visible(userId).AsNoTracking().Select(t => new { t.Id, t.ProjectId, t.Content }).FirstOrDefaultAsync(t => t.Id == id);
        if (task is null)
        {
            return ApiFailure.NotFound();
        }

        if (!await tasks.ReopenAsync(userId, id))
        {
            return new ApiFailure(StatusCodes.Status409Conflict, "cannot_reopen", Text.T("Tasks.History.CannotUndo"));
        }

        await TellAsync(task.ProjectId, task.Id, task.Content);
        return null;
    }

    public async Task<ApiFailure?> DeleteTaskAsync(long userId, long id)
    {
        var task = await tasks.Visible(userId).AsNoTracking().Select(t => new { t.Id, t.ProjectId, t.Content }).FirstOrDefaultAsync(t => t.Id == id);
        if (task is null || !await tasks.DeleteAsync(userId, id))
        {
            return ApiFailure.NotFound();
        }

        await TellAsync(task.ProjectId, task.Id, task.Content);
        return null;
    }

    /// <summary>The order of the tasks of one list (the ids in their new order; only those the person sees are touched).</summary>
    public async Task<ApiFailure?> ReorderAsync(long userId, ApiBody body)
    {
        try
        {
            var ids = body.Ids("ids") ?? throw new ApiBodyException("ids");
            if (ids.Count > 2000)
            {
                throw new ApiBodyException("ids");
            }

            await tasks.ReorderAsync(userId, ids);
            if (ids.Count > 0 && await tasks.Visible(userId).AsNoTracking().Where(t => t.Id == ids[0]).Select(t => (long?)t.ProjectId).FirstOrDefaultAsync() is { } project)
            {
                await TellAsync(project, ids[0], null);
            }

            return null;
        }
        catch (ApiBodyException ex)
        {
            return Invalid(ex.Field);
        }
    }

    public async Task<ApiFailure?> AddCommentAsync(long userId, long taskId, ApiBody body)
    {
        try
        {
            var text = body.Text("text")?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                return ApiFailure.Invalid("text", Text.T("Api.Apps.TextRequired"));
            }

            if (await tasks.AddCommentAsync(userId, taskId, text) is null)
            {
                return ApiFailure.NotFound();
            }

            await TellTaskAsync(taskId);
            return null;
        }
        catch (ApiBodyException ex)
        {
            return Invalid(ex.Field);
        }
    }

    public async Task<ApiFailure?> DeleteCommentAsync(long userId, long taskId, long commentId)
    {
        if (!await tasks.DeleteCommentAsync(userId, taskId, commentId))
        {
            return ApiFailure.NotFound();
        }

        await TellTaskAsync(taskId);
        return null;
    }

    // ---- projects and sections ---------------------------------------------------------------------------------------------------------------

    /// <summary>A project (<c>POST projects</c>), personal or of one of the person's teams (<c>teamId</c>); <c>sections</c> in the body are made with it.</summary>
    public async Task<ApiOutcome> CreateProjectAsync(long userId, ApiBody body)
    {
        try
        {
            var project = new Project { OwnerId = userId, Color = "#808080", CreateUserId = userId };
            if (await ApplyAsync(userId, project, body, isNew: true) is { } failure)
            {
                return ApiOutcome.Fail(failure);
            }

            project.SortOrder = body.Int("sortOrder") ?? await projects.NextSortOrderAsync(userId);
            var sections = body.Objects("sections") ?? [];
            var names = sections.Select(s => Cut(s.Text("name")?.Trim() ?? string.Empty, 120)).Where(n => n.Length > 0).ToList();
            if (names.Count != names.Distinct(StringComparer.CurrentCultureIgnoreCase).Count())
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("sections", Text.T("Sections.TakenInList")));
            }

            db.Projects.Add(project);
            await db.SaveChangesAsync();
            var order = 0;
            foreach (var s in sections)
            {
                if (s.Text("name")?.Trim() is { Length: > 0 } name)
                {
                    await projects.AddSectionAsync(project.Id, name, s.Int("sortOrder") ?? order);
                    order++;
                }
            }

            await TellAsync(project.Id, null, null);
            return new ApiOutcome(project.Id);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Changes a project (the person who may manage it: its owner or an owner of its team). The inbox keeps its name, place and state (409 <c>inbox</c>).</summary>
    public async Task<ApiOutcome> PatchProjectAsync(long userId, long id, ApiBody body)
    {
        try
        {
            if (await ManagedAsync(userId, id) is not { } project)
            {
                // the view alone is changed by everyone who sees the project (as on its page); everything else needs the right to manage it
                if (await projects.FindAsync(userId, id) is not { } seen)
                {
                    return ApiOutcome.Fail(ApiFailure.NotFound());
                }

                if (ManageFields.Any(body.Has) || !body.Has("view"))
                {
                    return ApiOutcome.Fail(ApiFailure.Forbidden());
                }

                project = seen;
            }

            if (await ApplyAsync(userId, project, body, isNew: false) is { } failure)
            {
                return ApiOutcome.Fail(failure);
            }

            if (body.Int("sortOrder") is { } order)
            {
                project.SortOrder = order;
            }

            await db.SaveChangesAsync();
            await TellAsync(project.Id, null, null);
            return new ApiOutcome(project.Id, Created: false);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Deletes a project with its tasks (soft delete as on the page); the inbox cannot be deleted (409 <c>inbox</c>).</summary>
    public async Task<ApiFailure?> DeleteProjectAsync(long userId, long id)
    {
        if (await ManagedAsync(userId, id) is not { } project)
        {
            return await projects.FindAsync(userId, id) is null ? ApiFailure.NotFound() : ApiFailure.Forbidden();
        }

        if (project.IsInbox)
        {
            return ApiFailure.Inbox();
        }

        await projects.DeleteAsync(project);
        await TellAsync(id, null, null);
        return null;
    }

    public async Task<ApiOutcome> AddSectionAsync(long userId, long projectId, ApiBody body)
    {
        try
        {
            if (await projects.FindAsync(userId, projectId) is null)
            {
                return ApiOutcome.Fail(ApiFailure.NotFound());
            }

            var name = body.Text("name")?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("name", Text.T("Common.NameRequired")));
            }

            if (await projects.SectionNameTakenAsync(projectId, Cut(name, 120)))
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("name", Text.T("Sections.Taken", name)));
            }

            await projects.AddSectionAsync(projectId, name, body.Int("sortOrder"));
            await TellAsync(projectId, null, null);
            return new ApiOutcome(projectId);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Renames or moves a section; answers its project.</summary>
    public async Task<ApiOutcome> PatchSectionAsync(long userId, long id, ApiBody body)
    {
        try
        {
            if (await projects.FindSectionAsync(userId, id) is not { } section)
            {
                return ApiOutcome.Fail(ApiFailure.NotFound());
            }

            if (body.Has("name"))
            {
                var name = body.Text("name")?.Trim() ?? string.Empty;
                if (name.Length == 0)
                {
                    return ApiOutcome.Fail(ApiFailure.Invalid("name", Text.T("Common.NameRequired")));
                }

                if (!string.Equals(Cut(name, 120), section.Name, StringComparison.CurrentCultureIgnoreCase) && await projects.SectionNameTakenAsync(section.ProjectId, Cut(name, 120), section.Id))
                {
                    return ApiOutcome.Fail(ApiFailure.Invalid("name", Text.T("Sections.Taken", name)));
                }

                section.Name = Cut(name, 120);
            }

            if (body.Int("sortOrder") is { } order)
            {
                section.SortOrder = Math.Clamp(order, 0, 10000);
            }

            await db.SaveChangesAsync();
            await TellAsync(section.ProjectId, null, null);
            return new ApiOutcome(section.ProjectId, Created: false);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Deletes a section: its tasks keep the project and lose the section. Answers its project.</summary>
    public async Task<ApiOutcome> DeleteSectionAsync(long userId, long id)
    {
        if (await projects.FindSectionAsync(userId, id) is not { } section)
        {
            return ApiOutcome.Fail(ApiFailure.NotFound());
        }

        await projects.DeleteSectionAsync(section);
        await TellAsync(section.ProjectId, null, null);
        return new ApiOutcome(section.ProjectId, Created: false);
    }

    // ---- labels ------------------------------------------------------------------------------------------------------------------------------

    public async Task<ApiOutcome> CreateLabelAsync(long userId, ApiBody body)
    {
        try
        {
            var label = new Label { OwnerId = userId, CreateUserId = userId };
            if (await ApplyAsync(userId, label, body, isNew: true) is { } failure)
            {
                return ApiOutcome.Fail(failure);
            }

            label.SortOrder = body.Int("sortOrder") ?? (await db.Labels.Where(l => l.OwnerId == userId).MaxAsync(l => (int?)l.SortOrder) ?? 0) + 1;
            db.Labels.Add(label);
            await db.SaveChangesAsync();
            return new ApiOutcome(label.Id);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    public async Task<ApiOutcome> PatchLabelAsync(long userId, long id, ApiBody body)
    {
        try
        {
            var label = await db.Labels.FirstOrDefaultAsync(l => l.Id == id && l.OwnerId == userId);
            if (label is null)
            {
                return ApiOutcome.Fail(ApiFailure.NotFound());
            }

            if (await ApplyAsync(userId, label, body, isNew: false) is { } failure)
            {
                return ApiOutcome.Fail(failure);
            }

            if (body.Int("sortOrder") is { } order)
            {
                label.SortOrder = order;
            }

            await db.SaveChangesAsync();
            return new ApiOutcome(label.Id, Created: false);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    public async Task<ApiFailure?> DeleteLabelAsync(long userId, long id)
    {
        var label = await db.Labels.FirstOrDefaultAsync(l => l.Id == id && l.OwnerId == userId);
        if (label is null)
        {
            return ApiFailure.NotFound();
        }

        await tasks.DeleteLabelAsync(label);
        return null;
    }

    // ---- the parse ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>What the quick add reads in a text (<c>POST parse</c>), with the marks for the live highlighting of the editor.</summary>
    public async Task<ApiParse> ParseAsync(long userId, string text)
    {
        var user = await db.People.AsNoTracking().FirstAsync(u => u.Id == userId);
        var preview = await quick.PreviewAsync(user, text.Length > 2000 ? text[..2000] : text);
        var p = preview.Parse;
        long? sectionId = null;
        if (preview.ProjectId is { } projectId && p.Section is { } section)
        {
            var lower = section.ToLower();
            sectionId = await db.Sections.Where(s => s.ProjectId == projectId && s.Name.ToLower() == lower).Select(s => (long?)s.Id).FirstOrDefaultAsync();
        }

        return new ApiParse(p.Title,
            p.DueDate is { } d ? Dates.Iso(d) : null,
            p.DueTime is { } t ? Dates.Time(t) : null,
            p.DurationMinutes,
            p.Recurrence,
            p.Recurrence is null ? null : p.RecurrenceText ?? Recurrence.Describe(p.Recurrence),
            p.Priority,
            ApiId.Of(preview.ProjectId),
            preview.ProjectName,
            ApiId.Of(sectionId),
            preview.SectionName,
            p.Labels.ToList(),
            p.Deadline is { } dl ? Dates.Iso(dl) : null,
            p.Description,
            p.Tokens.Select(k => new ApiMark(k.Start, k.Length, k.Kind.ToString().ToLowerInvariant())).ToList());
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------------------------

    /// <summary>The task an earlier call with this clientId made (the person's own); a deleted one is "not found".</summary>
    private async Task<ApiOutcome?> KnownAsync(long userId, Guid? clientId)
    {
        if (clientId is not { } key)
        {
            return null;
        }

        var found = await db.Tasks.IgnoreQueryFilters().AsNoTracking().Where(t => t.CreateUserId == userId && t.ClientId == key)
            .Select(t => new { t.Id, t.UpdateState }).FirstOrDefaultAsync();
        if (found is null)
        {
            return null;
        }

        return found.UpdateState == SoftEntity.Deleted || !await tasks.Visible(userId).AnyAsync(t => t.Id == found.Id)
            ? ApiOutcome.Fail(ApiFailure.NotFound())
            : new ApiOutcome(found.Id, Created: false);
    }

    /// <summary>
    /// <c>rotation</c>: the people a repeating task of a team project hands over to in turn (the "Putzplan", as on the page of a task) – user ids of members of
    /// the project's team, in order; <c>[]</c> or <c>null</c> ends it. A rotation needs a current holder: the assignee becomes its first person when it is not one of them.
    /// </summary>
    private async Task<ApiFailure?> RotationAsync(TaskItem task, Project project, ApiBody body)
    {
        if (!body.Has("rotation"))
        {
            return null;
        }

        var ids = (body.Ids("rotation") ?? []).Distinct().ToList();
        if (ids.Count > 0)
        {
            if (project.TeamId is not { } team)
            {
                return ApiFailure.Invalid("rotation", Text.T("Api.Apps.RotationTeam"));
            }

            var members = await db.TeamMembers.Where(m => m.TeamId == team).Select(m => m.UserId).ToListAsync();
            if (ids.Any(id => !members.Contains(id)))
            {
                return ApiFailure.Invalid("rotation", Text.T("Api.Apps.AssigneeMissing"));
            }
        }

        var existing = await db.TaskRotations.Where(r => r.TaskId == task.Id).ToListAsync();
        db.TaskRotations.RemoveRange(existing.Where(r => !ids.Contains(r.UserId)));
        for (var i = 0; i < ids.Count; i++)
        {
            if (existing.FirstOrDefault(r => r.UserId == ids[i]) is { } row)
            {
                row.SortOrder = i;
            }
            else
            {
                db.TaskRotations.Add(new TaskRotation { TaskId = task.Id, UserId = ids[i], SortOrder = i });
            }
        }

        if (ids.Count > 0 && (task.AssigneeId is not { } current || !ids.Contains(current)))
        {
            task.AssigneeId = ids[0];
        }

        return null;
    }

    /// <summary>The fields of a task (content, description, priority, dates, repetition, deadline, section, assignee, order) from the body onto it.</summary>
    private async Task<ApiFailure?> ApplyAsync(Person user, TaskItem task, Project project, ApiBody body, bool isNew)
    {
        if (!isNew && body.Has("content"))
        {
            var content = body.Text("content")?.Trim() ?? string.Empty;
            if (content.Length == 0)
            {
                return ApiFailure.Invalid("content", Text.T("Tasks.NameRequired"));
            }

            task.Content = Cut(content, 500);
        }

        if (body.Has("description"))
        {
            task.Description = body.Text("description")?.Trim() is { Length: > 0 } d ? Cut(d, 10000) : null;
        }

        if (body.Has("priority"))
        {
            var priority = body.Int("priority") ?? 4;
            if (priority is < 1 or > 4)
            {
                throw new ApiBodyException("priority");
            }

            task.Priority = priority;
        }

        if (body.Has("sectionId"))
        {
            if (body.Id("sectionId") is { } sectionId)
            {
                if (!await db.Sections.AnyAsync(s => s.Id == sectionId && s.ProjectId == task.ProjectId))
                {
                    return ApiFailure.Invalid("sectionId", Text.T("Api.Apps.SectionMissing"));
                }

                task.SectionId = sectionId;
            }
            else
            {
                task.SectionId = null;
            }
        }

        // the date: none removes the time and the repetition; a repetition without a date starts today; a new repetition starts on its first day on or after the date
        var due = task.DueDate;
        var time = task.DueTime;
        var rule = task.Recurrence;
        var ruleText = task.RecurrenceText;
        var ruleChanged = false;
        if (body.Has("dueDate"))
        {
            due = body.Date("dueDate");
            if (due is null)
            {
                time = null;
                rule = null;
                ruleText = null;
            }
        }

        if (body.Has("dueTime"))
        {
            time = body.Time("dueTime");
        }

        if (body.Has("recurrence"))
        {
            var text = body.Text("recurrence");
            var parsed = string.IsNullOrWhiteSpace(text) ? null : Recurrence.Parse(text)?.ToString() ?? throw new ApiBodyException("recurrence");
            ruleChanged = parsed != task.Recurrence;
            rule = parsed;
            if (ruleChanged)
            {
                ruleText = null;
            }
        }

        if (body.Has("recurrenceText"))
        {
            ruleText = body.Text("recurrenceText")?.Trim() is { Length: > 0 } words ? Cut(words, 120) : null;
        }

        if (rule is not null)
        {
            var today = Dates.Today(user.TimeZone);
            if (due is null)
            {
                due = today;
            }

            if (ruleChanged && (!body.Has("dueDate") || isNew))
            {
                due = Recurrence.FirstOnOrAfter(rule, due.Value);
            }
        }

        // the time of just this occurrence (a repeating task moved in the timeline) ends with another date, time or repetition
        var moved = (due, time, rule) != (task.DueDate, task.DueTime, task.Recurrence);
        task.DueDate = due;
        task.DueTime = due is null ? null : time;
        task.Recurrence = due is null ? null : rule;
        task.RecurrenceText = task.Recurrence is null ? null : ruleText;
        task.PlannedAt = task.Recurrence is null ? null : body.Has("plannedAt") ? body.Moment("plannedAt") : moved ? null : task.PlannedAt;

        if (body.Has("durationMinutes"))
        {
            var minutes = body.Int("durationMinutes");
            if (MatDo.Domain.Records.TaskRules.Duration(minutes) != minutes)
            {
                throw new ApiBodyException("durationMinutes");
            }

            task.DurationMinutes = minutes;
        }

        if (body.Has("deadlineDate"))
        {
            task.DeadlineDate = body.Date("deadlineDate");
        }

        if (body.Has("assigneeId"))
        {
            if (body.Id("assigneeId") is { } assignee)
            {
                if (project.TeamId is not { } team || !await db.TeamMembers.AnyAsync(m => m.TeamId == team && m.UserId == assignee))
                {
                    return ApiFailure.Invalid("assigneeId", Text.T("Api.Apps.AssigneeMissing"));
                }

                task.AssigneeId = assignee;
            }
            else
            {
                task.AssigneeId = null;
            }
        }

        if (!isNew && body.Int("sortOrder") is { } order)
        {
            task.SortOrder = order;
        }

        return null;
    }

    /// <summary><c>labels</c> (the person's label ids) and <c>labelNames</c> (names; unknown ones are made when the person lets MatDo make labels).</summary>
    private async Task<ApiFailure?> LabelsAsync(Person user, long taskId, ApiBody body)
    {
        if (!body.Has("labels") && !body.Has("labelNames"))
        {
            return null;
        }

        var ids = new HashSet<long>();
        if (body.Has("labels"))
        {
            var wanted = body.Ids("labels") ?? [];
            var own = await db.Labels.Where(l => l.OwnerId == user.Id && wanted.Contains(l.Id)).Select(l => l.Id).ToListAsync();
            if (own.Count != wanted.Distinct().Count())
            {
                return ApiFailure.Invalid("labels", Text.T("Api.Apps.LabelMissing"));
            }

            ids.UnionWith(own);
        }

        // names alone are the full list too; with ids they add to them
        if (body.Texts("labelNames") is { } names)
        {
            var clean = names.Select(n => string.Join('-', n.Trim().TrimStart('@').Split(' ', StringSplitOptions.RemoveEmptyEntries))).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ids.UnionWith((await tasks.LabelsByNameAsync(user.Id, clean, user.AutoCreateLabels)).Select(l => l.Id));
        }

        await tasks.SetOwnLabelsAsync(taskId, user.Id, ids);
        return null;
    }

    /// <summary>The fields of a project from the body: name (not the inbox's), colour, parent, team, favourite, archived.</summary>
    private async Task<ApiFailure?> ApplyAsync(long userId, Project project, ApiBody body, bool isNew)
    {
        var (nameBefore, teamBefore) = (project.Name, project.TeamId);
        if (isNew || body.Has("name"))
        {
            var name = body.Text("name")?.Trim() ?? string.Empty;
            if (project.IsInbox)
            {
                if (body.Has("name") && name != project.Name && name != Text.T("Project.Inbox"))
                {
                    return ApiFailure.Inbox();
                }
            }
            else if (name.Length == 0)
            {
                return ApiFailure.Invalid("name", Text.T("Common.NameRequired"));
            }
            else if (name.Equals("Eingang", StringComparison.OrdinalIgnoreCase) || name.Equals("Inbox", StringComparison.OrdinalIgnoreCase))
            {
                return ApiFailure.Invalid("name", Text.T("Projects.InboxReserved"));
            }
            else
            {
                project.Name = Cut(name, 120);
            }
        }

        if (body.Has("color"))
        {
            var color = body.Text("color");
            if (!Ui.IsColour(color))
            {
                throw new ApiBodyException("color");
            }

            project.Color = color!.ToLowerInvariant();
        }

        if (body.Has("parentId"))
        {
            var parentId = body.Id("parentId");
            if (parentId is not null && project.IsInbox)
            {
                return ApiFailure.Inbox();
            }

            if (parentId is { } p && (p == project.Id || await projects.FindAsync(userId, p) is null))
            {
                return ApiFailure.Invalid("parentId", Text.T("Projects.NotFound"));
            }

            project.ParentId = parentId;
        }

        if (body.Has("teamId"))
        {
            // one of the person's teams; changing it needs the right to manage the project (checked before: 403)
            var teamId = body.Id("teamId");
            if (teamId is not null && project.IsInbox)
            {
                return ApiFailure.Inbox();
            }

            if (teamId is { } t && !await db.TeamMembers.AnyAsync(m => m.TeamId == t && m.UserId == userId))
            {
                return ApiFailure.Invalid("teamId", Text.T("Teams.NotFound"));
            }

            if (!isNew && project.TeamId != teamId)
            {
                // as the page: the tasks lose their assignee and rotation (the people of the old team), and the feed sees them change
                var now = DateTime.UtcNow;
                await db.TaskRotations.Where(r => db.Tasks.Any(x => x.Id == r.TaskId && x.ProjectId == project.Id)).ExecuteDeleteAsync();
                await db.Tasks.Where(x => x.ProjectId == project.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.AssigneeId, (long?)null).SetProperty(x => x.UpdateDate, now));
            }

            project.TeamId = teamId;
        }

        if (body.Bool("isFavorite") is { } favorite)
        {
            project.IsFavorite = favorite;
        }

        if (body.Bool("isArchived") is { } archived)
        {
            if (archived && project.IsInbox)
            {
                return ApiFailure.Inbox();
            }

            project.IsArchived = archived;
        }

        if (body.Has("view"))
        {
            // list, board or calendar; a newer client's view (a short name) is kept and shown here as the list; null = the list
            var view = body.Text("view")?.Trim().ToLowerInvariant();
            if (view is not null && !ViewName().IsMatch(view))
            {
                throw new ApiBodyException("view");
            }

            project.View = view ?? ProjectViews.List;
        }

        // a second project of the same name: not among the person's own projects, not within a team (as the page)
        if (!project.IsInbox && (isNew || !string.Equals(project.Name, nameBefore, StringComparison.CurrentCultureIgnoreCase) || project.TeamId != teamBefore)
            && await projects.NameTakenAsync(project.OwnerId, project.TeamId, project.Name, project.Id))
        {
            return ApiFailure.Invalid("name", Text.T("Projects.Taken", project.Name));
        }

        return null;
    }

    /// <summary>The fields of a project that need the right to manage it (<see cref="PatchProjectAsync"/>); <c>view</c> does not.</summary>
    private static readonly string[] ManageFields = ["name", "color", "parentId", "teamId", "isFavorite", "isArchived", "sortOrder"];

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9-]{0,15}$")]
    private static partial System.Text.RegularExpressions.Regex ViewName();

    /// <summary>The fields of a label from the body: name (one word, unique for the person), colour, favourite.</summary>
    private async Task<ApiFailure?> ApplyAsync(long userId, Label label, ApiBody body, bool isNew)
    {
        if (isNew || body.Has("name"))
        {
            // a label is one word in the quick add (@name): spaces become hyphens
            var name = string.Join('-', (body.Text("name") ?? string.Empty).Trim().TrimStart('@').Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (name.Length == 0)
            {
                return ApiFailure.Invalid("name", Text.T("Common.NameRequired"));
            }

            name = Cut(name, 60);
            var lower = name.ToLower();
            if (await db.Labels.AnyAsync(l => l.OwnerId == userId && l.Name.ToLower() == lower && l.Id != label.Id))
            {
                return ApiFailure.Invalid("name", Text.T("Labels.Taken"));
            }

            label.Name = name;
        }

        if (body.Has("color"))
        {
            var color = body.Text("color");
            if (!Ui.IsColour(color))
            {
                throw new ApiBodyException("color");
            }

            label.Color = color!.ToLowerInvariant();
        }

        if (body.Bool("isFavorite") is { } favorite)
        {
            label.IsFavorite = favorite;
        }

        return null;
    }

    private async Task<Project?> ManagedAsync(long userId, long id)
    {
        var project = await projects.Visible(userId).FirstOrDefaultAsync(p => p.Id == id);
        return project is not null && await projects.CanManageAsync(userId, project) ? project : null;
    }

    /// <summary>The open windows of the pages reload (the apps hear it from the save itself).</summary>
    private Task TellAsync(long projectId, long? taskId, string? title)
        => live.TasksChangedAsync(projectId, new LiveEvent("tasks", Task: taskId, Title: title));

    private async Task TellTaskAsync(long taskId)
    {
        var task = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId).Select(t => new { t.ProjectId, t.Content }).FirstOrDefaultAsync();
        if (task is not null)
        {
            await TellAsync(task.ProjectId, taskId, task.Content);
        }
    }

    private static ApiFailure Invalid(string field) => ApiFailure.Invalid(field, Text.T("Api.Apps.Invalid", field));

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}
