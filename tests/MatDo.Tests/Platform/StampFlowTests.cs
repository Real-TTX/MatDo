using MatDo.Data;
using MatDo.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatDo.Tests.Platform;

/// <summary>
/// The fingerprint of what the lists of a person show (<see cref="TaskService.StampAsync"/>, GET /api/app/stamp): a window that comes back from the background
/// reloads only when it differs. It stays the same while nothing changes and moves with every change the person can see, also one made by a team mate.
/// </summary>
public sealed class StampFlowTests(MatDoFactory site) : IClassFixture<MatDoFactory>
{
    private static readonly DateOnly Today = new(2026, 12, 7);

    [DbFact]
    public async Task The_stamp_stays_while_nothing_changes_and_moves_with_every_change_the_person_sees()
    {
        var anna = await UserAsync("Anna");
        var kim = await UserAsync("Kim");
        var stranger = await UserAsync("Lou");
        var (team, own) = await WithAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var t = new Team { Name = "WG " + Guid.NewGuid().ToString("N")[..6] };
            t.Members.Add(new TeamMember { UserId = anna, Role = TeamRole.Owner });
            t.Members.Add(new TeamMember { UserId = kim, Role = TeamRole.Member });
            db.Teams.Add(t);
            await db.SaveChangesAsync();
            var shared = new Project { OwnerId = anna, TeamId = t.Id, Name = "Küche" };
            var mine = new Project { OwnerId = anna, Name = "Privat" };
            db.Projects.AddRange(shared, mine);
            await db.SaveChangesAsync();
            return (shared.Id, mine.Id);
        });

        var first = await StampAsync(anna);
        Assert.Equal(first, await StampAsync(anna));

        // a new task of her own
        var task = await AddAsync(own, "Steuer");
        var added = await StampAsync(anna);
        Assert.NotEqual(first, added);

        // checked off, taken back, a new date, deleted: each moves it
        await WithAsync(s => s.GetRequiredService<TaskService>().CompleteAsync(anna, task, Today));
        var done = await StampAsync(anna);
        Assert.NotEqual(added, done);
        await WithAsync(s => s.GetRequiredService<TaskService>().ReopenAsync(anna, task));
        var reopened = await StampAsync(anna);
        Assert.NotEqual(done, reopened);
        await WithAsync(s => s.GetRequiredService<TaskService>().SetDueAsync(anna, task, Today.AddDays(1)));
        var moved = await StampAsync(anna);
        Assert.NotEqual(reopened, moved);
        await WithAsync(s => s.GetRequiredService<TaskService>().DeleteAsync(anna, task));
        var deleted = await StampAsync(anna);
        Assert.NotEqual(moved, deleted);

        // a team mate adds to the shared project: Anna sees it, so her stamp moves; a stranger's own task does not touch it
        await AddAsync(team, "Spülen");
        var shared = await StampAsync(anna);
        Assert.NotEqual(deleted, shared);
        var lous = await WithAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var p = new Project { OwnerId = stranger, Name = "Lou" };
            db.Projects.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });
        await AddAsync(lous, "Geheim");
        Assert.Equal(shared, await StampAsync(anna));

        // the next day: Today shows other tasks
        Assert.NotEqual(shared, await StampAsync(anna, Today.AddDays(1)));
    }

    private Task<string> StampAsync(long user, DateOnly? today = null)
        => WithAsync(s => s.GetRequiredService<TaskService>().StampAsync(user, today ?? Today));

    private Task<long> AddAsync(long project, string content) => WithAsync(async s =>
    {
        var db = s.GetRequiredService<AppDbContext>();
        var t = new TaskItem { ProjectId = project, Content = content, DueDate = Today };
        db.Tasks.Add(t);
        await db.SaveChangesAsync();
        return t.Id;
    });

    private Task<long> UserAsync(string name) => WithAsync(async s =>
    {
        var email = "u" + Guid.NewGuid().ToString("N")[..10] + "@example.com";
        var (user, error) = await s.GetRequiredService<AccountService>().RegisterAsync(email, name, "Correct-Horse-Battery");
        Assert.True(user is not null, error?.Message);
        return user!.Id;
    });

    private async Task<T> WithAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = site.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }
}
