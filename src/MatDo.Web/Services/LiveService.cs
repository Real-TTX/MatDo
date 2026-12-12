using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using MatDo.Data;
using Microsoft.EntityFrameworkCore;

namespace MatDo.Services;

/// <summary>What an open window is told: the tasks of a project changed ("tasks"); task, title and source (webhook) for the note it shows.</summary>
public sealed record LiveEvent(string Kind, long? Project = null, long? Task = null, string? Title = null, string? Source = null);

/// <summary>
/// The open windows of each person (live.js, GET /api/app/events, Server-Sent Events) and the news for them: a task that came in by the webhook, or a change made on
/// another device, makes every window of the people who see the project reload its list at once. The window that made the change (its tab id, header
/// <c>X-MatDo-Tab</c>) is not told. One instance of the app: the windows are kept in memory.
/// </summary>
public sealed class LiveService(IServiceScopeFactory scopes, ILogger<LiveService> logger)
{
    public const string TabHeader = "X-MatDo-Tab";

    /// <summary>The tab name of the stream of a device of the API for apps (<c>app:&lt;device id&gt;</c>): such a stream gets <c>event: changed</c> for every change of
    /// what its person sees (<see cref="AppsChangedAsync"/>), the windows of the pages only <see cref="TasksChangedAsync"/>.</summary>
    public const string AppTabPrefix = "app:";

    private int apps;

    /// <summary>Is any app listening (so a save does not look up people for nobody)?</summary>
    public bool HasApps => Volatile.Read(ref apps) > 0;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private readonly ConcurrentDictionary<long, ConcurrentDictionary<Guid, (string Tab, Channel<string> Channel)>> windows = new();

    /// <summary>A window opens its stream; it reads what is written to the channel until it goes.</summary>
    public (Guid Id, ChannelReader<string> Reader) Open(long userId, string tab)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(20) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        var id = Guid.NewGuid();
        windows.GetOrAdd(userId, _ => new()).TryAdd(id, (tab, channel));
        if (tab.StartsWith(AppTabPrefix, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref apps);
        }

        return (id, channel.Reader);
    }

    public void Close(long userId, Guid id)
    {
        if (windows.TryGetValue(userId, out var mine) && mine.TryRemove(id, out var w))
        {
            w.Channel.Writer.TryComplete();
            if (w.Tab.StartsWith(AppTabPrefix, StringComparison.Ordinal))
            {
                Interlocked.Decrement(ref apps);
            }
        }
    }

    public int Count => windows.Values.Sum(w => w.Count);

    /// <summary>Tells every window of the people who see the project (the owner, or the members of its team), except the window that made the change.</summary>
    public async Task TasksChangedAsync(long projectId, LiveEvent e, string? exceptTab = null)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var project = await db.Projects.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.OwnerId, p.TeamId }).FirstOrDefaultAsync();
            if (project is null)
            {
                return;
            }

            var people = project.TeamId is { } team
                ? await db.TeamMembers.Where(m => m.TeamId == team).Select(m => m.UserId).ToListAsync()
                : [project.OwnerId];
            Send(people, e with { Project = projectId }, exceptTab);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The open windows could not be told about a change.");
        }
    }

    /// <summary>
    /// Tells the apps (streams of the API for apps) of the people who see what a save changed: the projects (and the projects of the tasks), and the owners of labels.
    /// Called by <see cref="AppDbContext"/> after every save that changed such a record, so a change made anywhere (a page, the webhook, another app) reaches them;
    /// the device that made it (<paramref name="exceptTab"/>) is not told.
    /// </summary>
    public async Task AppsChangedAsync(IReadOnlyCollection<long> projectIds, IReadOnlyCollection<long> taskIds, IReadOnlyCollection<long> owners, string? exceptTab)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var projects = projectIds.ToHashSet();
            if (taskIds.Count > 0)
            {
                projects.UnionWith(await db.Tasks.IgnoreQueryFilters().AsNoTracking().Where(t => taskIds.Contains(t.Id)).Select(t => t.ProjectId).ToListAsync());
            }

            var rows = await db.Projects.IgnoreQueryFilters().AsNoTracking().Where(p => projects.Contains(p.Id)).Select(p => new { p.OwnerId, p.TeamId }).ToListAsync();
            var teams = rows.Where(r => r.TeamId != null).Select(r => r.TeamId!.Value).Distinct().ToList();
            var people = rows.Where(r => r.TeamId == null).Select(r => r.OwnerId).Concat(owners).ToHashSet();
            if (teams.Count > 0)
            {
                people.UnionWith(await db.TeamMembers.Where(m => teams.Contains(m.TeamId)).Select(m => m.UserId).ToListAsync());
            }

            Send(people, new LiveEvent("changed"), exceptTab, apps: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The open apps could not be told about a change.");
        }
    }

    /// <summary>Writes the event to the windows of the pages (<paramref name="apps"/> false) or to the streams of the apps (true) of these people.</summary>
    private void Send(IEnumerable<long> people, LiveEvent e, string? exceptTab, bool apps = false)
    {
        var data = $"event: {e.Kind}\ndata: {JsonSerializer.Serialize(e, Json)}\n\n";
        foreach (var userId in people)
        {
            if (!windows.TryGetValue(userId, out var mine))
            {
                continue;
            }

            foreach (var (_, w) in mine)
            {
                if (w.Tab.StartsWith(AppTabPrefix, StringComparison.Ordinal) == apps && (string.IsNullOrEmpty(exceptTab) || w.Tab != exceptTab))
                {
                    w.Channel.Writer.TryWrite(data);
                }
            }
        }
    }
}
