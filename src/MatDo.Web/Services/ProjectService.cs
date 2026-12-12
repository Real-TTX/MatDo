using MatDo.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services;

/// <summary>One project as the menu and the lists show it.</summary>
public sealed record ProjectInfo(long Id, string Name, string Color, bool IsInbox, bool IsFavorite, bool IsArchived, long? TeamId, string? TeamName, long? ParentId, int Open, int SortOrder)
{
    /// <summary>How the project is shown (<see cref="ProjectViews.Of"/>: list, board or calendar).</summary>
    public string View { get; init; } = ProjectViews.List;
}

/// <summary>
/// Who sees which project: a personal project (no team) only its owner, a project of a team every member of the team. Everything below a project
/// (sections, tasks, comments) follows the project: every query for tasks goes through <see cref="Visible"/>. A project nobody may see answers 404.
/// </summary>
public sealed class ProjectService(MatDoDb db)
{
    public static IReadOnlyList<(string Value, string Name)> Colors => ColorKeys.Select(c => (c.Value, Localization.Text.T("Color." + c.Key))).ToList();

    private static readonly IReadOnlyList<(string Value, string Key)> ColorKeys =
    [
        ("#d03d33", "Red"), ("#eb8909", "Orange"), ("#c9a400", "Yellow"), ("#7ecc49", "LightGreen"), ("#299438", "Green"), ("#158fad", "Teal"),
        ("#14aaf5", "SkyBlue"), ("#246fe0", "Blue"), ("#884dff", "Violet"), ("#af38eb", "Purple"), ("#e05194", "Pink"), ("#b8255f", "Berry"),
        ("#ff8d85", "Salmon"), ("#808080", "Grey"), ("#ccac93", "Taupe"),
    ];

    public IQueryable<Project> Visible(long userId)
        => db.Projects.Where(p => (p.TeamId == null && p.OwnerId == userId)
                                  || (p.TeamId != null && db.TeamMembers.Any(m => m.TeamId == p.TeamId && m.UserId == userId)));

    public IQueryable<long> VisibleIds(long userId) => Visible(userId).Select(p => p.Id);

    public async Task<Project> InboxAsync(long userId)
    {
        var inbox = await db.Projects.FirstOrDefaultAsync(p => p.OwnerId == userId && p.IsInbox && p.TeamId == null);
        if (inbox is null)
        {
            inbox = new Project { OwnerId = userId, Name = "Inbox", IsInbox = true, Color = "#246fe0", CreateUserId = userId };
            db.Projects.Add(inbox);
            await db.SaveChangesAsync();
        }

        return inbox;
    }

    public Task<Project?> FindAsync(long userId, long id) => Visible(userId).Include(p => p.Team).FirstOrDefaultAsync(p => p.Id == id);

    /// <summary>The projects of a person with the number of open tasks (the menu, the project list, the pickers).</summary>
    public async Task<List<ProjectInfo>> ListAsync(long userId, bool includeArchived = false)
    {
        var rows = await Visible(userId)
            .Where(p => includeArchived || !p.IsArchived)
            .Select(p => new
            {
                p.Id, p.Name, p.Color, p.IsInbox, p.IsFavorite, p.IsArchived, p.TeamId, TeamName = p.Team != null ? p.Team.Name : null, p.ParentId, p.SortOrder, p.View,
                Open = db.Tasks.Count(t => t.ProjectId == p.Id && !t.IsCompleted && t.ParentId == null),
            })
            .AsNoTracking()
            .ToListAsync();
        return rows
            .Select(r => new ProjectInfo(r.Id, r.Name, r.Color, r.IsInbox, r.IsFavorite, r.IsArchived, r.TeamId, r.TeamName, r.ParentId, r.Open, r.SortOrder) { View = ProjectViews.Of(r.View) })
            .OrderByDescending(p => p.IsInbox).ThenBy(p => p.TeamName ?? string.Empty).ThenBy(p => p.SortOrder).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>The number of sections of each project the person sees (the list of projects).</summary>
    public async Task<Dictionary<long, int>> SectionCountsAsync(long userId)
    {
        var ids = VisibleIds(userId);
        return await db.Sections.Where(s => ids.Contains(s.ProjectId)).GroupBy(s => s.ProjectId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
    }

    /// <summary>May the person change the project itself (name, colour, team, delete)? The owner, or the owner of its team.</summary>
    public async Task<bool> CanManageAsync(long userId, Project project)
    {
        if (project.TeamId is null)
        {
            return project.OwnerId == userId;
        }

        return project.OwnerId == userId
               || await db.TeamMembers.AnyAsync(m => m.TeamId == project.TeamId && m.UserId == userId && m.Role == TeamRole.Owner);
    }

    /// <summary>Deletes a project (softly) with its tasks and sections; a webhook that sent to it sends to the inbox again. The inbox is never deleted (the caller checks).</summary>
    public async Task DeleteAsync(Project project)
    {
        db.Tasks.RemoveRange(await db.Tasks.Where(x => x.ProjectId == project.Id).ToListAsync());
        db.Sections.RemoveRange(await db.Sections.Where(s => s.ProjectId == project.Id).ToListAsync());
        await db.Webhooks.Where(w => w.ProjectId == project.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.ProjectId, (long?)null));
        db.Projects.Remove(project);
        await db.SaveChangesAsync();
    }

    /// <summary>A section of a project the person sees (with its project); null otherwise.</summary>
    public Task<Section?> FindSectionAsync(long userId, long id)
    {
        var ids = VisibleIds(userId);
        return db.Sections.Include(s => s.Project).FirstOrDefaultAsync(s => s.Id == id && ids.Contains(s.ProjectId));
    }

    /// <summary>
    /// Has another project this name (case-insensitive, an archived one too; the inbox not)? A personal project is compared with the personal projects of its
    /// owner, a project of a team with the projects of the team. The pages and the API for apps refuse a second one at the field of the name.
    /// </summary>
    public Task<bool> NameTakenAsync(long ownerId, long? teamId, string name, long exceptId = 0)
    {
        var lower = name.Trim().ToLower();
        var same = db.Projects.Where(p => p.Id != exceptId && !p.IsInbox && p.Name.ToLower() == lower);
        return (teamId is { } team ? same.Where(p => p.TeamId == team) : same.Where(p => p.TeamId == null && p.OwnerId == ownerId)).AnyAsync();
    }

    /// <summary>Has another section of the project this name (case-insensitive)? The pages and the API for apps refuse a second one.</summary>
    public Task<bool> SectionNameTakenAsync(long projectId, string name, long exceptId = 0)
    {
        var lower = name.Trim().ToLower();
        return db.Sections.AnyAsync(s => s.ProjectId == projectId && s.Id != exceptId && s.Name.ToLower() == lower);
    }

    /// <summary>
    /// Moves a section one place up (<paramref name="by"/> -1) or down (+1) among the sections of its project and numbers them 1, 2, 3 … in their order.
    /// False when it is first or last already.
    /// </summary>
    public async Task<bool> MoveSectionAsync(Section section, int by)
    {
        var all = await db.Sections.Where(s => s.ProjectId == section.ProjectId).OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToListAsync();
        var at = all.FindIndex(s => s.Id == section.Id);
        var to = at + Math.Sign(by);
        if (at < 0 || by == 0 || to < 0 || to >= all.Count)
        {
            return false;
        }

        (all[at], all[to]) = (all[to], all[at]);
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].SortOrder != i + 1)
            {
                all[i].SortOrder = i + 1;
            }
        }

        await db.SaveChangesAsync();
        return true;
    }

    public async Task<Section> AddSectionAsync(long projectId, string name, int? sortOrder = null)
    {
        var order = sortOrder ?? (await db.Sections.Where(s => s.ProjectId == projectId).MaxAsync(s => (int?)s.SortOrder) ?? 0) + 1;
        var section = new Section { ProjectId = projectId, Name = name.Length > 120 ? name[..120] : name, SortOrder = Math.Clamp(order, 0, 10000) };
        db.Sections.Add(section);
        await db.SaveChangesAsync();
        return section;
    }

    /// <summary>Deletes a section (softly): its tasks stay in the project without a section, and their change date says so (the change feed of the apps).</summary>
    public async Task DeleteSectionAsync(Section section)
    {
        var now = DateTime.UtcNow;
        await db.Tasks.IgnoreQueryFilters().Where(t => t.SectionId == section.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.SectionId, (long?)null).SetProperty(t => t.UpdateDate, now));
        db.Sections.Remove(section);
        await db.SaveChangesAsync();
    }

    public async Task<int> NextSortOrderAsync(long userId)
        => (await Visible(userId).MaxAsync(p => (int?)p.SortOrder) ?? 0) + 1;

    /// <summary>The people a task of this project can be given to: the members of its team (a personal project: nobody but its owner).</summary>
    public async Task<List<(long Id, string Name)>> AssigneesAsync(Project project)
    {
        if (project.TeamId is null)
        {
            return [];
        }

        var rows = await db.TeamMembers.Where(m => m.TeamId == project.TeamId && m.User != null)
            .Select(m => new { m.UserId, m.User!.DisplayName }).AsNoTracking().ToListAsync();
        return rows.Select(r => (r.UserId, r.DisplayName)).OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
