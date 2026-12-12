using MatDo.Data;
using MatDo.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services.Apps;

/// <summary>
/// The teams in the API for apps (<c>teams…</c>), the way of the pages <c>/Teams</c>, <c>/Teams/Members</c> and <c>/Teams/Putzplan</c> over <see cref="TeamService"/>
/// and <see cref="TaskService.PutzplanAsync"/>: every member sees a team, its members and its cleaning plan; an owner changes and deletes it, adds people by the
/// address of their account (the same answer for "no account" and "already a member"), changes roles and removes members; every member can leave. A team of
/// others is "not found"; what only an owner may do answers 403 to a member.
/// </summary>
public sealed class AppTeamService(AppDbContext db, TeamService teams, TaskService tasks)
{
    public async Task<List<ApiTeam>> ListAsync(long userId)
        => (await teams.ListAsync(userId)).Select(Of).ToList();

    public async Task<ApiTeam?> FindAsync(long userId, long id)
        => (await teams.ListAsync(userId)).FirstOrDefault(t => t.Id == id) is { } team ? Of(team) : null;

    public async Task<ApiOutcome> CreateAsync(long userId, ApiBody body)
    {
        try
        {
            var name = body.Text("name")?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                return ApiOutcome.Fail(ApiFailure.Invalid("name", Text.T("Common.NameRequired")));
            }

            var color = Colour(body) ?? Ui.Accent;
            var team = await teams.CreateAsync(userId, Cut(name, 120), body.Text("description"), color);
            return new ApiOutcome(team.Id);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Name, description, colour (an owner). A new name is written into the team's projects, so the feed brings their new <c>teamName</c>.</summary>
    public async Task<ApiOutcome> PatchAsync(long userId, long id, ApiBody body)
    {
        try
        {
            if (await OwnedAsync(userId, id) is not { } team)
            {
                return ApiOutcome.Fail(await teams.FindAsync(userId, id) is null ? ApiFailure.NotFound() : Owner());
            }

            var renamed = false;
            if (body.Has("name"))
            {
                var name = body.Text("name")?.Trim() ?? string.Empty;
                if (name.Length == 0)
                {
                    return ApiOutcome.Fail(ApiFailure.Invalid("name", Text.T("Common.NameRequired")));
                }

                renamed = team.Name != Cut(name, 120);
                team.Name = Cut(name, 120);
            }

            if (body.Has("description"))
            {
                team.Description = body.Text("description")?.Trim() is { Length: > 0 } d ? d : null;
            }

            if (body.Has("color"))
            {
                team.Color = Colour(body) ?? throw new ApiBodyException("color");
            }

            await db.SaveChangesAsync();
            if (renamed)
            {
                var now = DateTime.UtcNow;
                await db.Projects.Where(p => p.TeamId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.UpdateDate, now));
            }

            return new ApiOutcome(id, Created: false);
        }
        catch (ApiBodyException ex)
        {
            return ApiOutcome.Fail(Invalid(ex.Field));
        }
    }

    /// <summary>Deletes the team (an owner): its projects become personal projects of the person who deletes it.</summary>
    public async Task<ApiFailure?> DeleteAsync(long userId, long id)
    {
        if (await OwnedAsync(userId, id) is not { } team)
        {
            return await teams.FindAsync(userId, id) is null ? ApiFailure.NotFound() : Owner();
        }

        await teams.DeleteAsync(userId, team);
        return null;
    }

    public async Task<List<ApiTeamMember>?> MembersAsync(long userId, long id)
    {
        if (await teams.FindAsync(userId, id) is null)
        {
            return null;
        }

        return (await teams.MembersAsync(id)).Select(m => Of(m, userId)).ToList();
    }

    /// <summary>Adds the person with this address (an owner); 422 <c>email</c> with the one message for "no account" and "already a member".</summary>
    public async Task<ApiFailure?> AddMemberAsync(long userId, long id, ApiBody body)
    {
        try
        {
            if (await OwnedAsync(userId, id) is null)
            {
                return await teams.FindAsync(userId, id) is null ? ApiFailure.NotFound() : Owner();
            }

            return await teams.AddMemberAsync(id, body.Text("email") ?? string.Empty) is { } error ? ApiFailure.Invalid("email", error) : null;
        }
        catch (ApiBodyException ex)
        {
            return Invalid(ex.Field);
        }
    }

    /// <summary>The role of a member (an owner): <c>owner</c> or <c>member</c>; a team keeps one owner (422 <c>role</c>).</summary>
    public async Task<ApiFailure?> SetRoleAsync(long userId, long id, long memberId, ApiBody body)
    {
        try
        {
            if (await OwnedAsync(userId, id) is null)
            {
                return await teams.FindAsync(userId, id) is null ? ApiFailure.NotFound() : Owner();
            }

            var role = body.Text("role")?.Trim().ToLowerInvariant() switch
            {
                "owner" => TeamRole.Owner,
                "member" => TeamRole.Member,
                _ => throw new ApiBodyException("role"),
            };
            if (!await db.TeamMembers.AnyAsync(m => m.Id == memberId && m.TeamId == id))
            {
                return ApiFailure.NotFound();
            }

            return await teams.SetRoleAsync(id, memberId, role) is { } error ? ApiFailure.Invalid("role", error) : null;
        }
        catch (ApiBodyException ex)
        {
            return Invalid(ex.Field);
        }
    }

    /// <summary>Removes a member (an owner) or leaves (the person's own membership); the last owner cannot leave (409 <c>last_owner</c>).</summary>
    public async Task<ApiFailure?> RemoveMemberAsync(long userId, long id, long memberId)
    {
        if (await teams.FindAsync(userId, id) is not { } found)
        {
            return ApiFailure.NotFound();
        }

        var member = await db.TeamMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == memberId && m.TeamId == id);
        if (member is null)
        {
            return ApiFailure.NotFound();
        }

        if (found.Role != TeamRole.Owner && member.UserId != userId)
        {
            return Owner();
        }

        return await teams.RemoveMemberAsync(id, memberId) is { } error ? new ApiFailure(StatusCodes.Status409Conflict, "last_owner", error) : null;
    }

    /// <summary>The cleaning plan of a week (the Monday on or before <paramref name="from"/>, else this week), as <c>/Teams/Putzplan</c>.</summary>
    public async Task<ApiPlan?> PlanAsync(long userId, long id, DateOnly? from, DateOnly today)
    {
        if (await teams.FindAsync(userId, id) is not { } found)
        {
            return null;
        }

        var monday = MondayOf(from ?? today);
        var sunday = monday.AddDays(6);
        var members = (await teams.MembersAsync(id)).Select(m => Of(m, userId)).ToList();
        var entries = await tasks.PutzplanAsync(userId, id, monday, sunday);
        var ids = entries.Where(e => e.AssigneeId is not null).Select(e => e.AssigneeId!.Value).Distinct().ToList();
        var names = ids.Count == 0 ? [] : await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName);
        return new ApiPlan(ApiId.Of(id), found.Team.Name, Dates.Iso(monday), Dates.Iso(sunday), await tasks.HasPutzplanAsync(userId, id), members,
            entries.Select(e => new ApiPlanEntry(ApiId.Of(e.TaskId), e.Content, ApiId.Of(e.ProjectId), e.ProjectName, Dates.Iso(e.Date), ApiId.Of(e.AssigneeId),
                e.AssigneeId is { } a ? names.GetValueOrDefault(a) : null, e.IsNext, e.Done, e.DoneBy)).ToList());
    }

    public static DateOnly MondayOf(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private async Task<Team?> OwnedAsync(long userId, long id)
        => await teams.FindAsync(userId, id) is { Role: TeamRole.Owner } found ? found.Team : null;

    private static ApiTeam Of(TeamInfo t)
        => new(ApiId.Of(t.Id), t.Name, t.Description, t.Color, t.Role == TeamRole.Owner ? "owner" : "member", t.Members, t.Projects);

    private static ApiTeamMember Of(MemberInfo m, long me)
        => new(ApiId.Of(m.Id), ApiId.Of(m.UserId), m.DisplayName, m.Email, m.Role == TeamRole.Owner ? "owner" : "member", m.UserId == me);

    private static string? Colour(ApiBody body)
        => body.Text("color") is { } c && Ui.IsColour(c) ? c.ToLowerInvariant() : null;

    private static ApiFailure Owner() => new(StatusCodes.Status403Forbidden, "forbidden", Text.T("Api.Apps.TeamOwner"));

    private static ApiFailure Invalid(string field) => ApiFailure.Invalid(field, Text.T("Api.Apps.Invalid", field));

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}
